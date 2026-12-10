using System.Numerics;
using BWCK.Core.Blueprints;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Core.Serialization;
using Xunit;

namespace BWCK.Core.Tests;

public class BlueprintTests
{
    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "BWCK.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }

    [Fact]
    public void ExampleBlueprintBuildsWithoutWarnings()
    {
        var scene = new Scene();
        var (group, warnings) = BlueprintBuilder.Apply(scene, File.ReadAllText(RepoFile("examples/outpost.blueprint.json")));
        Assert.Empty(warnings);
        Assert.Equal("Outpost", group.Name);
        Assert.All(group.SelfAndDescendants().OfType<BrushNode>(), b => Assert.True(b.Brush.IsValid, b.Name));
        Assert.Single(scene.AllNodes().OfType<EntityNode>(), e => e.ClassName == "player_start");
        Assert.Equal(3, scene.AllNodes().OfType<NoteNode>().Count());
        Assert.NotNull(scene.FindMaterial("metal_floor"));
        Assert.Equal(220, scene.Environment.SunAzimuth);
    }

    [Fact]
    public void RoomDoorCutsAnOpening()
    {
        var scene = new Scene();
        BlueprintBuilder.Apply(scene, """
            { "items": [ { "type": "room", "name": "R", "pos": [0,0,0], "size": [10,3,10], "doors": [ { "side": "south", "width": 2, "height": 2 } ] } ] }
            """);
        var brushes = scene.AllNodes().OfType<BrushNode>().ToList();
        // A point in the middle of the doorway (south wall at z = 5..5.25) must be free, the wall beside it solid.
        bool Solid(Vector3 p) => brushes.Any(b => b.Brush.Contains(Vector3d.From(Vector3.Transform(p, Inv(b.WorldMatrix)))));
        Assert.False(Solid(new Vector3(0, 1, 5.1f)));
        Assert.True(Solid(new Vector3(3, 1, 5.1f)));
        Assert.True(Solid(new Vector3(0, 2.5f, 5.1f))); // lintel above the door
    }

    [Fact]
    public void CorridorConnectsSegmentsAndOpensEnds()
    {
        var scene = new Scene();
        BlueprintBuilder.Apply(scene, """
            { "items": [ { "type": "corridor", "points": [[0,0],[10,0],[10,10]], "width": 2, "height": 3 } ] }
            """);
        var brushes = scene.AllNodes().OfType<BrushNode>().ToList();
        bool Solid(Vector3 p) => brushes.Any(b => b.Brush.Contains(Vector3d.From(Vector3.Transform(p, Inv(b.WorldMatrix)))));
        Assert.False(Solid(new Vector3(5, 1, 0)));     // inside segment 1
        Assert.False(Solid(new Vector3(10, 1, 0)));    // the corner
        Assert.False(Solid(new Vector3(10, 1, 5)));    // inside segment 2
        Assert.False(Solid(new Vector3(-0.1f, 1, 0))); // open start
        Assert.True(Solid(new Vector3(5, 1, 1.1f)));   // side wall
        Assert.True(Solid(new Vector3(5, -0.1f, 0)));  // floor
    }

    [Fact]
    public void RebuildReplacesOnlyItsOwnGroup()
    {
        var scene = new Scene();
        var handMade = new BrushNode { Name = "Tom's box", Brush = BWCK.Core.Geometry.BrushPrimitives.Box(new(0, 0, 0), new(1, 1, 1), "wood") };
        scene.Root.AddChild(handMade);
        const string v1 = """{ "id": "bp", "items": [ { "type": "box", "name": "A", "pos": [0,0,0], "size": [1,1,1] } ] }""";
        const string v2 = """{ "id": "bp", "items": [ { "type": "box", "name": "B", "pos": [5,0,0], "size": [1,1,1] }, { "type": "box", "name": "C", "pos": [9,0,0], "size": [1,1,1] } ] }""";
        var (g1, _) = BlueprintBuilder.Apply(scene, v1);
        var (g2, _) = BlueprintBuilder.Apply(scene, v2);
        Assert.Equal(g1.Id, g2.Id);
        Assert.Single(scene.Root.Children, c => c.Properties.ContainsKey(BlueprintBuilder.IdProperty));
        Assert.Contains(handMade, scene.Root.Children);
        Assert.Equal(new[] { "B", "C" }, g2.Children.Select(c => c.Name));
    }

