// Vendored from https://github.com/Metalnem/libfuzzer-dotnet (MIT, see LICENSE in this
// directory), commit bd39d4e88d715ab460a929943645be2a186cde52, with three excise changes,
// each marked "excise:" below (#2115):
//   1. macOS: libFuzzer reads extra counters from a named ELF section only on Linux/BSD,
//      so on Apple the coverage map is registered with __sanitizer_cov_8bit_counters_init
//      and a matching synthetic PC table.
//   2. A child that dies (stack overflow, FailFast) traps instead of exit(1), so libFuzzer
//      saves the input as a crash artifact rather than losing it.
//   3. --target_arg may carry several arguments separated by commas (not spaces: libFuzzer
//      re-runs itself for -merge and -minimize_crash with an unquoted command line).
//   4. The coordinating process of -merge and -minimize_crash only starts copies of itself
//      and never runs an input, so it starts no .NET child and takes no shared memory
//      (macOS has room for about three segments).
#include "errno.h"
#include "stddef.h"
#include "stdint.h"
#include "stdio.h"
#include "stdlib.h"
#include "string.h"
#include "unistd.h"
#include <sys/shm.h>

#define _STR(x) #x
#define STR(x) _STR(x)

#define MAP_SIZE (1 << 16)
#define DATA_SIZE (1 << 20)

#define CTL_FD 198
#define ST_FD 199
#define LEN_FLD_SIZE 4

#define SHM_ID_VAR "__LIBFUZZER_SHM_ID"
#define CTL_FD_VAR "__LIBFUZZER_CONTROL_PIPE_ID"
#define ST_FD_VAR "__LIBFUZZER_STATUS_PIPE_ID"

#ifdef __APPLE__
// excise: 1. plain page-aligned array, registered in LLVMFuzzerInitialize.
__attribute__((aligned(16384)))
uint8_t extra_counters[MAP_SIZE];
extern "C" void __sanitizer_cov_8bit_counters_init(uint8_t *start, uint8_t *stop);
extern "C" void __sanitizer_cov_pcs_init(const uintptr_t *start, const uintptr_t *stop);
// libFuzzer refuses counters without a PC table of the same length: one (pc, flags) pair per
// counter. The values only need to be distinct; nothing symbolises them.
static uintptr_t extra_pcs[2 * MAP_SIZE];
#else
__attribute__((weak, section("__libfuzzer_extra_counters")))
uint8_t extra_counters[MAP_SIZE];
#endif

static const char *target_path_name = "--target_path";
static const char *target_arg_name = "--target_arg";

static const char *target_path;
static const char *target_arg;

static int ctl_fd;
static int st_fd;
static int shm_id;
static uint8_t *trace_bits;
static pid_t child_pid;
static int started;

static void die(const char *msg)
{
    printf("%s\n", msg);
    exit(1);
}

static void die_sys(const char *msg)
{
    printf("%s: %s\n", msg, strerror(errno));
    exit(1);
}

static void remove_shm()
{
    shmctl(shm_id, IPC_RMID, NULL);
}

// Read the flag value from the single command line parameter. For example,
// read_flag_value("--target_path=binary", "--target-path") will return "binary".
static const char *read_flag_value(const char *param, const char *name)
{
    size_t len = strlen(name);

    if (strstr(param, name) == param && param[len] == '=' && param[len + 1])
    {
        return &param[len + 1];
    }

    return NULL;
}

// Read target_path (the path to .NET executable) and target_arg (optional command
// line argument that can be passed to .NET executable) from the command line parameters.
// excise: 4.
static int is_coordinator(int argc, char **argv)
{
    int coordinator = 0;
    for (int i = 0; i < argc; ++i)
    {
        if (!strcmp(argv[i], "-minimize_crash=1") || !strcmp(argv[i], "-merge=1"))
            coordinator = 1;
        if (strstr(argv[i], "-minimize_crash_internal_step=") == argv[i] || strstr(argv[i], "-merge_inner=") == argv[i])
            return 0;
    }
    return coordinator;
}

static void parse_flags(int argc, char **argv)
{
    for (int i = 0; i < argc; ++i)
    {
        char *param = argv[i];

        if (!target_path)
        {
            target_path = read_flag_value(param, target_path_name);
        }

        if (!target_arg)
        {
            target_arg = read_flag_value(param, target_arg_name);
        }
    }
}

