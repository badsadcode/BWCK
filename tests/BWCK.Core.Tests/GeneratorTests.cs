using System.Numerics;
using BWCK.Core.Blueprints;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Generator;
using BWCK.Generator.Bwck;
using Xunit;

namespace BWCK.Core.Tests;

public class GeneratorTests
{
    private static (Level Level, GroupNode Group, Scene Scene) Make(GenPreset preset, int seed, double wall = 0.5)
    {
        var s = new GeneratorSettings { Preset = preset, Seed = seed, WallThickness = wall };
        var level = LevelGenerator.Generate(s);
        var scene = new Scene();
        var group = LevelGenerator.ToGroup(level, s, scene);
        scene.Root.AddChild(group);
        return (level, group, scene);
    }

    [Fact]
    public void SameSeedSameLevel()
    {
        string Sig(GroupNode g) => string.Join(";", g.SelfAndDescendants().OfType<BrushNode>().Select(b => $"{b.Position}:{b.Brush.Vertices().Count}"));
        Assert.Equal(Sig(Make(GenPreset.Compact, 11).Group), Sig(Make(GenPreset.Compact, 11).Group));
        Assert.NotEqual(Sig(Make(GenPreset.Compact, 11).Group), Sig(Make(GenPreset.Compact, 12).Group));
    }

    [Theory]
    [InlineData(GenPreset.Compact)]
    [InlineData(GenPreset.Classic)]
    [InlineData(GenPreset.Station)]
    [InlineData(GenPreset.Arena)]
    [InlineData(GenPreset.Dungeon)]
    public void PresetsGiveValidEditableLevels(GenPreset preset)
    {
        var (level, group, scene) = Make(preset, 3);
        var brushes = group.SelfAndDescendants().OfType<BrushNode>().ToList();
        Assert.NotEmpty(brushes);
        Assert.All(brushes, b => Assert.True(b.Brush.IsValid, b.Name));
        Assert.All(brushes.SelectMany(b => b.Brush.Faces), f => Assert.NotNull(scene.FindMaterial(f.Material)));
        // One sub-group per room the level has (a room may own no brushes only when merged into a hall).
        var roomGroups = group.Children.Count(c => c.Properties.TryGetValue("owner", out var o) && o.StartsWith("room:"));
        Assert.True(roomGroups >= level.Rooms.Count / 2, $"{roomGroups} room groups for {level.Rooms.Count} rooms");
        var starts = scene.AllNodes().OfType<EntityNode>().Count(e => e.ClassName is "player_start" or "spawn_point");
        Assert.True(starts >= 1);
    }

    /// <summary>The hollow shell must still be sealed: just past every wall, floor and ceiling of the open space
    /// there is a brush. Checked from the centre of every open cell, in all six directions.</summary>
    [Fact]
    public void ShellIsSealed()
    {
        var (level, group, _) = Make(GenPreset.Classic, 5, wall: 0.5);
        var (checks, misses) = Holes(level, group);
        Assert.True(checks > 100);
        Assert.True(misses.Count == 0, $"{misses.Count}/{checks} holes, e.g. {string.Join(", ", misses.Take(5))}");

        // ...and the check can fail: take one wall away and it finds the hole.
        group.SelfAndDescendants().OfType<BrushNode>().First(b => b.Name == "Wall").RemoveFromParent();
        Assert.NotEmpty(Holes(level, group).Misses);
    }

