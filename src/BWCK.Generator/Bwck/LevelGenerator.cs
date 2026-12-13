using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using GBrush = BWCK.Generator.Export.Brush;

namespace BWCK.Generator.Bwck;

/// <summary>The generator's presets (NoorLevel's 19 + station). Names match <see cref="Recipes.Presets"/>.</summary>
public enum GenPreset
{
    Compact, Classic, Bunker, Fortress, Industrial, Compound, Techbase, Runekeep, Outpost, Grand,
    Facility, Complex, Dungeon, Wizard, Market, Arena, Ctf, Duel, Explore, Station,
}

/// <summary>What to generate. Shown in File ▸ Generate level… by the reflection PropertyGrid, written by
/// blueprints (<c>"type": "generated"</c>) and by <c>bwck-cli generate</c>. Dials at -1 keep the preset's value.</summary>
public sealed class GeneratorSettings
{
    [Category("Level"), Description("The kind of level: each preset is a recipe of rooms, architecture and dials.")]
    public GenPreset Preset { get; set; } = GenPreset.Classic;

    [Category("Level"), Description("Same preset + seed + settings = the same level, every time.")]
    public int Seed { get; set; } = 1;

    [Category("Level"), DisplayName("Map size (m)"), Range(0, 400), Description("The level's longer side in meters. 0 = whatever the preset gives.")]
    public int MapSize { get; set; }

    [Category("Level"), Range(0, 6), Description("Floors, 1 to 6. 0 = the preset's own.")]
    public int Storeys { get; set; }

    [Category("Level"), Range(-1, 2), Description("Key / locked door pairs (0–2). -1 = the preset's own.")]
    public int Keys { get; set; } = -1;

    [Category("Dials"), Range(-1, 1), Description("Bigger levels: more and larger rooms. -1 = preset.")] public double Scale { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Open areas and courtyards vs. closed rooms. -1 = preset.")] public double Openness { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Height differences, balconies, rooms over rooms. -1 = preset.")] public double Verticality { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Low ceilings, narrow corridors. -1 = preset.")] public double Claustrophobia { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Arenas, cover, fighting space. -1 = preset.")] public double Combat { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Side rooms and secrets. -1 = preset.")] public double Exploration { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Loops instead of dead ends. -1 = preset.")] public double Loopiness { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Grid-like and symmetric vs. organic. -1 = preset.")] public double Regularity { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Wider corridors, roomier rooms. -1 = preset.")] public double Spaciousness { get; set; } = -1;
    [Category("Dials"), Range(-1, 1), Description("Mix of room shapes and features. -1 = preset.")] public double Variety { get; set; } = -1;

    [Category("Output"), DisplayName("Wall thickness (m)"), Range(0, 4),
     Description("Thickness of walls, floors and ceilings. 0 = solid mass between the lowest and highest point (Quake style).")]
    public double WallThickness { get; set; } = 0.5;

    [Category("Output"), DisplayName("Lights"), Description("Add the generator's lights and torches as point lights.")]
    public bool Lights { get; set; } = true;

    [Category("Output"), DisplayName("Plan notes"), Description("Add editor notes with the level plan (critical path, keys, secret).")]
    public bool PlanNotes { get; set; } = true;

    [Category("Output"), DisplayName("Material themes"),
     Description("Comma-separated themes, e.g. \"concrete,lab,office\". Each room gets one (picked by seed); its floor, walls " +
                 "and ceiling use gen_<theme>_floor / _wall / _ceiling so a game can texture rooms differently. " +
                 "Corridors, stairwells and ladder shafts use the first theme. Empty = gen_floor / gen_wall / gen_ceiling everywhere.")]
    public string Themes { get; set; } = "";

    /// <summary>Any other generator setting by its name (<c>map_size</c>, <c>arch_style</c>…, see the generator's
    /// ConfigDocs). Applied last.</summary>
    [Browsable(false)]
    public Dictionary<string, object> Extra { get; set; } = new();

    public string PresetName => Preset.ToString().ToLowerInvariant();
}

