"""Fetches files out of public Git repositories, each pinned by commit, for the download-*-corpus.py scripts."""
import shutil, subprocess, sys, tempfile
from pathlib import Path


def fetch(target_folder, repository, commit, patterns, suffixes):
    with tempfile.TemporaryDirectory(prefix="excise-corpus-") as work:
        def git(*arguments):
            subprocess.run(["git", "-C", work, *arguments], check=True, stdout=subprocess.DEVNULL)

        git("init", "-q")
        git("remote", "add", "origin", f"https://github.com/{repository}")
        git("config", "remote.origin.promisor", "true")
        git("config", "remote.origin.partialclonefilter", "blob:none")
        git("fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", commit)
        git("sparse-checkout", "set", "--no-cone", *patterns)
        git("checkout", "-q", commit)
        files = [f for f in Path(work).rglob("*") if f.suffix.lower() in suffixes and f.is_file() and not f.is_symlink()]
        for file in files:
            target = target_folder / file.relative_to(work)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(file, target)
        return len(files)


def fetch_all(dest, collections, suffixes):
    """Fetches each (folder, repository, commit, patterns) that isn't there yet. Returns the exit code."""
    failed = 0
    for folder, repository, commit, patterns in collections:
        done = dest / folder / ".commit"
        if done.is_file() and done.read_text() == commit:
            continue
        try:
            count = fetch(dest / folder, repository, commit, patterns, suffixes)
            done.write_text(commit)
            print(f"fetched {count} files from {repository}")
        except (OSError, subprocess.CalledProcessError) as error:
            print(f"DOWNLOAD FAILED: {repository}: {error}", file=sys.stderr)
            failed += 1
    return 1 if failed else 0
