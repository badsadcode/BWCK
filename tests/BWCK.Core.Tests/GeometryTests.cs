using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using Xunit;

namespace BWCK.Core.Tests;

public class GeometryTests
{
    private static Brush UnitBox(double size = 1) =>
        BrushPrimitives.Box(new Vector3d(-size, -size, -size), new Vector3d(size, size, size), "m");

    private static double Volume(Brush b)
    {
        // Divergence theorem over the face polygons.
        double v = 0;
        foreach (var poly in b.Polygons)
            for (int i = 1; i + 1 < poly.Count; i++)
                v += Vector3d.Dot(poly[0], Vector3d.Cross(poly[i], poly[i + 1])) / 6.0;
        return v;
    }

    [Fact]
    public void Box_HasSixQuads_AndCorrectVolume()
    {
        var b = UnitBox();
        Assert.True(b.IsValid);
        Assert.Equal(6, b.Polygons.Count(p => p.Count == 4));
        Assert.Equal(8, b.Vertices().Count);
        Assert.Equal(12, b.Edges().Count);
        Assert.Equal(8.0, Volume(b), 6);
    }

    [Fact]
    public void FacePolygons_AreCounterClockwiseFromOutside()
    {
        var b = UnitBox();
        for (int i = 0; i < b.Faces.Count; i++)
            Assert.True(Polygon.Area(b.Polygons[i], b.Faces[i].Plane.Normal) > 0);
    }

    [Fact]
    public void Subtract_CarvesHole_VolumeIsConserved()
    {
        var a = UnitBox(2);              // 4x4x4 = 64
        var cutter = BrushPrimitives.Box(new Vector3d(-1, -1, -3), new Vector3d(1, 1, 3), "cut"); // tunnel through Z
        var pieces = Csg.Subtract(a, cutter);
        Assert.True(pieces.Count >= 4);
        Assert.All(pieces, p => Assert.True(p.IsValid));
        Assert.Equal(64 - 2 * 2 * 4, pieces.Sum(Volume), 4);
        // The faces created by the cut take the cutter's material.
        Assert.Contains(pieces.SelectMany(p => p.Faces), f => f.Material == "cut");
    }

    [Fact]
    public void Subtract_TexturedCutter_CopiesMaterialAndUv()
    {
        var block = BrushPrimitives.Box(new Vector3d(-2, -2, -2), new Vector3d(2, 2, 2), "grass");
        var cutter = BrushPrimitives.Box(new Vector3d(-1, 0, -1), new Vector3d(1, 3, 1), "tiles"); // pool from the top
        foreach (var f in cutter.Faces) f.Uv = new UvParams { ScaleU = 0.25f, ScaleV = 0.25f, Rotation = 15 };
        var pieces = Csg.Subtract(block, cutter);
        var walls = pieces.SelectMany(p => p.Faces).Where(f => f.Material == "tiles").ToList();
        Assert.NotEmpty(walls);
        Assert.All(walls, f => { Assert.Equal(0.25f, f.Uv.ScaleU); Assert.Equal(15f, f.Uv.Rotation); });
    }

    [Fact]
    public void Subtract_UntexturedCutter_InheritsTheBlocksMainSurface()
    {
        // Mostly stone, grass on top: the hole's walls get stone (the material with the most area).
        var block = BrushPrimitives.Box(new Vector3d(-2, -2, -2), new Vector3d(2, 2, 2), "stone");
        var top = block.Faces.First(f => f.Plane.Normal.Y > 0.9);
        top.Material = "grass";
        foreach (var f in block.Faces.Where(f => f.Material == "stone")) f.Uv = new UvParams { ScaleU = 2, ScaleV = 2 };
        var cutter = BrushPrimitives.Box(new Vector3d(-1, 0, -1), new Vector3d(1, 3, 1), MaterialDef.DefaultName);
        var pieces = Csg.Subtract(block, cutter);
        var faces = pieces.SelectMany(p => p.Faces).ToList();
        Assert.DoesNotContain(faces, f => f.Material == MaterialDef.DefaultName);
        // The pool floor and walls (cap faces from the cutter) are stone with the stone UVs.
        var poolFloor = pieces.SelectMany(p => p.Faces.Select((f, i) => (f, poly: p.Polygons[i])))
            .Where(x => x.poly.Count >= 3 && x.f.Plane.Normal.Y > 0.9 && Math.Abs(x.poly[0].Y) < 1e-6).Select(x => x.f).ToList();
        Assert.NotEmpty(poolFloor);
        Assert.All(poolFloor, f => { Assert.Equal("stone", f.Material); Assert.Equal(2f, f.Uv.ScaleU); });
    }

    [Fact]
    public void Subtract_NonOverlapping_ReturnsOriginal()
    {
        var a = UnitBox();
        var b = UnitBox(); b.Translate(new Vector3d(10, 0, 0));
        var r = Csg.Subtract(a, b);
        Assert.Single(r);
        Assert.Equal(8, Volume(r[0]), 6);
    }