    [Fact]
    public void ErrorsSayWhichItem()
    {
        var ex = Assert.Throws<BlueprintException>(() => BlueprintBuilder.Apply(new Scene(), """
            { "items": [ { "type": "box", "pos": [0,0,0], "size": [1,1,1] }, { "type": "entity", "name": "Bob" } ] }
            """));
        Assert.Contains("items[1]", ex.Message);
        Assert.Contains("class", ex.Message);
    }

    [Fact]
    public void NotesRoundTripAndLeadTheBrief()
    {
        var scene = new Scene { Name = "T" };
        scene.Root.AddChild(new NoteNode { Name = "Enemy spot", Kind = NoteKind.Placeholder, Wants = "enemy: sniper", Text = "On the roof", Author = "Tom", Position = new Vector3(3, 6, -2), Rotation = new Vector3(0, 90, 0) });
        var loaded = SceneSerializer.Deserialize(SceneSerializer.Serialize(scene));
        var note = Assert.Single(loaded.AllNodes().OfType<NoteNode>());
        Assert.Equal("enemy: sniper", note.Wants);
        Assert.Equal(NoteKind.Placeholder, note.Kind);

        var brief = MapDescriber.Describe(loaded);
        Assert.Contains("wants: enemy: sniper", brief);
        Assert.Contains("(3, 6, -2)", brief);
        Assert.Contains("yaw 90°", brief);
        Assert.True(brief.IndexOf("On the roof", StringComparison.Ordinal) < brief.IndexOf("## Layout", StringComparison.Ordinal));
    }

    [Fact]
    public void BrushEntityWithoutPosUsesWorldCoordinates()
    {
        var scene = new Scene();
        BlueprintBuilder.Apply(scene, """
            { "items": [ { "type": "entity", "class": "trigger_volume", "brushes": [ { "type": "box", "role": "trigger", "min": [-14,0,2], "max": [-4,2,8] } ] },
                         { "type": "entity", "class": "trigger_volume", "pos": [10,0,0], "brushes": [ { "type": "box", "min": [-1,0,-1], "max": [1,2,1] } ] } ] }
            """);
        var ents = scene.AllNodes().OfType<EntityNode>().ToList();
        Assert.Equal(new Vector3(-9, 0, 5), ents[0].Position);
        var wb = ents[0].Children[0].WorldBounds();
        Assert.Equal(-14, wb.Min.X, 3); Assert.Equal(8, wb.Max.Z, 3);
        Assert.Equal(9, ents[1].Children[0].WorldBounds().Min.X, 3); // with pos: local
    }

    [Theory]
    [InlineData(true, 7f)]   // Tom's case: closed 32 x 3 loop, road wider than the short sides
    [InlineData(false, 4f)]  // open L with a gentle and a sharp corner
    public void RoadCornersNeverFoldOrSpike(bool closed, float width)
    {
        var path = closed
            ? new PathNode { Closed = true, RoadWidth = width, Points = new() { new(-16, 0, 14), new(16, 0, 14), new(16, 0, 17), new(-16, 0, 17) } }
            : new PathNode { RoadWidth = width, Points = new() { new(0, 0, 0), new(20, 0, 0), new(30, 0, 5), new(30, 0, 25) } };
        var mesh = BWCK.Core.Meshing.Meshers.BuildRoad(path);
        var idx = mesh.SubMeshes.SelectMany(sm => sm.Indices).ToList();
        Assert.NotEmpty(idx);
        for (int i = 0; i < idx.Count; i += 3)
        {
            var a = mesh.Positions[idx[i]]; var b = mesh.Positions[idx[i + 1]]; var c = mesh.Positions[idx[i + 2]];
            Assert.True(Vector3.Cross(b - a, c - a).Y >= -1e-4f, "triangle faces down");
        }
        // No vertex may be further from the center line than half the width (spikes were up to ~2x).
        foreach (var v in mesh.Positions)
        {
            float best = float.MaxValue;
            var pts = path.Points; int n = closed ? pts.Count : pts.Count - 1;
            for (int s = 0; s < n; s++) best = MathF.Min(best, SegDist(new Vector2(v.X, v.Z), new(pts[s].X, pts[s].Z), new(pts[(s + 1) % pts.Count].X, pts[(s + 1) % pts.Count].Z)));
            Assert.True(best <= width / 2 * 1.5f + 1e-3f, $"vertex {v} sticks out ({best:0.00} m from the path)");
        }
    }

    private static float SegDist(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a; float t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    private static Matrix4x4 Inv(Matrix4x4 m) { Matrix4x4.Invert(m, out var i); return i; }
}