/// <summary>
/// BWCK's built-in level generator: runs the forked NoorLevel generator and turns its level into an editable
/// BWCK group (one sub-group per room / corridor, entities and lights in the room they stand in).
///
/// Units: the generator works in Quake map units, Z up, 32 units = 1 m. BWCK is meters, Y up:
/// (x, y, z) → (x / 32, z / 32, -y / 32).
/// </summary>
public static class LevelGenerator
{
    public const float UnitsPerMeter = 32f;

    public static Level Generate(GeneratorSettings s)
    {
        var recipe = Recipes.Presets.TryGetValue(s.PresetName, out var p) ? p.Copy() : Recipes.Presets["classic"].Copy();
        void Dial(double v, Action<double> set) { if (v >= 0) set(Math.Min(1, v)); }
        Dial(s.Scale, v => recipe.Scale = v); Dial(s.Openness, v => recipe.Openness = v); Dial(s.Verticality, v => recipe.Verticality = v);
        Dial(s.Claustrophobia, v => recipe.Claustrophobia = v); Dial(s.Combat, v => recipe.Combat = v); Dial(s.Exploration, v => recipe.Exploration = v);
        Dial(s.Loopiness, v => recipe.Loopiness = v); Dial(s.Regularity, v => recipe.Regularity = v); Dial(s.Spaciousness, v => recipe.Spaciousness = v);
        Dial(s.Variety, v => recipe.Variety = v);
        var cfg = Recipes.Compile(recipe, s.Seed);
        if (s.MapSize > 0) cfg.MapSize = s.MapSize;
        if (s.Storeys > 0) cfg.Storeys = Math.Min(6, s.Storeys);
        if (s.Keys >= 0) cfg.Keys = Math.Min(2, s.Keys);
        if (s.Extra.Count > 0) Recipes.SetFields(cfg, s.Extra, merge: true);
        return Generator.Generate(cfg);
    }

    /// <summary>Generates and converts in one go; adds the materials it uses to <paramref name="scene"/>.</summary>
    public static GroupNode GenerateGroup(GeneratorSettings s, Scene scene) => ToGroup(Generate(s), s, scene);

    /// <summary>World bounds of the brushes under <paramref name="node"/> (empty if none).</summary>
    public static Bounds BrushBounds(SceneNode node)
    {
        var b = Bounds.Empty;
        foreach (var brush in node.SelfAndDescendants().OfType<BrushNode>()) b.Encapsulate(brush.WorldBounds());
        return b;
    }

    /// <summary>
    /// Moves a new (not yet added) level group so it sits east (+X) of everything already in the scene, <paramref name="gap"/>
    /// metres away, with its floor at the same height and its middle lined up in Z. Two generated levels side by side
    /// are then ready to be joined with the Connect tool. Does nothing in an empty scene.
    /// </summary>
    public static void PlaceBeside(GroupNode group, Scene scene, float gap = 16f)
    {
        var existing = BrushBounds(scene.Root);
        var mine = BrushBounds(group);
        if (existing.IsEmpty || mine.IsEmpty) return;
        var shift = new Vector3(existing.Max.X + gap - mine.Min.X, existing.Min.Y - mine.Min.Y, existing.Center.Z - mine.Center.Z);
        group.Position += new Vector3(MathF.Round(shift.X), MathF.Round(shift.Y * 4) / 4, MathF.Round(shift.Z));
    }

    // ------------------------------------------------------------------ materials

    /// <summary>Generator surface roles → BWCK materials (dev-grid colours, so it reads as a blockout).</summary>
    public static readonly (string Role, string Name, string Color, bool Grid, float Opacity, float Emission)[] Materials =
    {
        ("floor", "gen_floor", "#8c8070", true, 1, 0), ("wall", "gen_wall", "#b8b8bd", true, 1, 0),
        ("ceiling", "gen_ceiling", "#61666f", true, 1, 0), ("sky", "gen_sky", "#73a0e6", false, 1, 0),
        ("door", "gen_door", "#cc4033", false, 1, 0), ("door_blue", "gen_door_blue", "#3359d9", false, 1, 0),
        ("secret", "gen_secret", "#9973cc", false, 1, 0), ("lift", "gen_lift", "#f2bf26", false, 1, 0),
        ("ladder", "gen_ladder", "#8c5933", false, 1, 0), ("glass", "glass", "#a8d4e6", false, 0.35f, 0),
        ("water", "gen_water", "#3873b3", false, 0.5f, 0), ("hazard_slime", "gen_slime", "#59d933", false, 1, 0.6f),
        ("hazard_lava", "gen_lava", "#f2591a", false, 1, 2f), ("hazard_spikes", "gen_spikes", "#731f1a", false, 1, 0),
        ("trigger", "trigger", "#c050ff", false, 0.35f, 0),
    };