// Start the .NET child process and initialize two pipes and one shared
// memory segment for the communication between the parent and the child.
extern "C" int LLVMFuzzerInitialize(int *argc, char ***argv)
{
    parse_flags(*argc, *argv);

    if (is_coordinator(*argc, *argv))
    {
        return 0;
    }
    started = 1;

#ifdef __APPLE__
    for (uintptr_t i = 0; i < MAP_SIZE; ++i)
    {
        extra_pcs[2 * i] = 0x100000 + i;
        extra_pcs[2 * i + 1] = 0;
    }
    __sanitizer_cov_8bit_counters_init(extra_counters, extra_counters + MAP_SIZE);
    __sanitizer_cov_pcs_init(extra_pcs, extra_pcs + 2 * MAP_SIZE);
#endif

    if (!target_path)
    {
        die("You must specify the target path by using the --target_path command line flag.");
    }

    int ctl_pipe[2];
    int st_pipe[2];

    if (pipe(ctl_pipe) || pipe(st_pipe))
    {
        die_sys("pipe() failed");
    }

    shm_id = shmget(IPC_PRIVATE, MAP_SIZE + DATA_SIZE, IPC_CREAT | IPC_EXCL | 0600);

    if (shm_id < 0)
    {
        die_sys("shmget() failed");
    }

    atexit(remove_shm);

    trace_bits = static_cast<uint8_t *>(shmat(shm_id, NULL, 0));

    if (trace_bits == (void *)-1)
    {
        die_sys("shmat() failed");
    }

    child_pid = fork();

    if (child_pid < 0)
    {
        die_sys("fork() failed");
    }

    if (!child_pid)
    {
        if (dup2(ctl_pipe[0], CTL_FD) < 0 || dup2(st_pipe[1], ST_FD) < 0)
        {
            die_sys("dup() failed");
        }

        close(ctl_pipe[0]);
        close(ctl_pipe[1]);
        close(st_pipe[0]);
        close(st_pipe[1]);

        char shm_str[12];
        snprintf(shm_str, sizeof(shm_str), "%d", shm_id);

        if (setenv(SHM_ID_VAR, shm_str, 1))
        {
            die_sys("setenv() failed setting shared memory ID");
        }

        if (setenv(CTL_FD_VAR, STR(CTL_FD), 1))
        {
            die_sys("setenv() failed setting control pipe ID");
        }

        if (setenv(ST_FD_VAR, STR(ST_FD), 1))
        {
            die_sys("setenv() failed setting status pipe ID");
        }

        if (target_arg)
        {
            // excise: 3. split on commas (at most 8 arguments).
            char *copy = strdup(target_arg);
            char *argv_child[10] = {(char *)target_path};
            int n = 1;
            for (char *tok = strtok(copy, ","); tok && n < 9; tok = strtok(NULL, ","))
            {
                argv_child[n++] = tok;
            }
            argv_child[n] = NULL;
            execvp(target_path, argv_child);
        }
        else
        {
            execlp(target_path, "", NULL);
        }

        die_sys("execlp() failed");
    }
    else
    {
        close(ctl_pipe[0]);
        close(st_pipe[1]);

        ctl_fd = ctl_pipe[1];
        st_fd = st_pipe[0];

        ssize_t result;
        int32_t status;

        while ((result = read(st_fd, &status, LEN_FLD_SIZE)) == -1 && errno == EINTR)
        {
            continue;
        }

        if (result == -1)
        {
            die_sys("read() failed");
        }

        if (result != LEN_FLD_SIZE)
        {
            printf("short read: expected %d bytes, got %zd bytes\n", LEN_FLD_SIZE, result);
            exit(1);
        }
    }

    return 0;
}

// Fuzz the data by writing it to the shared memory segment, sending
// the size of the data to the .NET process (which will then run
// its own fuzzing function on the shared memory data), and receiving
// the status of the executed operation.
extern "C" int LLVMFuzzerTestOneInput(const uint8_t *data, size_t size)
{
    if (!started)
    {
        die("No .NET child: this process only coordinates -merge or -minimize_crash.");
    }
    if (size > DATA_SIZE)
    {
        die("Size of the input data must not exceed 1 MiB.");
    }

    memset(trace_bits, 0, MAP_SIZE);
    memcpy(trace_bits + MAP_SIZE, data, size);

    ssize_t result;

    while ((result = write(ctl_fd, &size, LEN_FLD_SIZE)) == -1 && errno == EINTR)
    {
        continue;
    }

    if (result == -1)
    {
        die_sys("write() failed");
    }

    if (result != LEN_FLD_SIZE)
    {
        printf("short write: expected %d bytes, got %zd bytes\n", LEN_FLD_SIZE, result);
        exit(1);
    }

    int32_t status;

    while ((result = read(st_fd, &status, LEN_FLD_SIZE)) == -1 && errno == EINTR)
    {
        continue;
    }

    memcpy(extra_counters, trace_bits, MAP_SIZE);

    if (result == -1)
    {
        die_sys("read() failed");
    }

    if (result == 0)
    {
        // excise: 2. trap so libFuzzer writes the input that killed the child.
        printf("The child process terminated unexpectedly.\n");
        fflush(stdout);
        __builtin_trap();
    }

    if (result != LEN_FLD_SIZE)
    {
        printf("short read: expected %d bytes, got %zd bytes\n", LEN_FLD_SIZE, result);
        exit(1);
    }

    if (status)
    {
        __builtin_trap();
    }

    return 0;
}
