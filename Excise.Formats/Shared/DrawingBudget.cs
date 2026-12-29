namespace Excise.Formats.Shared;

/// <summary>Counts what a document draws, and stops it at the limits.</summary>
internal sealed class DrawingBudget(PackageLimits limits, CancellationToken cancellation)
{
    /// <summary>Stops the longer steps in between.</summary>
    public CancellationToken Cancellation => cancellation;

    private int _elements, _depth;
    private long _characters;

    public void CountElement()
    {
        cancellation.ThrowIfCancellationRequested();
        if (++_elements > limits.Elements)
            throw new PackageLimitException("it draws too many elements");
    }

    public void CountContent(int characters)
    {
        if ((_characters += characters) > limits.ContentCharacters)
            throw new PackageLimitException("it draws too much");
    }

    public void Enter()
    {
        if (++_depth > limits.Depth)
            throw new PackageLimitException("its content is nested too deeply");
    }

    public void Leave() => _depth--;

    /// <summary>A page that failed half way leaves no depth behind.</summary>
    public void StartPage() => _depth = 0;
}