    private static string Mat(string role) => Materials.FirstOrDefault(m => m.Role == role).Name ?? "gen_wall";

    private static void EnsureMaterials(Scene scene)
    {
        foreach (var m in Materials)
            if (!scene.Materials.Any(x => string.Equals(x.Name, m.Name, StringComparison.OrdinalIgnoreCase)))
                scene.Materials.Add(new MaterialDef { Name = m.Name, Color = ColorRgb.Parse(m.Color), DevGrid = m.Grid, Opacity = m.Opacity, Emission = m.Emission });
    }

    // ------------------------------------------------------------------ conversion

    private static Vector3 W(double x, double y, double z) => new((float)(x / UnitsPerMeter), (float)(z / UnitsPerMeter), (float)(-y / UnitsPerMeter));
    private static Vector3 W(Vec3 v) => W(v.X, v.Y, v.Z);

    public static GroupNode ToGroup(Level level, GeneratorSettings s, Scene scene)
    {
        EnsureMaterials(scene);
        var root = new GroupNode { Name = $"Generated {s.PresetName} #{s.Seed}" };
        root.Properties["generator"] = "bwck";
        root.Properties["preset"] = s.PresetName;
        root.Properties["seed"] = s.Seed.ToString(CultureInfo.InvariantCulture);

        var owners = new Dictionary<string, GroupNode>();
        GroupNode GroupFor(string owner)
        {
            owner ??= "shell";
            if (owners.TryGetValue(owner, out var g)) return g;
            g = new GroupNode { Name = OwnerLabel(level, owner) };
            g.Properties["owner"] = owner;
            owners[owner] = g;
            return g;
        }

        // ---- brushes
        int shell = (int)Math.Round(s.WallThickness * UnitsPerMeter);
        var themeOf = ThemePicker(level, s);
        var usedThemes = new HashSet<string>();
        foreach (var b in Export.Brushes.Build(level, shell))
        {
            var theme = themeOf(b.Owner);
            if (theme != null) usedThemes.Add(theme);
            var node = BrushNodeFrom(b, level.Hazard, theme);
            if (node != null) GroupFor(b.Owner).AddChild(node);
        }
        EnsureThemeMaterials(scene, usedThemes);

        // ---- liquids (as the .map exporter does): hazard pools one step deep, water up to its surface
        int sc = level.CellSize;
        foreach (var pool in level.Hazard.Where(kv => level.Spans.ContainsKey(kv.Key)).GroupBy(kv => (level.Spans[kv.Key][0].Floor, kv.Value)))
            foreach (var (x0, y0, x1, y1) in Export.Brushes.GreedyRects(pool.Select(kv => kv.Key)))
            {
                var owner = level.OwnerAt(new Cell(x0, y0), pool.Key.Floor);
                if (pool.Key.Value == "spikes")
                {
                    var hurt = new EntityNode { Name = "Spikes", ClassName = "trigger_volume" };
                    hurt.Properties["event"] = "hurt"; hurt.Properties["damage"] = "1000";
                    AddVolume(hurt, x0 * sc, y0 * sc, pool.Key.Floor, x1 * sc, y1 * sc, pool.Key.Floor + 64, "trigger", BrushRole.Trigger);
                    GroupFor(owner).AddChild(hurt);
                    continue;
                }
                var liquid = Box(x0 * sc, y0 * sc, pool.Key.Floor, x1 * sc, y1 * sc, pool.Key.Floor + level.Config.StepHeight - 4, Mat("hazard_" + pool.Key.Value), BrushRole.Liquid);
                liquid.Name = char.ToUpperInvariant(pool.Key.Value[0]) + pool.Key.Value.Substring(1);
                liquid.Properties["liquid"] = pool.Key.Value;
                GroupFor(owner).AddChild(liquid);
            }
        var vols = new Dictionary<(int, int), List<Cell>>();
        foreach (var kv in level.Water)
        {
            if (!level.Spans.TryGetValue(kv.Key, out var sp) || sp.Count == 0) continue;
            int f = sp[0].Floor;
            if (level.FloorSlope.TryGetValue(kv.Key, out var fs)) f = Math.Min(Math.Min(fs.Item1, fs.Item2), Math.Min(fs.Item3, fs.Item4));
            var key = (f, Math.Min(kv.Value, sp[0].Ceil));
            if (!vols.TryGetValue(key, out var l)) vols[key] = l = new List<Cell>();
            l.Add(kv.Key);
        }
        foreach (var kv in vols.Where(k => k.Key.Item2 > k.Key.Item1))
            foreach (var (x0, y0, x1, y1) in Export.Brushes.GreedyRects(kv.Value))
            {
                var water = Box(x0 * sc, y0 * sc, kv.Key.Item1, x1 * sc, y1 * sc, kv.Key.Item2, Mat("water"), BrushRole.Liquid);
                water.Name = "Water"; water.Properties["liquid"] = "water";
                GroupFor(level.OwnerAt(new Cell(x0, y0), kv.Key.Item1)).AddChild(water);
            }

        // ---- entities
        foreach (var e in level.Entities)
        {
            var node = EntityFrom(e, s);
            if (node == null) continue;
            var cell = new Cell((int)Math.Floor(e.Pos.X / sc), (int)Math.Floor(e.Pos.Y / sc));
            GroupFor(level.OwnerAt(cell, e.Pos.Z + 1) ?? "gameplay").AddChild(node);
        }

        if (s.Lights)
            foreach (var (light, p) in Lights(level))
                GroupFor(level.OwnerAt(new Cell((int)Math.Floor(p.X / sc), (int)Math.Floor(p.Y / sc)), p.Z) ?? "gameplay").AddChild(light);

        // ---- plan notes
        if (s.PlanNotes) foreach (var n in PlanNotes(level, s)) GroupFor("plan").AddChild(n);

        // Rooms first (in id order), then corridors, then the rest.
        foreach (var g in owners.OrderBy(kv => SortKey(kv.Key)).Select(kv => kv.Value)) root.AddChild(g);
        return root;
    }

