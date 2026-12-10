using System.Numerics;
using BWCK.Core.Blueprints;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using Xunit;

namespace BWCK.Core.Tests;

public class ConnectTests
{
    private static readonly CorridorSpec Spec = new();

    private static bool Solid(GroupNode g, Vector3 p) =>
        g.SelfAndDescendants().OfType<BrushNode>().Any(b => b.Brush.Contains(Vector3d.From(p - b.Position), 1e-3));

    /// <summary>Walks the route: the middle of the corridor (1.5 m up, above any steps) is open, and points in its
    /// walls, floor and ceiling (half a wall thickness outside the interior) are solid.</summary>
    private static void AssertWalkableAndSealed(Doorway a, Doorway b)
    {
        var g = Connect.Corridor(a, b, Spec, out _);
        var pts = Connect.Route(a, b, Spec.Width, out int stair);
        float hw = Spec.Width / 2, mid = Spec.Wall / 2;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var p = pts[i]; var q = pts[i + 1];
            var dir = Vector3.Normalize((q - p) with { Y = 0 });
            var side = new Vector3(-dir.Z, 0, dir.X);
            float len = Vector3.Distance(p with { Y = 0 }, q with { Y = 0 });
            // Side samples near a corner would land in the next leg's interior: skip the joint area there.
            float t0 = i > 0 ? hw + Spec.Wall : 0.5f, t1 = len - (i + 2 < pts.Count ? hw + Spec.Wall : 0.5f);
            for (float t = t0; t < t1; t += 0.5f)
            {
                var c = p + dir * t;
                float floor = i == stair ? MathF.Max(p.Y, q.Y) : p.Y;    // above the top step on the stair leg
                float low = i == stair ? MathF.Min(p.Y, q.Y) : p.Y;
                Assert.False(Solid(g, c with { Y = floor + 1.5f }), $"blocked at {c} (segment {i})");
                Assert.True(Solid(g, (c + side * (hw + mid)) with { Y = low + 1 }), $"wall hole at {c} (segment {i})");
                Assert.True(Solid(g, (c - side * (hw + mid)) with { Y = low + 1 }), $"wall hole at {c} (segment {i})");
                Assert.True(Solid(g, c with { Y = low - mid }), $"floor hole at {c} (segment {i})");
                Assert.True(Solid(g, c with { Y = MathF.Max(p.Y, q.Y) + Spec.Height + mid }), $"ceiling hole at {c} (segment {i})");
            }
        }
    }

    [Fact]
    public void OuterCornerIsClosed()
    {
        // +X then turns north (+Z): the outer corner is at the far -Z/+X edge of the turn.
        var a = new Doorway(new Vector3(0, 0, 0), Vector3.UnitX, 0.5f);
        var b = new Doorway(new Vector3(15, 0, 12), -Vector3.UnitZ, 0.5f);
        var g = Connect.Corridor(a, b, Spec, out _);
        Assert.True(Solid(g, new Vector3(15 + 1.5f + 0.25f, 1, -1.5f - 0.25f)));
    }

    [Fact]
    public void StraightCorridorFacingDoors()
    {
        var a = new Doorway(new Vector3(0, 0, 0), Vector3.UnitX, 0.5f);
        var b = new Doorway(new Vector3(20, 0, 0), -Vector3.UnitX, 0.5f);
        var pts = Connect.Route(a, b, Spec.Width, out int stair);
        Assert.Equal(-1, stair);
        Assert.Equal(2, pts.Count);
        Assert.Equal(new Vector3(0.5f, 0, 0), pts[0]);
        Assert.Equal(new Vector3(19.5f, 0, 0), pts[^1]);
        AssertWalkableAndSealed(a, b);
        // Both ends are open.
        var g = Connect.Corridor(a, b, Spec, out _);
        Assert.False(Solid(g, new Vector3(0.6f, 1.5f, 0)));
        Assert.False(Solid(g, new Vector3(19.4f, 1.5f, 0)));
    }

    [Fact]
    public void CornerAndOffsetDoors()
    {
        // A faces +X, B faces -Z (its room is to the north... corridor turns once).
        AssertWalkableAndSealed(new Doorway(new Vector3(0, 0, 0), Vector3.UnitX, 0.5f), new Doorway(new Vector3(15, 0, 12), -Vector3.UnitZ, 0.5f));
        // Facing doors that don't line up: an S-bend.
        AssertWalkableAndSealed(new Doorway(new Vector3(0, 0, 0), Vector3.UnitX, 0.5f), new Doorway(new Vector3(20, 0, 8), -Vector3.UnitX, 0.5f));
    }

    [Fact]
    public void HeightDifferenceGetsStairsOrRamp()
    {
        var a = new Doorway(new Vector3(0, 0, 0), Vector3.UnitX, 0.5f);
        var b = new Doorway(new Vector3(24, 3, 0), -Vector3.UnitX, 0.5f);
        var g = Connect.Corridor(a, b, Spec, out var warning);
        Assert.Null(warning);
        int steps = g.Children.Count(c => c.Name.StartsWith("Step"));
        Assert.Equal(12, steps);                         // 3 m / 0.25 m
        AssertWalkableAndSealed(a, b);

        var ramp = Connect.Corridor(a, b, new CorridorSpec { Stairs = false }, out _);
        Assert.Single(ramp.Children, c => c.Name == "Ramp");

        Connect.Corridor(a, new Doorway(new Vector3(6, 8, 0), -Vector3.UnitX, 0.5f), Spec, out warning);
        Assert.NotNull(warning);                         // 8 m up over 5 m
    }

    [Fact]
    public void CarveOpensTheWall()
    {
        var wall = new BrushNode { Name = "Wall", Position = new Vector3(0, 0, 0), Brush = BrushPrimitives.Box(new Vector3d(-0.5, 0, -5), new Vector3d(0, 4, 5), "wall") };
        var door = new Doorway(new Vector3(-0.5f, 0, 0), Vector3.UnitX, 0.5f);
        var (min, max) = Connect.DoorBox(door, Spec);
        var pieces = Connect.Carve(wall, min, max);
        Assert.NotNull(pieces);
        Assert.True(pieces!.Count >= 2);
        Assert.DoesNotContain(pieces, p => p.Contains(new Vector3d(-0.25, 1.5, 0), 1e-3));
        Assert.Contains(pieces, p => p.Contains(new Vector3d(-0.25, 1.5, 4), 1e-3));
        // A brush far away isn't touched.
        var other = new BrushNode { Brush = BrushPrimitives.Box(new Vector3d(10, 0, 10), new Vector3d(11, 1, 11), "x") };
        Assert.Null(Connect.Carve(other, min, max));
    }

    [Fact]
    public void TeleporterPairIsLinked()
    {
        var (tp, dest) = Connect.TeleporterPair(new Vector3(1, 0, 2), new Vector3(50, 4, 3), 90, "tp_1");
        Assert.Equal("tp_1", tp.Properties["target"]);
        Assert.Equal("tp_1", dest.Properties["targetname"]);
        Assert.Single(tp.Children.OfType<BrushNode>(), b => b.Role == BrushRole.Trigger);
    }
}
