using System.Numerics;
using System.Text.Json.Nodes;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Core.Physics;
using BWCK.Core.Serialization;
using BWCK.Core.Undo;
using BWCK.IO;
using Xunit;

namespace BWCK.Core.Tests;

public class SceneTests
{
    private static Scene MakeScene()
    {
        var s = new Scene { Name = "Test" };
        var floor = new BrushNode { Name = "Floor", Brush = BrushPrimitives.Box(new Vector3d(-10, -0.5, -10), new Vector3d(10, 0, 10), "concrete") };
        var wall = new BrushNode { Name = "Wall", Position = new Vector3(0, 1.5f, -5), Brush = BrushPrimitives.Box(new Vector3d(-5, -1.5, -0.25), new Vector3d(5, 1.5, 0.25), "brick") };
        var group = new GroupNode { Name = "Props" };
        s.Root.AddChild(floor);
        s.Root.AddChild(group);
        group.AddChild(wall);
        s.Root.AddChild(new LightNode { Name = "Lamp", Position = new Vector3(0, 3, 0), Type = LightType.Spot, Rotation = new Vector3(-90, 0, 0) });
        var e = new EntityNode { Name = "Start", ClassName = "player_start", Position = new Vector3(0, 0, 3) };
        e.Properties["team"] = "red";
        s.Root.AddChild(e);
        var t = new TerrainNode { Resolution = 17, Size = 64, Position = new Vector3(0, -1, 100) };
        t.Sculpt(Vector3.Zero, 10, 2, TerrainBrushMode.Raise);
        s.Root.AddChild(t);
        s.Root.AddChild(new PathNode { Name = "Road", RoadWidth = 6, Points = { new(0, 0, 0), new(20, 0, 0), new(20, 0, 20) } });
        return s;
    }

    [Fact]
    public void SaveLoad_RoundTrip()
    {
        var s = MakeScene();
        var json = SceneSerializer.Serialize(s);
        var back = SceneSerializer.Deserialize(json);
        Assert.Equal(SceneSerializer.Serialize(back), json);
        var wall = back.AllNodes().OfType<BrushNode>().Single(b => b.Name == "Wall");
        Assert.Equal("Props", wall.Parent!.Name);
        Assert.Equal(6, wall.Brush.Faces.Count);
        Assert.True(wall.Brush.IsValid);
        Assert.Equal("red", back.AllNodes().OfType<EntityNode>().Single().Properties["team"]);
        var terrain = back.AllNodes().OfType<TerrainNode>().Single();
        Assert.Equal(17, terrain.Resolution);
        Assert.Equal(s.AllNodes().OfType<TerrainNode>().Single().Heights, terrain.Heights);
    }

    [Fact]
    public void Undo_Redo_ModifyAddRemove()
    {
        var s = MakeScene();
        var undo = new UndoStack();
        var original = SceneSerializer.Serialize(s);

        var wall = s.AllNodes().OfType<BrushNode>().Single(b => b.Name == "Wall");
        var tx = new ChangeTransaction(s, "Move");
        tx.Modify(wall);
        wall.Position += new Vector3(1, 0, 0);
        wall.Brush.Translate(new Vector3d(0, 1, 0));
        undo.Push(tx.Commit());

        tx = new ChangeTransaction(s, "Add");
        tx.Add(new LightNode { Name = "New" });
        undo.Push(tx.Commit());

        tx = new ChangeTransaction(s, "Delete group");
        tx.Remove(s.AllNodes().OfType<GroupNode>().Single());
        undo.Push(tx.Commit());

        tx = new ChangeTransaction(s, "Env");
        tx.ModifySceneSettings();
        s.Environment.SunIntensity = 5;
        undo.Push(tx.Commit());

        var modified = SceneSerializer.Serialize(s);
        Assert.NotEqual(original, modified);

        while (undo.CanUndo) undo.Undo(s);
        Assert.Equal(original, SceneSerializer.Serialize(s));

        while (undo.CanRedo) undo.Redo(s);
        Assert.Equal(modified, SceneSerializer.Serialize(s));
    }

    [Fact]
    public void Rollback_RestoresState()
    {
        var s = MakeScene();
        var original = SceneSerializer.Serialize(s);
        var tx = new ChangeTransaction(s, "Drag");
        var floor = s.AllNodes().First();
        tx.Modify(floor);
        floor.Position = new Vector3(100, 0, 0);
        tx.Add(new GroupNode());
        tx.Rollback();
        Assert.Equal(original, SceneSerializer.Serialize(s));
    }

    [Fact]
    public void Export_Glb_ContainsNodesLightsAndExtras()
    {
        var s = MakeScene();
        var dir = Directory.CreateTempSubdirectory("bwck");
        var path = Path.Combine(dir.FullName, "test.glb");
        var exporter = new GltfExporter(s, new ProjectPaths(dir.FullName), _ => null);
        exporter.Export(path);
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(Path.ChangeExtension(path, ".entities.json")));