    private static (int, int, string) SortKey(string owner)
    {
        int Num(string o) => int.TryParse(o.Substring(o.IndexOf(':') + 1), out var n) ? n : 0;
        if (owner == "plan") return (0, 0, owner);
        if (owner.StartsWith("room:")) return (1, Num(owner), owner);
        if (owner.StartsWith("corridor:")) return (2, Num(owner), owner);
        return (3, 0, owner);
    }

    private static string OwnerLabel(Level level, string owner)
    {
        if (owner == "plan") return "Plan";
        if (owner == "shell") return "Shell";
        if (owner == "gameplay") return "Gameplay";
        var colon = owner.IndexOf(':');
        var kind = colon < 0 ? owner : owner.Substring(0, colon);
        var id = colon < 0 ? "" : owner.Substring(colon + 1);
        if (kind == "room" && int.TryParse(id, out var rid))
        {
            var room = level.Rooms.FirstOrDefault(r => r.Id == rid);
            if (room != null) return $"Room {rid} ({room.Kind})";
        }
        return $"{char.ToUpperInvariant(kind[0])}{kind.Substring(1)} {id}".Trim();
    }

    // ------------------------------------------------------------------ material themes

    /// <summary>Roles that follow a room's theme; everything else (doors, glass, hazards…) keeps its shared material.</summary>
    private static readonly string[] ThemedRoles = { "floor", "wall", "ceiling" };

