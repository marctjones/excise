using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Core.Writing;

/// <summary>
/// A new PDF that is open while it is being written. The first bytes hold everything but the parts, such as the
/// contents and pictures of each page, which are made in the background, or at once when somebody asks for one of
/// their objects. When all are there, the file gets its last cross-reference section and is a whole PDF.
/// </summary>
/// <remarks>
/// The document that reads the file (<see cref="Open"/>) owns this and stops it when it is closed. Parts are made
/// without any lock of the document, so making one never waits for a reader.
/// </remarks>
internal sealed class PdfFileInParts : IDisposable
{
    /// <summary>What a part can be. The last two are for good.</summary>
    private const byte Waiting = 0, Underway = 1, Written = 2, Lost = 3;

    private readonly Lock _writing = new();
    private readonly object _states = new();
    private readonly FileStream _file;
    private readonly (int First, int Count)[] _numbers;
    private readonly byte[] _state;
    private readonly long[][] _offsets;
    private readonly Func<int, IReadOnlyList<PdfObject>> _make;
    private readonly SortedDictionary<int, Exception> _failures = [];
    private readonly TaskCompletionSource _whole = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly PdfDictionary _trailer = new();
    private readonly (long Offset, bool IsStream) _firstSection;
    private readonly int _firstNumber;
    private int _numberAfterAll;
    private Action? _onWhole;
    private int _next = -1;
    private int _left;
    private volatile bool _stopped;

    private PdfFileInParts(string path, PdfDocument start, (int First, int Count)[] numbers, Func<int, IReadOnlyList<PdfObject>> make)
    {
        _numbers = numbers;
        _state = new byte[numbers.Length];
        _offsets = new long[numbers.Length][];
        _make = make;
        _left = numbers.Length;
        _firstNumber = start.NextFreeObjectNumber;
        // Not observed when nobody waits for the file.
        _ = _whole.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var afterParts = numbers.Length == 0 ? 0 : numbers[^1].First + numbers[^1].Count;
            new PdfDocumentWriter(start) { FirstAddedObjectNumber = afterParts }.Write(_file);
            _firstSection = PdfIncrementalUpdate.LastSection(_file);
            _file.Position = _file.Length;
            _file.Flush();
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    /// <summary>Ends when the file is whole, fails when its end cannot be written, and is cancelled when the document is closed first.</summary>
    internal Task Whole => _whole.Task;

    /// <summary>How many parts there are, and how many are finished, lost ones included.</summary>
    internal (int Done, int Total) Progress => (_numbers.Length - Volatile.Read(ref _left), _numbers.Length);

    /// <summary>The parts that could not be made, by index, and why. Their objects read as null.</summary>
    internal IReadOnlyList<(int Part, Exception Reason)> Failures
    {
        get
        {
            lock (_states)
                return _failures.Select(failure => (failure.Key, failure.Value)).ToArray();
        }
    }

    /// <summary>Write the start of a new file and open it. The first part is there when this returns.</summary>
    /// <param name="path">The new file.</param>
    /// <param name="start">Everything but the parts, whose objects it may name by the numbers in <paramref name="numbers"/>.</param>
    /// <param name="numbers">For each part, the object numbers kept for it: above those of <paramref name="start"/>, ascending.</param>
    /// <param name="make">Makes a part: its objects, in the order of their numbers. Called on several threads at once.</param>
    /// <param name="workers">How many threads make parts.</param>
    internal static PdfDocument Open(
        string path, PdfDocument start, (int First, int Count)[] numbers, Func<int, IReadOnlyList<PdfObject>> make, int workers)
    {
#pragma warning disable CA2000 // The returned document owns both; the catch below disposes them on failure.
        var parts = new PdfFileInParts(path, start, numbers, make);
#pragma warning restore CA2000
        PdfDocument? document = null;
        try
        {
#pragma warning disable CA2000
            var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1 << 16);
#pragma warning restore CA2000
            document = PdfDocument.Open(reader, new PdfOpenOptions { OwnsStream = true });
            foreach (var (key, value) in document.Trailer)
                parts._trailer[key] = value;
            if (numbers.Length > 0)
                document.ReserveObjectNumbersBelow(numbers[^1].First + numbers[^1].Count);
            parts._numberAfterAll = document.NextFreeObjectNumber;
            document.Parts = parts;
            parts.Start(workers, () => document.SourceFileState = Excise.Objects.IO.OnDiskFileState.FromSource(reader));
            return document;
        }
        catch
        {
            document?.Dispose();
            parts.Dispose();
            throw;
        }
    }

