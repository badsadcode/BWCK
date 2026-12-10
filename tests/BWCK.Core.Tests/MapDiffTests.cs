using System.Numerics;
using BWCK.Core.Blueprints;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Core.Serialization;
using Xunit;

namespace BWCK.Core.Tests;

public class MapDiffTests
{
    // A small "blockout": a hall group with a floor and a corridor, a light and a note.
    private static Scene Blockout()
    {
        var s = new Scene { Name = "Blockout" };
        var hall = new GroupNode { Name = "Hall" };
        hall.AddChild(new BrushNode { Name = "Floor", Brush = BrushPrimitives.Box(new Vector3d(0, -1, 0), new Vector3d(10, 0, 10), "concrete") });
        hall.AddChild(new BrushNode { Name = "Corridor", Brush = BrushPrimitives.Box(new Vector3d(10, -1, 4), new Vector3d(24, 0, 6), "concrete") });
        s.Root.AddChild(hall);
        s.Root.AddChild(new LightNode { Name = "Lamp", Position = new Vector3(5, 3, 5) });
        s.Root.AddChild(new BrushNode { Name = "Pillar 3", Brush = BrushPrimitives.Box(new Vector3d(4, 0, 4), new Vector3d(5, 3, 5), "stone") });
        return s;
    }

    private static Scene Copy(Scene s) => SceneSerializer.Deserialize(SceneSerializer.Serialize(s));
    private static T Find<T>(Scene s, string name) where T : SceneNode => s.AllNodes().OfType<T>().Single(n => n.Name == name);
    private static string Run(Scene a, Scene b) => MapDiff.Format(MapDiff.Compare(a, b));

    [Fact]
    public void IdenticalMapsHaveNoChanges()
    {
        var a = Blockout();
        Assert.Equal("No changes.", Run(a, Copy(a)));
    }

    [Fact]
    public void TomsTweaksReadLikeSentences()
    {
        var a = Blockout();
        var b = Copy(a);
        Find<GroupNode>(b, "Hall").Position = new Vector3(2, 0, 0);                 // the whole hall, 2 m east
        var corridor = Find<BrushNode>(b, "Corridor");                              // 14 m long -> 10 m long
        corridor.Brush = BrushPrimitives.Box(new Vector3d(10, -1, 4), new Vector3d(20, 0, 6), "concrete");
        Find<BrushNode>(b, "Pillar 3").RemoveFromParent();
        Find<LightNode>(b, "Lamp").Intensity = 3f;
        b.Root.AddChild(new NoteNode { Name = "Note", Author = "Tom", Text = "too long, cut in half?", Position = new Vector3(15, 1, 5) });
        b.Root.AddChild(new BrushNode { Name = "Ramp", Brush = BrushPrimitives.Box(new Vector3d(7, 0, -4), new Vector3d(9, 1, -2), "concrete") });

        var text = Run(a, b);
        var lines = text.Split('\n').Select(l => l.TrimEnd()).ToList();
        Assert.StartsWith("Added     note (Tom) at (15, 1, 5): \"too long, cut in half?\"", lines[0]);   // notes first
        Assert.Contains("Moved     group \"Hall\" 2 m east (with its 2 children)", lines);
        Assert.Contains(lines, l => l.StartsWith("Resized   brush \"Corridor\" 14 → 10 m east-west (east side 4 m west)"));
        Assert.Contains("Deleted   brush \"Pillar 3\"", lines);
        Assert.Contains("Changed   light \"Lamp\" Intensity: 1.5 → 3", lines);
        Assert.Contains(lines, l => l.StartsWith("Added     brush \"Ramp\" at (8, 0.5, -3)"));
        // Moving the group must not also report its two brushes as moved.
        Assert.DoesNotContain(lines, l => l.Contains("\"Floor\""));
    }

    [Fact]
    public void BlueprintRebuildsPairByNameWhenIdsChange()
    {
        var a = Blockout();
        var b = Copy(a);
        foreach (var n in b.AllNodes()) n.Id = Guid.NewGuid();                      // as a rebuild would
        Find<BrushNode>(b, "Floor").Brush = BrushPrimitives.Box(new Vector3d(0, -1, 0), new Vector3d(10, 0, 10), "grass");
        var lines = Run(a, b).Split('\n');
        Assert.Equal("Material  brush \"Floor\" concrete → grass", Assert.Single(lines));
    }

    [Fact]
    public void VertexEditsAreReshapesAndNotesTrackDone()
    {
        var a = Blockout();
        var note = new NoteNode { Name = "Note", Author = "Sage", Text = "Is this pillar in the way?", Position = new Vector3(4, 1, 4) };
        a.Root.AddChild(note);
        var b = Copy(a);
        var pillar = Find<BrushNode>(b, "Pillar 3");
        pillar.Brush = VertexEdit.MoveVertices(pillar.Brush, new[] { new Vector3d(5, 3, 5) }, new Vector3d(0, -1, 0), out _)!;
        b.AllNodes().OfType<NoteNode>().Single().Done = true;

        var lines = Run(a, b).Split('\n').Select(l => l.TrimEnd()).ToList();
        Assert.Equal("Done      note (Sage) at (4, 1, 4) \"Is this pillar in the way?\"", lines[0]);
        Assert.Contains("Reshaped  brush \"Pillar 3\" (corners moved, same extent)", lines);
    }

    [Fact]
    public void DirectionsUseCompassWords()
    {
        Assert.Equal("2 m east, 3 m north, 1 m up", MapDiff.Direction(new Vector3(2, 1, -3)));
        Assert.Equal("in place", MapDiff.Direction(Vector3.Zero));
    }
}