    private static (int Checks, List<string> Misses) Holes(Level level, GroupNode group)
    {
        var brushes = group.SelfAndDescendants().OfType<BrushNode>().Where(b => b.Role == BrushRole.Solid)
            .Select(b => (Node: b, Bounds: b.WorldBounds())).ToList();
        bool Solid(Vector3 p) => brushes.Any(b => b.Bounds.Contains(p) && b.Node.Brush.Contains(Vector3d.From(p - b.Node.Position)));
        Vector3 W(double x, double y, double z) => new((float)(x / 32), (float)(z / 32), (float)(-y / 32));
        bool Open(Cell c, double z) => level.Spans.TryGetValue(c, out var sp) && sp.Any(s => s.Floor <= z && z < s.Ceil);
        bool Special(Cell c) => level.Diag.ContainsKey(c) || level.Glass.Contains(c) || level.Sky.Contains(c)
                                || level.CeilSlope.ContainsKey(c) || level.FloorSlope.ContainsKey(c);

        int checks = 0;
        var misses = new List<string>();
        foreach (var (c, spans) in level.Spans)
        {
            if (Special(c)) continue;
            foreach (var s in spans)
            {
                double z = (s.Floor + s.Ceil) / 2.0, cx = (c.X + 0.5) * 32, cy = (c.Y + 0.5) * 32;
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    var n = c.Offset(dx, dy);
                    if (Open(n, z) || Special(n) || level.Spans.ContainsKey(n) && level.Spans[n].Any(x => x.Floor < s.Ceil && s.Floor < x.Ceil)) continue;
                    checks++;
                    var p = W(cx + dx * 24, cy + dy * 24, z);   // 8 units (0.25 m) into the wall
                    if (!Solid(p)) misses.Add($"wall {c}→{n} z{z}");
                }
                checks += 2;
                if (!Solid(W(cx, cy, s.Floor - 8))) misses.Add($"floor {c} z{s.Floor}");
                if (!Solid(W(cx, cy, s.Ceil + 8))) misses.Add($"ceiling {c} z{s.Ceil}");
            }
        }
        return (checks, misses);
    }

    [Fact]
    public void BlueprintGeneratedItem()
    {
        BlueprintGenerator.Register();
        var scene = new Scene();
        var (group, warnings) = BlueprintBuilder.Apply(scene, """
            { "name": "Gen test", "items": [
              { "type": "generated", "name": "West wing", "preset": "compact", "seed": 4, "pos": [100, 0, 0],
                "wallThickness": 0.25, "settings": { "pillars": false } } ] }
            """);
        Assert.Empty(warnings);
        var gen = Assert.Single(group.Children);
        Assert.Equal("West wing", gen.Name);
        Assert.Equal(new Vector3(100, 0, 0), gen.Position);
        Assert.Equal("compact", gen.Properties["preset"]);
        Assert.NotEmpty(gen.SelfAndDescendants().OfType<BrushNode>());

        Assert.Throws<BlueprintException>(() => BlueprintBuilder.Apply(new Scene(), """{ "items": [ { "type": "generated", "flavour": "spicy" } ] }"""));
    }

    [Fact]
    public void SecondLevelGoesBesideTheFirst()
    {
        var scene = new Scene();
        var a = LevelGenerator.GenerateGroup(new GeneratorSettings { Preset = GenPreset.Compact, Seed = 1 }, scene);
        scene.Root.AddChild(a);
        var b = LevelGenerator.GenerateGroup(new GeneratorSettings { Preset = GenPreset.Compact, Seed = 2 }, scene);
        LevelGenerator.PlaceBeside(b, scene, 16);
        var ba = LevelGenerator.BrushBounds(a); var bb = LevelGenerator.BrushBounds(b);
        Assert.InRange(bb.Min.X - ba.Max.X, 15, 17);
        Assert.InRange(MathF.Abs(bb.Min.Y - ba.Min.Y), 0, 0.25f);
    }
    [Fact]
    public void MaterialThemesPerRoom()
    {
        var s = new GeneratorSettings { Preset = GenPreset.Facility, Seed = 7, Themes = "concrete, Lab, office" };
        var level = LevelGenerator.Generate(s);
        var scene = new Scene();
        var group = LevelGenerator.ToGroup(level, s, scene);

        string ThemeOf(SceneNode g) => g.SelfAndDescendants().OfType<BrushNode>().SelectMany(b => b.Brush.Faces)
            .Select(f => f.Material).FirstOrDefault(m => m.EndsWith("_wall") && m != "gen_wall") ?? "";
        var rooms = group.Children.Where(c => c.Properties.TryGetValue("owner", out var o) && o.StartsWith("room:")).ToList();
        var used = rooms.Select(ThemeOf).Where(t => t != "").Distinct().ToList();
        Assert.True(used.Count >= 2, $"rooms should differ, got {string.Join(", ", used)}");
        Assert.All(used, t => Assert.Contains(t, new[] { "gen_concrete_wall", "gen_lab_wall", "gen_office_wall" }));

        // Connective spaces take the first theme.
        var corridors = group.Children.Where(c => c.Properties.TryGetValue("owner", out var o) && o.StartsWith("corridor:"));
        Assert.All(corridors.Select(ThemeOf).Where(t => t != ""), t => Assert.Equal("gen_concrete_wall", t));

        // Every face's material exists in the scene.
        var faces = group.SelfAndDescendants().OfType<BrushNode>().SelectMany(b => b.Brush.Faces).ToList();
        Assert.All(faces, f => Assert.NotNull(scene.FindMaterial(f.Material)));
    }

    [Fact]
    public void NoThemesMeansBaseMaterials()
    {
        var (_, group, _) = Make(GenPreset.Facility, 7);
        var mats = group.SelfAndDescendants().OfType<BrushNode>().SelectMany(b => b.Brush.Faces).Select(f => f.Material).ToHashSet();
        Assert.Contains("gen_wall", mats);
        Assert.DoesNotContain(mats, m => m.StartsWith("gen_") && m.Count(c => c == '_') > 1 && m.EndsWith("_wall"));
    }
}