        var model = SharpGLTF.Schema2.ModelRoot.Load(path);
        var names = model.LogicalNodes.Select(n => n.Name).ToList();
        Assert.Contains("worldspawn-col", names);
        Assert.Contains("Start", names);
        Assert.Contains(names, n => n.StartsWith("Terrain"));
        Assert.Single(model.LogicalPunctualLights);
        var start = model.LogicalNodes.Single(n => n.Name == "Start");
        var extras = start.Extras as JsonObject;
        Assert.Equal("player_start", (string?)extras!["bwck"]!["classname"]);
        Assert.Equal("red", (string?)extras["bwck"]!["properties"]!["team"]);
        Assert.NotNull(model.LogicalScenes[0].Extras);

        // Import the exported file back as a model: it must contain triangles.
        var mesh = ModelImporter.Load(path);
        Assert.True(mesh.TriangleCount > 12);
    }

    [Fact]
    public void Export_BrushWithPropertiesStaysSeparateWhenMerging()
    {
        var s = MakeScene();
        Assert.True(s.Export.MergeBrushes);
        var rod = new BrushNode { Name = "GlowRod", Brush = BrushPrimitives.Box(new Vector3d(0, 1.5, 3), new Vector3d(4, 2, 3.5), "dev_grid") };
        rod.Properties["glow"] = "2.0";
        rod.Properties["glow_color"] = "0078AA";
        s.Root.AddChild(rod);
        var dir = Directory.CreateTempSubdirectory("bwck");
        var path = Path.Combine(dir.FullName, "rod.glb");
        new GltfExporter(s, new ProjectPaths(dir.FullName), _ => null).Export(path);

        var model = SharpGLTF.Schema2.ModelRoot.Load(path);
        var node = model.LogicalNodes.Single(n => n.Name.StartsWith("GlowRod"));
        Assert.NotNull(node.Mesh);
        var props = (node.Extras as JsonObject)!["bwck"]!["properties"]!;
        Assert.Equal("2.0", (string?)props["glow"]);
        Assert.Equal("0078AA", (string?)props["glow_color"]);
        Assert.Contains(model.LogicalNodes, n => n.Name.StartsWith("worldspawn")); // the rest still merges
    }

    [Fact]
    public void Export_DuplicateNamesGetNumbered()
    {
        var s = MakeScene();
        for (int i = 0; i < 3; i++)
        {
            var b = new BrushNode { Name = "Floor", Brush = BrushPrimitives.Box(new Vector3d(i * 2, 0, 0), new Vector3d(i * 2 + 1, 1, 1), "dev_grid") };
            b.Properties["part"] = "room:1/floor"; // kept separate when merging
            s.Root.AddChild(b);
        }
        var dir = Directory.CreateTempSubdirectory("bwck");
        var path = Path.Combine(dir.FullName, "floors.glb");
        new GltfExporter(s, new ProjectPaths(dir.FullName), _ => null).Export(path);
        var names = SharpGLTF.Schema2.ModelRoot.Load(path).LogicalNodes.Select(n => n.Name).Where(n => n.StartsWith("Floor")).ToList();
        Assert.Equal(3, names.Distinct().Count());
        Assert.Contains("Floor 2-col", names);
    }

    [Fact]
    public void Obj_Import()
    {
        var dir = Directory.CreateTempSubdirectory("bwck");
        File.WriteAllText(Path.Combine(dir.FullName, "q.mtl"), "newmtl red\nKd 1 0 0\n");
        var obj = Path.Combine(dir.FullName, "q.obj");
        File.WriteAllText(obj, "mtllib q.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nusemtl red\nf 1/1 2/1 3/1 4/1\n");
        var mesh = ModelImporter.Load(obj);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(1f, mesh.SubMeshes.Single().Material!.BaseColor.X, 3);
    }

    [Fact]
    public void Walker_StandsOnFloor_AndIsBlockedByWall()
    {
        var s = MakeScene();
        var world = SceneCollision.Build(s, _ => null);
        Assert.True(world.TriangleCount > 0);
        var walker = new WalkController(world, new Vector3(0, 3, 0), 0);
        for (int i = 0; i < 120; i++) walker.Update(1 / 60f, default);
        Assert.InRange(walker.EyePosition.Y - walker.EyeHeight, -0.05f, 0.1f);

        // Walk toward -Z into the wall at z = -5 (wall face at z = -4.75).
        for (int i = 0; i < 300; i++) walker.Update(1 / 60f, new ControlInput { Forward = 1 });
        Assert.True(walker.EyePosition.Z > -4.75f, $"walked through wall: {walker.EyePosition}");
        Assert.True(walker.EyePosition.Z < -3.5f, $"didn't walk: {walker.EyePosition}");
    }

    [Fact]
    public void Driver_SitsOnRoad()
    {
        var s = MakeScene();
        var world = SceneCollision.Build(s, _ => null);
        var car = new DriveController(world, new Vector3(5, 2, 0), -90);
        for (int i = 0; i < 120; i++) car.Update(1 / 60f, default);
        Assert.InRange(car.Position.Y, 0.4f, 1.0f);
        for (int i = 0; i < 60; i++) car.Update(1 / 60f, new ControlInput { Forward = 1 });
        Assert.True(car.Position.X > 5.5f, $"car didn't move along +X: {car.Position}");
    }
}
