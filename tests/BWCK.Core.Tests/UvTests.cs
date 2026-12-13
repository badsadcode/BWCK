using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Meshing;
using Xunit;

namespace BWCK.Core.Tests;

public class UvTests
{
    // A 4 × 2 m wall facing +Z (world-aligned: u = x, v = -y).
    private static readonly Vector3[] Wall = { new(0, 0, 0), new(4, 0, 0), new(4, 2, 0), new(0, 2, 0) };
    private static readonly Vector3 N = Vector3.UnitZ;

    [Fact]
    public void Shear_LeansU_AlongV()
    {
        var plain = new UvParams();
        var sheared = new UvParams { ShearU = 45 };
        var p = new Vector3(0, -1, 0); // v = 1
        Assert.Equal(0, Meshers.ComputeUv(p, N, plain).X, 4);
        Assert.Equal(1, Meshers.ComputeUv(p, N, sheared).X, 4); // u += v · tan 45°
        Assert.Equal(Meshers.ComputeUv(p, N, plain).Y, Meshers.ComputeUv(p, N, sheared).Y, 4);
    }

    [Fact]
    public void Fit_MapsFaceExactlyOntoRepeats()
    {
        var uv = new UvParams { ScaleU = 0.37f, ScaleV = 3, OffsetU = 0.2f };
        Meshers.FitUv(uv, Wall, N, repeatsU: 2, repeatsV: 1);
        var uvs = Wall.Select(p => Meshers.ComputeUv(p, N, uv)).ToList();
        Assert.Equal(0, uvs.Min(t => t.X), 4); Assert.Equal(2, uvs.Max(t => t.X), 4);
        Assert.Equal(0, uvs.Min(t => t.Y), 4); Assert.Equal(1, uvs.Max(t => t.Y), 4);
    }

    [Fact]
    public void Fit_KeepsFlips()
    {
        var uv = new UvParams { ScaleU = -1 };
        Meshers.FitUv(uv, Wall, N);
        Assert.True(uv.ScaleU < 0);
        var left = Meshers.ComputeUv(Wall[0], N, uv).X;
        var right = Meshers.ComputeUv(Wall[1], N, uv).X;
        Assert.Equal(1, left, 4); Assert.Equal(0, right, 4); // runs the other way, still 0..1
    }

    [Fact]
    public void ShearSurvivesSaveAndLoad()
    {
        var scene = new BWCK.Core.Model.Scene();
        var b = new BWCK.Core.Model.BrushNode { Brush = BrushPrimitives.Box(new Vector3d(-1, -1, -1), new Vector3d(1, 1, 1), "stone") };
        b.Brush.Faces[0].Uv.ShearU = 12.5f;
        scene.Root.AddChild(b);
        var json = BWCK.Core.Serialization.SceneSerializer.Serialize(scene);
        var back = BWCK.Core.Serialization.SceneSerializer.Deserialize(json);
        var b2 = back.AllNodes().OfType<BWCK.Core.Model.BrushNode>().Single();
        Assert.Equal(12.5f, b2.Brush.Faces[0].Uv.ShearU);
    }
}