    /// <summary>
    /// owner ("room:3", "corridor:2", "shell"…) → theme name, or null for no theme. Rooms pick from the list by
    /// seed and room id (stable when other settings change); connective spaces use the first theme.
    /// </summary>
    private static Func<string, string> ThemePicker(Level level, GeneratorSettings s)
    {
        var themes = (s.Themes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => new string(t.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray())).ToArray();
        if (themes.Length == 0) return _ => null;
        return owner =>
        {
            if (owner == null || !owner.StartsWith("room:") || !int.TryParse(owner.AsSpan(5), out var id)) return themes[0];
            var room = level.Rooms.FirstOrDefault(r => r.Id == id);
            if (room == null || room.Kind is "stairwell" or "ladder") return themes[0];
            uint h = unchecked((uint)(s.Seed * 73856093) ^ (uint)(id * 19349663));
            h = unchecked((h ^ (h >> 13)) * 1274126177u);
            return themes[(h ^ (h >> 16)) % (uint)themes.Length];
        };
    }

    private static string ThemedMat(string role, string theme) =>
        theme != null && ThemedRoles.Contains(role) ? $"gen_{theme}_{role}" : Mat(role);

    /// <summary>Material defs for the themed names, coloured like their base role so the editor view stays familiar.</summary>
    private static void EnsureThemeMaterials(Scene scene, IEnumerable<string> themes)
    {
        foreach (var theme in themes)
            foreach (var role in ThemedRoles)
            {
                var name = $"gen_{theme}_{role}";
                if (scene.Materials.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                var b = Materials.First(m => m.Role == role);
                scene.Materials.Add(new MaterialDef { Name = name, Color = ColorRgb.Parse(b.Color), DevGrid = b.Grid, Opacity = b.Opacity, Emission = b.Emission });
            }
    }

    /// <summary>One generator brush → a BWCK brush node whose origin is the bottom centre of its footprint.</summary>
    private static BrushNode BrushNodeFrom(GBrush b, Dictionary<Cell, string> hazard, string theme = null)
    {
        var pts = new List<(double X, double Y, double Z)>();
        if (b.Corner != null)
        {
            double size = b.X1 - b.X0;
            foreach (var (u, v) in Shape.CornerVertices(b.Corner.Value).Solid)
            {
                pts.Add((b.X0 + u * size, b.Y0 + v * size, b.Z0));
                pts.Add((b.X0 + u * size, b.Y0 + v * size, b.Z1));
            }
        }
        else
        {
            var xy = new[] { (b.X0, b.Y0), (b.X1, b.Y0), (b.X1, b.Y1), (b.X0, b.Y1) };
            var bottom = b.Slope is { } sl ? new[] { sl.Item1, sl.Item2, sl.Item3, sl.Item4 } : new[] { b.Z0, b.Z0, b.Z0, b.Z0 };
            var top = b.TopSlope is { } ts ? new[] { ts.Item1, ts.Item2, ts.Item3, ts.Item4 } : new[] { b.Z1, b.Z1, b.Z1, b.Z1 };
            for (int i = 0; i < 4; i++) { pts.Add((xy[i].Item1, xy[i].Item2, bottom[i])); pts.Add((xy[i].Item1, xy[i].Item2, top[i])); }
        }
        // Hazard floors (slime / lava / spikes) colour the top of the brush under them.
        string topRole = b.Top;
        if (b.Top == "floor" && hazard.TryGetValue(new Cell((int)Math.Floor((b.X0 + 1) / 32.0), (int)Math.Floor((b.Y0 + 1) / 32.0)), out var hz)) topRole = "hazard_" + hz;
        var node = Hull(pts, ThemedMat(b.Side, theme), ThemedMat(topRole, theme), ThemedMat(b.Bottom, theme), b.Corner != null);
        if (node == null) return null;
        node.Name = b.Corner != null ? "Corner" : b.TopSlope != null ? "Ramp" : b.Slope != null ? "Vault" : b.Top == "floor" ? "Floor" : b.Bottom == "ceiling" || b.Bottom == "sky" ? "Ceiling" : "Wall";
        if (b.Part != null) node.Properties["part"] = b.Part;
        return node;
    }

    private static BrushNode Hull(List<(double X, double Y, double Z)> mapPts, string side, string top, string bottom, bool allSides)
    {
        var world = mapPts.Select(p => W(p.X, p.Y, p.Z)).ToList();
        float minY = world.Min(p => p.Y);
        var origin = new Vector3((world.Min(p => p.X) + world.Max(p => p.X)) / 2, minY, (world.Min(p => p.Z) + world.Max(p => p.Z)) / 2);
        var local = world.Select(p => new Vector3d(p.X - origin.X, p.Y - origin.Y, p.Z - origin.Z)).ToList();
        Brush brush;
        try { brush = Csg.HullFromPoints(local, side); }
        catch { return null; }
        if (brush == null || !brush.IsValid) return null;
        foreach (var f in brush.Faces)
            f.Material = allSides ? side : f.Plane.Normal.Y > 0.5 ? top : f.Plane.Normal.Y < -0.5 ? bottom : side;
        return new BrushNode { Brush = brush, Position = origin };
    }

    private static BrushNode Box(double x0, double y0, double z0, double x1, double y1, double z1, string material, BrushRole role = BrushRole.Solid)
    {
        var pts = new List<(double, double, double)>();
        foreach (var x in new[] { x0, x1 }) foreach (var y in new[] { y0, y1 }) foreach (var z in new[] { z0, z1 }) pts.Add((x, y, z));
        var node = Hull(pts, material, material, material, true);
        node.Role = role;
        return node;
    }

    private static void AddVolume(EntityNode e, double x0, double y0, double z0, double x1, double y1, double z1, string role, BrushRole brushRole)
    {
        // Brush entities: the entity sits at the bottom centre, its brush is placed relative to it.
        var b = Box(x0, y0, z0, x1, y1, z1, Mat(role), brushRole);
        e.Position = b.Position;
        b.Position = Vector3.Zero;
        e.AddChild(b);
    }

    private static EntityNode EntityFrom(Entity e, GeneratorSettings s)
    {
        var props = e.Props.ToDictionary(kv => kv.Key, kv => Str(kv.Value));
        EntityNode Point(string cls, string name)
        {
            var n = new EntityNode { ClassName = cls, Name = name, Position = W(e.Pos) };
            if (e.Props.TryGetValue("angle", out var a) && a is IConvertible) n.Rotation = new Vector3(0, (float)(Convert.ToDouble(a, CultureInfo.InvariantCulture) - 90), 0);
            foreach (var kv in props.Where(kv => kv.Key != "angle")) n.Properties[kv.Key] = kv.Value;
            return n;
        }
        EntityNode Volume(string cls, string name, string role, BrushRole br)
        {
            var n = new EntityNode { ClassName = cls, Name = name };
            foreach (var kv in props) n.Properties[kv.Key] = kv.Value;
            var (lo, hi) = e.Bounds!.Value;
            AddVolume(n, lo.X, lo.Y, lo.Z, hi.X, hi.Y, hi.Z, role, br);
            return n;
        }

        switch (e.Kind)
        {
            case "light":
            case "torch":
                return null; // lights become LightNodes (see Lights)
            case "player_start": return Point("player_start", "Player start");
            case "spawn": return Point("spawn_point", "Spawn");
            case "door" when e.Bounds != null:
            {
                var key = props.TryGetValue("key", out var k) ? k : "";
                return Volume("func_door", key.Length > 0 ? $"Door ({key} key)" : "Door", key == "blue" ? "door_blue" : "door", BrushRole.Solid);
            }
            case "secret_door" when e.Bounds != null:
            {
                var d = Volume("func_door", "Secret door", "secret", BrushRole.Solid);
                d.Properties["secret"] = "1";
                return d;
            }
            case "lift" when e.Bounds != null: return Volume("func_platform", "Lift", "lift", BrushRole.Solid);
            case "ladder" when e.Bounds != null: return Volume("func_ladder", "Ladder", "ladder", BrushRole.Solid);
            case "exit" when e.Bounds != null:
            {
                var x = Volume("trigger_volume", "Exit", "trigger", BrushRole.Trigger);
                x.Properties["event"] = "exit";
                return x;
            }
            case "jumppad" when e.Bounds != null:
            {
                var j = Volume("trigger_volume", "Jump pad", "lift", BrushRole.Trigger);
                j.Properties["event"] = "jumppad";
                return j;
            }
            case "window":
                if (e.Bounds == null || !(e.Props.TryGetValue("glazed", out var g) && g is bool gb && gb)) return null;  // a slit is just a hole
                return Volume("func_wall", "Window", "glass", BrushRole.Solid);
            case "key": return Point("pickup", $"Key ({(props.TryGetValue("color", out var c) ? c : "?")})").With("item", "key");
            default:
                // Everything else (props, loot, creature spawns, traps, bulkheads, flags...) keeps its kind as the class,
                // with a trigger volume when it has a size: the game decides what it means.
                return e.Bounds != null ? Volume(e.Kind, Pretty(e.Kind), "trigger", BrushRole.Trigger) : Point(e.Kind, Pretty(e.Kind));
        }
    }

    private static EntityNode With(this EntityNode n, string key, string value) { n.Properties[key] = value; return n; }

    /// <summary>The generator's lights and torches as BWCK point lights (Quake "light" 300 ≈ a 9 m reach).</summary>
    public static IEnumerable<(LightNode Light, Vec3 Pos)> Lights(Level level)
    {
        foreach (var e in level.Entities.Where(e => e.Kind is "light" or "torch"))
        {
            double q = e.Props.TryGetValue("intensity", out var i) && i is IConvertible ? Convert.ToDouble(i, CultureInfo.InvariantCulture) : e.Kind == "torch" ? 170 : 300;
            yield return (new LightNode
            {
                Name = e.Kind == "torch" ? "Torch" : "Light",
                Position = W(e.Pos),
                Range = (float)Math.Clamp(q / UnitsPerMeter * 1.2, 3, 30),
                Intensity = e.Kind == "torch" ? 1.2f : 1.5f,
                Color = ColorRgb.Parse(e.Kind == "torch" ? "#ffb86b" : "#fff1d6"),
                CastShadows = false,
            }, e.Pos);
        }
    }

    private static IEnumerable<NoteNode> PlanNotes(Level level, GeneratorSettings s)
    {
        var graph = level.Graph;
        var start = level.Entities.FirstOrDefault(e => e.Kind is "player_start" or "spawn");
        var pos = start != null ? W(start.Pos) + new Vector3(0, 1.5f, 0) : Vector3.Zero;
        var lines = new List<string> { $"Generated level: preset {s.PresetName}, seed {s.Seed}, {level.Rooms.Count} rooms." };
        if (graph != null)
        {
            var path = graph.Nodes.Where(n => n.Main).OrderBy(n => n.Depth).Select(n => n.Kind + (n.Key != null ? $" ({n.Key} key)" : "")).ToList();
            if (path.Count > 0) lines.Add("Critical path: " + string.Join(" → ", path));
            var locked = graph.Edges.Where(e => e.Kind == "locked").Select(e => $"{e.Key ?? "?"} door").ToList();
            if (locked.Count > 0) lines.Add("Locked: " + string.Join(", ", locked));
            if (graph.Nodes.Any(n => n.Kind == "secret")) lines.Add("Has a secret room (see the Secret door).");
        }
        yield return new NoteNode { Name = "Level plan", Kind = NoteKind.Note, Author = "Generator", Text = string.Join("\n", lines), Position = pos };
        foreach (var room in level.Rooms.Where(r => r.Kind is "key" or "exit" or "secret" or "arena"))
        {
            var c = room.Center;
            yield return new NoteNode
            {
                Name = $"{room.Kind} room", Kind = NoteKind.Note, Author = "Generator",
                Text = room.Kind switch { "key" => "Key room", "exit" => "Exit", "secret" => "Secret room", _ => "Arena: the big fight" },
                Position = W(c.X * level.CellSize, c.Y * level.CellSize, room.Floor + 48),
            };
        }
    }

    private static string Pretty(string kind) => string.Join(" ", kind.Split('_').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w.Substring(1)));

    private static string Str(object v) => v switch
    {
        null => "",
        string str => str,
        bool b => b ? "1" : "0",
        Vec3 p => string.Join(" ", new[] { W(p).X, W(p).Y, W(p).Z }.Select(f => f.ToString("0.###", CultureInfo.InvariantCulture))),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        System.Collections.IEnumerable list => string.Join(" ", list.Cast<object>().Select(Str)),
        _ => v.ToString() ?? "",
    };
}