    private void Start(int workers, Action whole)
    {
        _onWhole = whole;
        if (_numbers.Length == 0)
        {
            Finish();
            return;
        }
        Finish(0);
        for (var i = 0; i < Math.Min(workers, _numbers.Length); i++)
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "PDF parts" }.Start();
    }

    private void Work()
    {
        while (!_stopped && Interlocked.Increment(ref _next) is var part && part < _numbers.Length)
        {
            if (Claim(part))
                Make(part);
        }
    }

    /// <summary>Whether the object is one of a part's, made or not.</summary>
    internal bool Has(int number) => PartOf(number) >= 0;

    /// <summary>Every number kept for a part, whether or not the part has an object for it.</summary>
    internal IEnumerable<int> AllNumbers() => _numbers.SelectMany(range => Enumerable.Range(range.First, range.Count));

    /// <summary>Returns once the part that has the object is finished. At once for any other object.</summary>
    /// <exception cref="ObjectDisposedException">The document was closed.</exception>
    internal void WaitFor(int number)
    {
        if (PartOf(number) is >= 0 and var part)
            Finish(part);
    }

    /// <summary>Returns once the file is whole.</summary>
    /// <exception cref="OperationCanceledException">The document was closed.</exception>
    internal void WaitForAll() => _whole.Task.GetAwaiter().GetResult();

    /// <summary>Where the object is, once its part is finished; null when there is none.</summary>
    internal XRefEntry? Find(int number)
    {
        if (PartOf(number) is not (>= 0 and var part))
            return null;
        Finish(part);
        var index = number - _numbers[part].First;
        return index < _offsets[part].Length ? new XRefEntry { InUse = true, Offset = _offsets[part][index] } : null;
    }

    /// <summary>The object would be the first of a part that could not be made.</summary>
    internal bool IsLost(int number) =>
        PartOf(number) is >= 0 and var part && _numbers[part].First == number && Volatile.Read(ref _state[part]) == Lost;

    private int PartOf(int number)
    {
        if (number < _firstNumber)
            return -1;
        int low = 0, high = _numbers.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var (first, count) = _numbers[middle];
            if (number < first)
                high = middle - 1;
            else if (number >= first + count)
                low = middle + 1;
            else
                return middle;
        }
        return -1;
    }

    private bool Claim(int part)
    {
        lock (_states)
        {
            if (_stopped || _state[part] != Waiting)
                return false;
            _state[part] = Underway;
            return true;
        }
    }

    /// <summary>Make the part here, or wait for whoever is making it.</summary>
    private void Finish(int part)
    {
        if (Volatile.Read(ref _state[part]) >= Written)
            return;
        if (Claim(part))
            Make(part);
        lock (_states)
        {
            while (_state[part] < Written)
            {
                ObjectDisposedException.ThrowIf(_stopped, typeof(PdfDocument));
                Monitor.Wait(_states);
            }
        }
    }

    private void Make(int part)
    {
        long[]? offsets = null;
        Exception? reason = null;
        try
        {
            var objects = _make(part);
            if (objects.Count > _numbers[part].Count)
                throw new InvalidOperationException("The part has more objects than numbers.");
            offsets = Write(part, objects);
            if (offsets == null)
                return; // Closed meanwhile.
        }
#pragma warning disable CA1031 // Whatever it is, it is kept with the part and told to whoever opened the file.
        catch (Exception ex)
        {
            reason = ex;
        }
#pragma warning restore CA1031

        bool isLast;
        lock (_states)
        {
            _offsets[part] = offsets ?? [];
            if (reason != null)
                _failures[part] = reason;
            Volatile.Write(ref _state[part], reason == null ? Written : Lost);
            isLast = --_left == 0;
            Monitor.PulseAll(_states);
        }
        if (isLast)
            Finish();
    }

    private long[]? Write(int part, IReadOnlyList<PdfObject> objects)
    {
        lock (_writing)
        {
            if (_stopped)
                return null;
            var offsets = new long[objects.Count];
            for (var i = 0; i < offsets.Length; i++)
            {
                offsets[i] = _file.Position;
                PdfIncrementalUpdate.WriteObject(_file, _numbers[part].First + i, 0, objects[i]);
            }
            _file.Flush();
            return offsets;
        }
    }

    /// <summary>All parts are written: end the file.</summary>
    private void Finish()
    {
        try
        {
            lock (_writing)
            {
                if (_stopped)
                    return;
                var offsets = new SortedDictionary<int, (long Offset, int Generation)>();
                for (var part = 0; part < _numbers.Length; part++)
                {
                    for (var i = 0; i < _offsets[part].Length; i++)
                        offsets[_numbers[part].First + i] = (_offsets[part][i], 0);
                }
                PdfIncrementalUpdate.WriteSection(_file, _file.Position, offsets, _trailer, _firstSection, _numberAfterAll);
                _file.Dispose();
                _onWhole?.Invoke();
            }
            _whole.TrySetResult();
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _whole.TrySetException(ex);
        }
    }

    /// <summary>Stop. Threads that are making a part drop it when it is done.</summary>
    public void Dispose()
    {
        lock (_states)
        {
            _stopped = true;
            Monitor.PulseAll(_states);
        }
        lock (_writing)
            _file.Dispose();
        _whole.TrySetCanceled();
    }
}
