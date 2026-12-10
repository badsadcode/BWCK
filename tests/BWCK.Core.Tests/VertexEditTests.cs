using BWCK.Core.Geometry;
using Xunit;

namespace BWCK.Core.Tests;

public class VertexEditTests
{
    // Unit cube 0..1 with a different material on top, so we can check material transfer.
    private static Brush Cube()
    {
        var b = BrushPrimitives.Box(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1), "wall");
        foreach (var f in b.Faces) if (f.Plane.Normal.Y > 0.9) f.Material = "roof";
        return b;
    }

    private static Vector3d V(double x, double y, double z) => new(x, y, z);

    [Fact]
    public void MovingTopEdgeMakesAWedgeAndKeepsMaterials()
    {
        // Pull the top-back edge (z = 0) down to the floor: a ramp rising toward +Z.
        var r = VertexEdit.MoveVertices(Cube(), new[] { V(0, 1, 0), V(1, 1, 0) }, V(0, -1, 0), out var err);
        Assert.Null(err);
        Assert.NotNull(r);
        Assert.Equal(6, r!.Vertices().Count);              // two corners merged with the bottom ones
        Assert.Equal(5, r.Polygons.Count(p => p.Count >= 3));
        var slope = r.Faces.Single(f => f.Plane.Normal.Y > 0.1);
        Assert.Equal("roof", slope.Material);               // the sloped face came from the top
        Assert.All(r.Faces.Where(f => f.Plane.Normal.Y <= 0.1), f => Assert.Equal("wall", f.Material));
    }

    [Fact]
    public void MovingOneCornerSplitsTheQuadIntoTriangles()
    {
        var r = VertexEdit.MoveVertices(Cube(), new[] { V(1, 1, 1) }, V(0, 0.5, 0), out var err);
        Assert.Null(err);
        Assert.Equal(8, r!.Vertices().Count);
        Assert.Contains(r.Vertices(), v => v.ApproxEquals(V(1, 1.5, 1), 1e-6));
        Assert.True(r.Contains(V(0.5, 0.5, 0.5)));
    }

    [Fact]
    public void PushingACornerInsideIsRefused()
    {
        var r = VertexEdit.MoveVertices(Cube(), new[] { V(1, 1, 1) }, V(-0.5, -0.5, -0.5), out var err);
        Assert.Null(r);
        Assert.Contains("inside", err);
    }

    [Fact]
    public void FlatteningIsRefused()
    {
        var top = new[] { V(0, 1, 0), V(1, 1, 0), V(0, 1, 1), V(1, 1, 1) };
        var r = VertexEdit.MoveVertices(Cube(), top, V(0, -1, 0), out var err);
        Assert.Null(r);
        Assert.Contains("flatten", err);
    }

    [Fact]
    public void MovingAWholeFaceIsLikePushPull()
    {
        var top = new[] { V(0, 1, 0), V(1, 1, 0), V(0, 1, 1), V(1, 1, 1) };
        var r = VertexEdit.MoveVertices(Cube(), top, V(0, 2, 0), out _);
        var b = r!.LocalBounds();
        Assert.Equal(3, b.Max.Y, 4);
        Assert.Equal(6, r.Polygons.Count(p => p.Count >= 3));
    }

    [Fact]
    public void RemovingACornerCutsItOff()
    {
        var r = VertexEdit.RemoveVertices(Cube(), new[] { V(1, 1, 1) }, out var err);
        Assert.Null(err);
        Assert.Equal(7, r!.Vertices().Count);
        Assert.False(r.Contains(V(0.95, 0.95, 0.95)));
        Assert.True(r.Contains(V(0.1, 0.1, 0.1)));
    }

    [Fact]
    public void RemovingTooManyIsRefused()
    {
        var r = VertexEdit.RemoveVertices(Cube(), Cube().Vertices().Take(5).ToList(), out var err);
        Assert.Null(r);
        Assert.Contains("4 corners", err);
    }
}