    [Fact]
    public void Intersect_And_Merge()
    {
        var a = UnitBox();
        var b = UnitBox(); b.Translate(new Vector3d(1, 0, 0));
        var i = Csg.Intersect(a, b);
        Assert.NotNull(i);
        Assert.Equal(4, Volume(i!), 5);

        var m = Csg.Merge(new[] { a, b }, "m");
        Assert.NotNull(m);
        Assert.Equal(12, Volume(m!), 5); // 3x2x2 hull
        Assert.Equal(6, m!.Faces.Count);
    }

    [Fact]
    public void Hollow_LeavesWallsOfRequestedThickness()
    {
        var b = UnitBox(2); // 4^3 = 64, inner 3^3 = 27 at thickness 0.5
        var walls = Csg.Hollow(b, 0.5);
        Assert.Equal(64 - 27, walls.Sum(Volume), 4);
    }

    [Fact]
    public void Primitives_AreValid()
    {
        var min = new Vector3d(-1, 0, -1); var max = new Vector3d(1, 2, 1);
        foreach (BrushShape shape in Enum.GetValues(typeof(BrushShape)))
        {
            var brushes = BrushPrimitives.Create(shape, min, max, "m");
            Assert.NotEmpty(brushes);
            Assert.All(brushes, b => Assert.True(b.IsValid, $"{shape} invalid"));
        }
    }

    [Fact]
    public void Wedge_HasFivePolygons()
    {
        var w = BrushPrimitives.Wedge(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1), "m");
        Assert.Equal(5, w.Polygons.Count(p => p.Count >= 3));
        Assert.Equal(0.5, Volume(w), 6);
    }

    [Fact]
    public void Transform_ScalesAndRotates()
    {
        var b = UnitBox();
        b.Transform(Matrix4x4.CreateScale(2, 1, 1) * Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(5, 0, 0));
        Assert.True(b.IsValid);
        Assert.Equal(16, Volume(b), 3);
        Assert.True(b.Contains(new Vector3d(5, 0, 0)));
    }

    [Fact]
    public void MoveFace_PushPull()
    {
        var b = UnitBox();
        int top = b.Faces.FindIndex(f => f.Plane.Normal.Y > 0.9);
        Assert.True(b.MoveFace(top, 1));
        Assert.Equal(12, Volume(b), 6);
        Assert.False(b.MoveFace(top, -5)); // would invert the brush
        Assert.Equal(12, Volume(b), 6);
    }

    [Fact]
    public void Raycast_HitsFrontFace()
    {
        var b = UnitBox();
        var hit = b.Raycast(new Vector3d(0, 0, 10), new Vector3d(0, 0, -1));
        Assert.NotNull(hit);
        Assert.Equal(9, hit!.Value.Distance, 6);
        Assert.True(b.Faces[hit.Value.Face].Plane.Normal.Z > 0.9);
        Assert.Null(b.Raycast(new Vector3d(5, 0, 10), new Vector3d(0, 0, -1)));
    }

    [Fact]
    public void BrushMesh_TrianglesFaceOutward()
    {
        var mesh = Meshers.BuildBrush(UnitBox(), Matrix4x4.Identity);
        Assert.Equal(12, mesh.TriangleCount);
        foreach (var (a, b, c) in mesh.Triangles(Matrix4x4.Identity))
        {
            var n = Vector3.Cross(b - a, c - a);
            var center = (a + b + c) / 3;
            Assert.True(Vector3.Dot(n, center) > 0); // outward for a box centered at origin
        }
    }

    [Fact]
    public void EulerRoundTrip()
    {
        var rng = new Random(1);
        for (int i = 0; i < 200; i++)
        {
            var e = new Vector3(rng.Next(-85, 85), rng.Next(-180, 180), rng.Next(-180, 180));
            var q = Quaternion.CreateFromYawPitchRoll(e.Y * MathUtil.Deg2Rad, e.X * MathUtil.Deg2Rad, e.Z * MathUtil.Deg2Rad);
            var back = MathUtil.QuaternionToEulerYXZ(q);
            var q2 = Quaternion.CreateFromYawPitchRoll(back.Y * MathUtil.Deg2Rad, back.X * MathUtil.Deg2Rad, back.Z * MathUtil.Deg2Rad);
            Assert.True(MathF.Abs(Quaternion.Dot(q, q2)) > 0.9999f, $"{e} -> {back}");
        }
    }

    [Fact]
    public void Terrain_SculptAndSample()
    {
        var t = new TerrainNode { Resolution = 33, Size = 32 };
        Assert.True(t.Sculpt(Vector3.Zero, 4, 1, TerrainBrushMode.Raise));
        Assert.Equal(1f, t.SampleHeight(0, 0), 3);
        Assert.Equal(0f, t.SampleHeight(10, 10), 3);
        t.Resolution = 65; // resample keeps the hill
        Assert.Equal(1f, t.SampleHeight(0, 0), 2);
        var mesh = Meshers.BuildTerrain(t);
        Assert.Equal(65 * 65, mesh.VertexCount);
        Assert.Equal(64 * 64 * 2, mesh.TriangleCount);
    }
}
