using SkiaSharp;

namespace Excise.Rendering.Shadings;

internal readonly record struct MeshVertex(int Flag, SKPoint Point, SKColor Color);

internal sealed class MeshTriangle
{
    public MeshTriangle(MeshVertex a, MeshVertex b, MeshVertex c)
    {
        A = a;
        B = b;
        C = c;
        MinX = Math.Min(a.Point.X, Math.Min(b.Point.X, c.Point.X));
        MaxX = Math.Max(a.Point.X, Math.Max(b.Point.X, c.Point.X));
        MinY = Math.Min(a.Point.Y, Math.Min(b.Point.Y, c.Point.Y));
        MaxY = Math.Max(a.Point.Y, Math.Max(b.Point.Y, c.Point.Y));
    }

    public MeshVertex A { get; }
    public MeshVertex B { get; }
    public MeshVertex C { get; }
    public double MinX { get; }
    public double MaxX { get; }
    public double MinY { get; }
    public double MaxY { get; }
}
