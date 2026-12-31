namespace Excise.Rendering;

/// <summary>
/// Thrown when a page's box and rotation resolve to a non-positive output size.
/// </summary>
public sealed class InvalidPageGeometryException : InvalidOperationException
{
    public InvalidPageGeometryException(string message) : base(message)
    {
    }
}
