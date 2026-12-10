using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Blueprints;

/// <summary>Problem in a blueprint file; the message says which item.</summary>
public sealed class BlueprintException : Exception
{
    public BlueprintException(string message) : base(message) { }
}

/// <summary>
/// Turns a blueprint (high-level JSON level description: rooms, corridors, stairs, entities, notes...) into
/// scene nodes. Blueprints are meant to be written by hand or by an AI collaborator; the format is documented in
/// docs/BLUEPRINT.md. Everything a blueprint builds goes into one group tagged with the blueprint id, so
/// rebuilding replaces only that group and keeps every hand-made edit elsewhere in the map.
/// </summary>
public sealed class BlueprintBuilder
{
    /// <summary>Node property that marks the root group of a built blueprint.</summary>
    public const string IdProperty = "bwck.blueprint";

    private static readonly JsonDocumentOptions ParseOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly Scene _scene;
    private readonly List<string> _warnings = new();
    private string _defaultMaterial = "concrete";
    private string? _floorMaterial, _ceilingMaterial;
    private float _wall = 0.25f;
    private float _height = 3f;
    private float _stepHeight = 0.25f;
    private GroupNode _root = null!;
    private readonly Stack<string> _path = new();

    public IReadOnlyList<string> Warnings => _warnings;

    private BlueprintBuilder(Scene scene) { _scene = scene; }

    // ===================================================================================== entry points

    public static JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: ParseOptions) as JsonObject
                   ?? throw new BlueprintException("A blueprint must be a JSON object");
        }
        catch (JsonException ex) { throw new BlueprintException($"Invalid JSON: {ex.Message}"); }
    }

    /// <summary>Result of <see cref="Build"/>: a detached group plus the blueprint id and warnings.</summary>
    public sealed record Result(GroupNode Group, string Id, IReadOnlyList<string> Warnings);

    /// <summary>
    /// Builds the blueprint's nodes into a new, detached group and applies its materials/environment to
    /// <paramref name="scene"/>. The caller inserts the group (the editor does it inside an undo transaction).
    /// </summary>
    public static Result Build(Scene scene, string json)
    {
        var b = new BlueprintBuilder(scene);
        var (group, id) = b.BuildDetached(Parse(json));
        return new Result(group, id, b._warnings);
    }

    /// <summary>
    /// Builds the blueprint into <paramref name="scene"/>, replacing the group of a previous build of the same
    /// blueprint in place (same parent, index and id). Used by the command line.
    /// </summary>
    public static (GroupNode Group, IReadOnlyList<string> Warnings) Apply(Scene scene, string json)
    {
        var r = Build(scene, json);
        var old = FindBuilt(scene, r.Id);
        if (old?.Parent is { } parent)
        {
            int index = parent.Children.IndexOf(old);
            r.Group.Id = old.Id; // stable id across rebuilds
            old.RemoveFromParent();
            parent.AddChild(r.Group, index);
        }
        else scene.Root.AddChild(r.Group);
        return (r.Group, r.Warnings);
    }

    /// <summary>The group a previous build of blueprint <paramref name="id"/> created, if any.</summary>
    public static GroupNode? FindBuilt(Scene scene, string id) =>
        scene.AllNodes().OfType<GroupNode>().FirstOrDefault(g => g.Properties.TryGetValue(IdProperty, out var v) && v == id);

    private (GroupNode, string) BuildDetached(JsonObject bp)
    {
        var name = Str(bp, "name", "Blueprint");
        var id = Str(bp, "id", name);
        if (bp["defaults"] is JsonObject d)
        {
            _defaultMaterial = Str(d, "material", _defaultMaterial);
            _floorMaterial = d["floorMaterial"] != null ? Str(d, "floorMaterial", "") : null;
            _ceilingMaterial = d["ceilingMaterial"] != null ? Str(d, "ceilingMaterial", "") : null;
            _wall = Num(d, "wall", _wall);
            _height = Num(d, "height", _height);
            _stepHeight = Num(d, "step", _stepHeight);
        }
        if (bp["materials"] is JsonArray mats) ApplyMaterials(mats);
        if (bp["environment"] is JsonObject env) ApplyObject(_scene.Environment, env, "environment");
        if (bp["mapName"] is JsonNode mn) _scene.Name = mn.ToString();
        if (bp["description"] is JsonNode desc && string.IsNullOrWhiteSpace(_scene.Description)) _scene.Description = desc.ToString();

        _root = new GroupNode { Name = name };
        _root.Properties[IdProperty] = id;
        if (bp["items"] is JsonArray items) BuildItems(items, _root);

        foreach (var m in UsedMaterials(_root).Where(m => _scene.FindMaterial(m) == null).Distinct())
            _warnings.Add($"Material '{m}' is not defined (renders as dev_grid). Add it under \"materials\".");
        return (_root, id);
    }

    private static IEnumerable<string> UsedMaterials(SceneNode n) =>
        n.SelfAndDescendants().SelectMany(x => x switch
        {
            BrushNode b => b.Brush.Faces.Select(f => f.Material),
            TerrainNode t => new[] { t.Material },
            PathNode p when p.RoadWidth > 0 => new[] { p.RoadMaterial },
            _ => Array.Empty<string>(),
        });

    // ===================================================================================== items

    private void BuildItems(JsonArray items, SceneNode parent)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not JsonObject o) { Fail($"items[{i}] must be an object"); continue; }
            var type = Str(o, "type", "").ToLowerInvariant();
            _path.Push($"items[{i}] ({type}{(o["name"] != null ? $" '{o["name"]}'" : "")})");
            try { BuildItem(type, o, parent); }
            finally { _path.Pop(); }
        }
    }

    private void BuildItem(string type, JsonObject o, SceneNode parent)
    {
        switch (type)
        {
            case "box": case "block": case "platform": BuildBox(o, parent); break;
            case "wedge": case "ramp": BuildRamp(o, parent); break;
            case "stairs": BuildStairs(o, parent); break;
            case "cylinder": case "pillar": BuildCylinder(o, parent); break;
            case "room": BuildRoom(o, parent); break;
            case "corridor": BuildCorridor(o, parent); break;
            case "carve": BuildCarve(o, parent); break;
            case "entity": BuildEntity(o, parent); break;
            case "light": BuildLight(o, parent); break;
            case "model": case "prop": BuildModel(o, parent); break;
            case "note": case "placeholder": BuildNote(o, parent, type == "placeholder"); break;
            case "path": case "road": BuildPath(o, parent, type == "road"); break;
            case "terrain": BuildTerrain(o, parent); break;
            case "group": BuildGroup(o, parent); break;
            case "repeat": BuildRepeat(o, parent); break;
            case "generated": BuildGenerated(o, parent); break;
            case "": Fail("missing \"type\""); break;
            default: Fail($"unknown type '{type}'"); break;
        }
    }

    // ---- solids

    private void BuildBox(JsonObject o, SceneNode parent)
    {
        var (min, max) = BoxSpec(o, defaultHeight: 1f);
        var yaw = Num(o, "yaw", 0);
        var mat = Str(o, "material", _defaultMaterial);
        if (yaw != 0)
        {
            // Rotated box: node at the bottom center, rotated.
            var size = max - min;
            var b = BrushPrimitives.Box(new Vector3d(-size.X / 2, 0, -size.Z / 2), new Vector3d(size.X / 2, size.Y, size.Z / 2), mat);
            var node = Common(new BrushNode { Name = Str(o, "name", "Box"), Brush = b, Role = Role(o) }, o);
            node.Position = new Vector3((min.X + max.X) / 2, min.Y, (min.Z + max.Z) / 2);
            node.Rotation = new Vector3(0, yaw, 0);
            parent.AddChild(node);
            return;
        }
        parent.AddChild(Common(BrushNodeFrom(BrushPrimitives.Box(V(min), V(max), mat), Str(o, "name", "Box"), Role(o)), o));
    }

    private void BuildCylinder(JsonObject o, SceneNode parent)
    {
        var pos = Vec3(o, "pos", Vector3.Zero);
        float r = Num(o, "radius", 0.5f), h = Num(o, "height", _height);
        int sides = (int)Num(o, "sides", 12);
        var b = BrushPrimitives.Cylinder(new Vector3d(-r, 0, -r), new Vector3d(r, h, r), Math.Clamp(sides, 3, 64), Str(o, "material", _defaultMaterial));
        var node = Common(new BrushNode { Name = Str(o, "name", "Pillar"), Brush = b, Role = Role(o), Position = pos }, o);
        parent.AddChild(node);
    }

    /// <summary>Ramp/stairs share the from→to convention: from = bottom start (center), to = top end (center).</summary>
    private (Vector3 From, float Yaw, float Length, float Rise) Slope(JsonObject o)
    {
        var from = Vec3(o, "from", Vector3.Zero);
        var to = Vec3(o, "to", from + new Vector3(0, 1, 2));
        var d = to - from;
        float len = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
        if (len < 0.01f) throw Error("\"from\" and \"to\" must be apart horizontally");
        if (d.Y <= 0.001f) throw Error("\"to\" must be higher than \"from\"");
        float yaw = MathF.Atan2(d.X, d.Z) * MathUtil.Rad2Deg;
        return (from, yaw, len, d.Y);
    }

    private void BuildRamp(JsonObject o, SceneNode parent)
    {
        var (from, yaw, len, rise) = Slope(o);
        float w = Num(o, "width", 2f);
        var b = BrushPrimitives.Wedge(new Vector3d(-w / 2, 0, 0), new Vector3d(w / 2, rise, len), Str(o, "material", _defaultMaterial));
        parent.AddChild(Common(new BrushNode { Name = Str(o, "name", "Ramp"), Brush = b, Role = Role(o), Position = from, Rotation = new Vector3(0, yaw, 0) }, o));
    }

    private void BuildStairs(JsonObject o, SceneNode parent)
    {
        var (from, yaw, len, rise) = Slope(o);
        float w = Num(o, "width", 2f);
        var mat = Str(o, "material", _defaultMaterial);
        var group = Common(new GroupNode { Name = Str(o, "name", "Stairs"), Position = from, Rotation = new Vector3(0, yaw, 0) }, o);
        int i = 1;
        foreach (var step in BrushPrimitives.Stairs(new Vector3d(-w / 2, 0, 0), new Vector3d(w / 2, rise, len), Num(o, "step", _stepHeight), mat))
            group.AddChild(BrushNodeFrom(step, $"Step {i++}", Role(o)));
        parent.AddChild(group);
    }

    // ---- rooms & corridors

    private sealed record Opening(string Side, float Offset, float Width, float Height, float Sill);

    private void BuildRoom(JsonObject o, SceneNode parent)
    {
        var (min, max) = BoxSpec(o, defaultHeight: _height);
        float w = Num(o, "wall", _wall);
        var mat = Str(o, "material", _defaultMaterial);
        var floorMat = Str(o, "floorMaterial", _floorMaterial ?? mat);
        var ceilMat = Str(o, "ceilingMaterial", _ceilingMaterial ?? mat);
        bool floor = Bool(o, "floor", true), ceiling = Bool(o, "ceiling", true);

        var openings = new List<Opening>();
        foreach (var key in new[] { "doors", "windows" })
        {
            if (o[key] is not JsonArray arr) continue;
            bool window = key == "windows";
            foreach (var n in arr.OfType<JsonObject>())
                openings.Add(new Opening(Str(n, "side", "south").ToLowerInvariant(), Num(n, "offset", 0),
                    Num(n, "width", window ? 1.5f : 1.2f), Num(n, "height", window ? 1.2f : 2.2f), Num(n, "sill", window ? 1f : 0f)));
        }

        var group = Common(new GroupNode { Name = Str(o, "name", "Room") }, o);
        var pieces = RoomShell(min, max, w, mat, floorMat, ceilMat, floor, ceiling);
        var cutters = new List<(string Side, Brush Cutter)>();
        var c = (min + max) * 0.5f;
        foreach (var op in openings)
        {
            float y0 = min.Y + op.Sill, y1 = MathF.Min(max.Y, y0 + op.Height);
            Brush cutter = op.Side switch
            {
                "north" => BrushPrimitives.Box(new(c.X + op.Offset - op.Width / 2, y0, min.Z - w - 0.1), new(c.X + op.Offset + op.Width / 2, y1, min.Z + 0.1), mat),
                "south" => BrushPrimitives.Box(new(c.X + op.Offset - op.Width / 2, y0, max.Z - 0.1), new(c.X + op.Offset + op.Width / 2, y1, max.Z + w + 0.1), mat),
                "west" => BrushPrimitives.Box(new(min.X - w - 0.1, y0, c.Z + op.Offset - op.Width / 2), new(min.X + 0.1, y1, c.Z + op.Offset + op.Width / 2), mat),
                "east" => BrushPrimitives.Box(new(max.X - 0.1, y0, c.Z + op.Offset - op.Width / 2), new(max.X + w + 0.1, y1, c.Z + op.Offset + op.Width / 2), mat),
                _ => throw Error($"door/window side must be north (-Z), south (+Z), west (-X) or east (+X), not '{op.Side}'"),
            };
            cutters.Add((op.Side, cutter));
        }
        foreach (var (side, cutter) in cutters)
            pieces = pieces.SelectMany(p => p.Name == side ? Csg.Subtract(p.Brush, cutter).Select(b => (p.Name, b)) : new[] { p }).ToList();

        foreach (var (pname, brush) in pieces)
            if (brush.IsValid) group.AddChild(BrushNodeFrom(brush, Pretty(pname), BrushRole.Solid));
        parent.AddChild(group);
    }

    /// <summary>Floor, ceiling and four walls around an interior box. Walls are named by side for openings.</summary>
    private static List<(string Name, Brush Brush)> RoomShell(Vector3 min, Vector3 max, float w, string mat, string floorMat, string ceilMat, bool floor, bool ceiling)
    {
        var list = new List<(string, Brush)>();
        if (floor) list.Add(("floor", BrushPrimitives.Box(new(min.X - w, min.Y - w, min.Z - w), new(max.X + w, min.Y, max.Z + w), floorMat)));
        if (ceiling) list.Add(("ceiling", BrushPrimitives.Box(new(min.X - w, max.Y, min.Z - w), new(max.X + w, max.Y + w, max.Z + w), ceilMat)));
        list.Add(("north", BrushPrimitives.Box(new(min.X - w, min.Y, min.Z - w), new(max.X + w, max.Y, min.Z), mat)));
        list.Add(("south", BrushPrimitives.Box(new(min.X - w, min.Y, max.Z), new(max.X + w, max.Y, max.Z + w), mat)));
        list.Add(("west", BrushPrimitives.Box(new(min.X - w, min.Y, min.Z), new(min.X, max.Y, max.Z), mat)));
        list.Add(("east", BrushPrimitives.Box(new(max.X, min.Y, min.Z), new(max.X + w, max.Y, max.Z), mat)));
        return list;
    }

    private void BuildCorridor(JsonObject o, SceneNode parent)
    {
        if (o["points"] is not JsonArray ptsArr || ptsArr.Count < 2) throw Error("a corridor needs \"points\": at least two [x, z] or [x, y, z] points");
        float y = Num(o, "y", 0);
        var pts = ptsArr.Select(p => p is JsonArray a && a.Count == 2 ? new Vector3(F(a[0]), y, F(a[1])) : Vec3Node(p)).ToList();
        float width = Num(o, "width", 3f), height = Num(o, "height", _height), w = Num(o, "wall", _wall);
        var mat = Str(o, "material", _defaultMaterial);
        var floorMat = Str(o, "floorMaterial", _floorMaterial ?? mat);
        var ceilMat = Str(o, "ceilingMaterial", _ceilingMaterial ?? mat);
        bool ceiling = Bool(o, "ceiling", true), openStart = Bool(o, "openStart", true), openEnd = Bool(o, "openEnd", true);

        var interiors = new List<Brush>();
        var shells = new List<(string, Brush)>();
        float hw = width / 2;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var a = pts[i]; var b = pts[i + 1];
            if (MathF.Abs(a.Y - b.Y) > 0.01f) throw Error("corridor segments must be level (use stairs/ramps between levels)");
            bool alongX = MathF.Abs(a.Z - b.Z) < 0.01f, alongZ = MathF.Abs(a.X - b.X) < 0.01f;
            if (!alongX && !alongZ) throw Error($"corridor segment {i} is diagonal; segments must run along X or Z");
            // Across the segment: half the width each side. Along it: extend by half the width only at inner
            // joints (so corners close); the corridor's own ends stop exactly at the given points.
            float extA = i > 0 ? hw : 0, extB = i + 2 < pts.Count ? hw : 0;
            Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
            bool aIsLow = alongX ? a.X <= b.X : a.Z <= b.Z;
            float extLo = aIsLow ? extA : extB, extHi = aIsLow ? extB : extA;
            var min = alongX ? new Vector3(lo.X - extLo, a.Y, lo.Z - hw) : new Vector3(lo.X - hw, a.Y, lo.Z - extLo);
            var max = alongX ? new Vector3(hi.X + extHi, a.Y + height, hi.Z + hw) : new Vector3(hi.X + hw, a.Y + height, hi.Z + extHi);
            shells.AddRange(RoomShell(min, max, w, mat, floorMat, ceilMat, true, ceiling));
            // Interior to carve out of every shell piece (joins segments). Open ends punch through the end walls.
            var imin = min; var imax = max;
            var dir = Vector3.Normalize(b - a);
            if (i == 0 && openStart) { if (alongX) { if (dir.X > 0) imin.X -= w + 0.1f; else imax.X += w + 0.1f; } else { if (dir.Z > 0) imin.Z -= w + 0.1f; else imax.Z += w + 0.1f; } }
            if (i == pts.Count - 2 && openEnd) { if (alongX) { if (dir.X > 0) imax.X += w + 0.1f; else imin.X -= w + 0.1f; } else { if (dir.Z > 0) imax.Z += w + 0.1f; else imin.Z -= w + 0.1f; } }
            interiors.Add(BrushPrimitives.Box(V(imin), V(imax), mat));
        }
        var pieces = shells.Select(s => s.Item2).ToList();
        foreach (var cut in interiors)
            pieces = pieces.SelectMany(p => Csg.Subtract(p, cut)).ToList();

        var group = Common(new GroupNode { Name = Str(o, "name", "Corridor") }, o);
        int n = 1;
        foreach (var p in pieces.Where(p => p.IsValid)) group.AddChild(BrushNodeFrom(p, $"Corridor piece {n++}", BrushRole.Solid));
        parent.AddChild(group);
    }

    /// <summary>Subtracts a box from every brush built so far in this blueprint (doorways between rooms, windows...).</summary>
    private void BuildCarve(JsonObject o, SceneNode parent)
    {
        var (min, max) = BoxSpec(o, defaultHeight: 2.2f);
        var cutterWorld = BrushPrimitives.Box(V(min), V(max), Str(o, "material", _defaultMaterial));
        cutterWorld.Transform(parent.WorldMatrix);
        int touched = 0;
        foreach (var bn in _root.SelfAndDescendants().OfType<BrushNode>().ToList())
        {
            var world = bn.WorldMatrix;
            var wb = bn.Brush.Clone();
            wb.Transform(world);
            if (Csg.Intersect(wb, cutterWorld) == null) continue;
            touched++;
            Matrix4x4.Invert(world, out var inv);
            var pieces = Csg.Subtract(wb, cutterWorld).Where(p => p.IsValid).ToList();
            var owner = bn.Parent!;
            int index = owner.Children.IndexOf(bn);
            bn.RemoveFromParent();
            int k = 0;
            foreach (var p in pieces)
            {
                p.Transform(inv);
                var copy = new BrushNode { Name = k == 0 ? bn.Name : $"{bn.Name} {k + 1}", Role = bn.Role, Brush = p, Position = bn.Position, Rotation = bn.Rotation, Scale = bn.Scale, Tags = bn.Tags };
                foreach (var kv in bn.Properties) copy.Properties[kv.Key] = kv.Value;
                owner.AddChild(copy, index + k);
                k++;
            }
        }
        if (touched == 0) _warnings.Add($"{Where()}: carve didn't touch any brush");
    }

    // ---- things

    private void BuildEntity(JsonObject o, SceneNode parent)
    {
        var cls = Str(o, "class", "");
        if (cls == "") throw Error("an entity needs \"class\" (e.g. player_start)");
        var e = Common(new EntityNode { ClassName = cls, Name = Str(o, "name", Pretty(cls)) }, o);
        e.Position = Vec3(o, "pos", Vector3.Zero);
        e.Rotation = new Vector3(0, Num(o, "yaw", 0), 0);
        parent.AddChild(e);
        if (o["brushes"] is not JsonArray brushes) return;
        BuildItems(brushes, e); // brush entities (doors, triggers...)
        if (o["pos"] == null && e.Children.Count > 0)
        {
            // No "pos": the brushes were written in the parent's coordinates. Put the entity at the bottom center
            // of its brushes and move them into its local space, so the origin is somewhere sensible.
            var b = Bounds.Empty;
            foreach (var c in e.Children) b.Encapsulate(c.HierarchyBounds());
            var origin = new Vector3(b.Center.X, b.Min.Y, b.Center.Z);
            if (e.Rotation != Vector3.Zero) throw Error("a brush entity without \"pos\" can't have a \"yaw\"; give \"pos\" and local brushes instead");
            e.Position = origin;
            foreach (var c in e.Children) c.Position -= origin;
        }
    }

    private void BuildLight(JsonObject o, SceneNode parent)
    {
        var kind = Str(o, "kind", "point").ToLowerInvariant();
        var l = Common(new LightNode
        {
            Name = Str(o, "name", "Light"),
            Type = kind switch { "spot" => LightType.Spot, "directional" or "sun" => LightType.Directional, _ => LightType.Point },
            Color = ColorRgb.Parse(Str(o, "color", "#fff1d6")),
            Intensity = Num(o, "intensity", 1.5f),
            Range = Num(o, "range", 10f),
            SpotAngle = Num(o, "angle", 45f),
            CastShadows = Bool(o, "shadows", true),
        }, o);
        l.Position = Vec3(o, "pos", Vector3.Zero);
        l.Rotation = new Vector3(Num(o, "pitch", kind == "point" ? 0 : -45), Num(o, "yaw", 0), 0);
        parent.AddChild(l);
    }

    private void BuildModel(JsonObject o, SceneNode parent)
    {
        var asset = Str(o, "asset", "");
        if (asset == "") throw Error("a model needs \"asset\" (path relative to the project root)");
        var m = Common(new ModelNode { AssetPath = asset.Replace('\\', '/'), Name = Str(o, "name", Path.GetFileNameWithoutExtension(asset)) }, o);
        m.Position = Vec3(o, "pos", Vector3.Zero);
        m.Rotation = new Vector3(0, Num(o, "yaw", 0), 0);
        m.Scale = o["scale"] is JsonArray ? Vec3(o, "scale", Vector3.One) : new Vector3(Num(o, "scale", 1f));
        if (o["collision"] != null && Enum.TryParse<ModelCollision>(Str(o, "collision", ""), true, out var col)) m.Collision = col;
        if (o["tint"] != null) m.Tint = ColorRgb.Parse(Str(o, "tint", "#ffffff"));
        parent.AddChild(m);
    }

    private void BuildNote(JsonObject o, SceneNode parent, bool placeholder)
    {
        var kind = placeholder ? NoteKind.Placeholder
            : Enum.TryParse<NoteKind>(Str(o, "kind", "note"), true, out var k) ? k : NoteKind.Note;
        var n = Common(new NoteNode
        {
            Name = Str(o, "name", placeholder ? Str(o, "wants", "Placeholder") : "Note"),
            Text = Str(o, "text", ""),
            Kind = kind,
            Wants = Str(o, "wants", ""),
            Author = Str(o, "author", "Sage"),
            Done = Bool(o, "done", false),
            Size = Vec3(o, "size", Vector3.Zero),
        }, o);
        n.Position = Vec3(o, "pos", Vector3.Zero);
        n.Rotation = new Vector3(0, Num(o, "yaw", 0), 0);
        parent.AddChild(n);
    }

    private void BuildPath(JsonObject o, SceneNode parent, bool road)
    {
        if (o["points"] is not JsonArray arr || arr.Count < 2) throw Error("a path needs at least two \"points\"");
        var p = Common(new PathNode
        {
            Name = Str(o, "name", road ? "Road" : "Path"),
            Points = arr.Select(Vec3Node).ToList(),
            Closed = Bool(o, "closed", false),
            Purpose = Str(o, "purpose", road ? "road" : "waypoints"),
            RoadWidth = Num(o, "width", road ? 7f : 0f),
            RoadMaterial = Str(o, "material", "asphalt"),
        }, o);
        parent.AddChild(p);
    }

    private void BuildTerrain(JsonObject o, SceneNode parent)
    {
        var t = Common(new TerrainNode { Name = Str(o, "name", "Terrain") }, o);
        t.Size = Num(o, "size", 256f);
        t.Resolution = Math.Clamp((int)Num(o, "resolution", 129), 9, 1025);
        t.Material = Str(o, "material", "grass");
        t.UvTiling = Num(o, "uvTiling", t.UvTiling);
        t.HasCollision = Bool(o, "collision", true);
        t.Position = Vec3(o, "pos", Vector3.Zero);
        int res = t.Resolution;
        var h = new float[res * res];
        float baseHeight = Num(o, "height", 0);
        var hills = (o["hills"] as JsonArray)?.OfType<JsonObject>().Select(hj => (At: Vec2(hj, "at"), R: Num(hj, "radius", 20), H: Num(hj, "height", 5))).ToList() ?? new();
        var noise = o["noise"] as JsonObject;
        float amp = noise != null ? Num(noise, "amplitude", 1) : 0, scale = noise != null ? Num(noise, "scale", 20) : 1;
        int seed = noise != null ? (int)Num(noise, "seed", 1) : 1;
        // Flat pads (e.g. under buildings): heights blend to the pad height.
        var pads = (o["flatten"] as JsonArray)?.OfType<JsonObject>().Select(pj => (Min: Vec2(pj, "min"), Max: Vec2(pj, "max"), H: Num(pj, "height", 0))).ToList() ?? new();
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                var lp = t.VertexPosition(x, z); // local, before heights
                float v = baseHeight;
                foreach (var hill in hills)
                {
                    float d = Vector2.Distance(new Vector2(lp.X + t.Position.X, lp.Z + t.Position.Z), hill.At);
                    if (d < hill.R) { float f = 1 - d / hill.R; v += hill.H * f * f * (3 - 2 * f); }
                }
                if (amp != 0) v += amp * ValueNoise((lp.X + t.Position.X) / scale, (lp.Z + t.Position.Z) / scale, seed);
                foreach (var pad in pads)
                {
                    float wx = lp.X + t.Position.X, wz = lp.Z + t.Position.Z;
                    if (wx >= pad.Min.X && wx <= pad.Max.X && wz >= pad.Min.Y && wz <= pad.Max.Y) v = pad.H - t.Position.Y;
                }
                h[z * res + x] = v;
            }
        t.Heights = h;
        parent.AddChild(t);
    }

    private static float ValueNoise(float x, float z, int seed)
    {
        static float Hash(int x, int z, int s) { unchecked { int n = x * 374761393 + z * 668265263 + s * 1442695040; n = (n ^ (n >> 13)) * 1274126177; return ((n ^ (n >> 16)) & 0xffff) / 32767.5f - 1f; } }
        static float Smooth(float t) => t * t * (3 - 2 * t);
        float total = 0, amp = 1, norm = 0;
        for (int o = 0; o < 4; o++)
        {
            int xi = (int)MathF.Floor(x), zi = (int)MathF.Floor(z);
            float fx = Smooth(x - xi), fz = Smooth(z - zi);
            float a = Hash(xi, zi, seed + o), b = Hash(xi + 1, zi, seed + o), c = Hash(xi, zi + 1, seed + o), d = Hash(xi + 1, zi + 1, seed + o);
            total += amp * (a + (b - a) * fx + (c - a) * fz + (a - b - c + d) * fx * fz);
            norm += amp; amp *= 0.5f; x *= 2; z *= 2;
        }
        return total / norm;
    }

    // ---- structure

    private void BuildGroup(JsonObject o, SceneNode parent)
    {
        var g = Common(new GroupNode { Name = Str(o, "name", "Group") }, o);
        g.Position = Vec3(o, "pos", Vector3.Zero);
        g.Rotation = new Vector3(0, Num(o, "yaw", 0), 0);
        parent.AddChild(g);
        if (o["items"] is JsonArray items) BuildItems(items, g);
    }

    /// <summary>
    /// Builds a <c>"generated"</c> item: a whole level from the built-in generator (BWCK.Generator). Core can't
    /// reference the generator (it references Core), so the app sets this hook at startup:
    /// <c>BlueprintBuilder.Generator = BlueprintGenerator.Build</c>. Gets the item's JSON and the scene (for
    /// materials) and returns the level's group.
    /// </summary>
    public static Func<JsonObject, Scene, GroupNode>? Generator { get; set; }

    private void BuildGenerated(JsonObject o, SceneNode parent)
    {
        if (Generator == null) throw Error("\"generated\" items need the level generator (bwck-cli or the editor)");
        GroupNode g;
        try { g = Generator(o, _scene); }
        catch (BlueprintException) { throw; }
        catch (Exception ex) { throw Error($"generator: {ex.Message}"); }
        Common(g, o);
        if (o["name"] != null) g.Name = Str(o, "name", g.Name);
        g.Position = Vec3(o, "pos", Vector3.Zero);
        g.Rotation = new Vector3(0, Num(o, "yaw", 0), 0);
        parent.AddChild(g);
    }

    private void BuildRepeat(JsonObject o, SceneNode parent)
    {
        int count = (int)Num(o, "count", 2);
        if (count < 1 || count > 1000) throw Error("repeat \"count\" must be 1..1000");
        var step = Vec3(o, "step", new Vector3(2, 0, 0));
        float yawStep = Num(o, "yawStep", 0);
        var items = o["items"] as JsonArray ?? (o["item"] is JsonObject single ? new JsonArray(single.DeepClone()) : null);
        if (items == null) throw Error("repeat needs \"item\" or \"items\"");
        for (int i = 0; i < count; i++)
        {
            var temp = new GroupNode();
            BuildItems(items, temp);
            foreach (var child in temp.Children.ToList())
            {
                child.Position += step * i;
                if (yawStep != 0) child.Rotation += new Vector3(0, yawStep * i, 0);
                if (count > 1) child.Name = $"{child.Name} {i + 1}";
                child.RemoveFromParent();
                parent.AddChild(child);
            }
        }
    }

    // ===================================================================================== materials / environment

    private void ApplyMaterials(JsonArray mats)
    {
        foreach (var mj in mats.OfType<JsonObject>())
        {
            var name = Str(mj, "name", "");
            if (name == "") { Fail("materials: every material needs a \"name\""); continue; }
            var m = _scene.FindMaterial(name);
            if (m == null) { m = new MaterialDef { Name = name, DevGrid = false }; _scene.Materials.Add(m); }
            if (mj["texture"] != null) m.TexturePath = Str(mj, "texture", "");
            var copy = new JsonObject();
            foreach (var kv in mj) if (kv.Key is not ("name" or "texture")) copy[kv.Key] = kv.Value?.DeepClone();
            ApplyObject(m, copy, $"material '{name}'");
        }
    }

    /// <summary>Sets public properties by (case-insensitive) name: numbers, bools, strings, enums, hex colors, [x,y,z].</summary>
    private void ApplyObject(object target, JsonObject values, string what)
    {
        var props = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, val) in values)
        {
            if (val == null) continue;
            if (!props.TryGetValue(key, out var p)) { _warnings.Add($"{what}: unknown setting '{key}'"); continue; }
            try
            {
                var t = p.PropertyType;
                object? v = t == typeof(float) ? F(val) : t == typeof(double) ? (double)F(val) : t == typeof(int) ? (int)F(val)
                    : t == typeof(bool) ? val.GetValue<bool>() : t == typeof(string) ? val.ToString()
                    : t == typeof(ColorRgb) ? ColorRgb.Parse(val.ToString())
                    : t.IsEnum ? Enum.Parse(t, val.ToString(), true)
                    : t == typeof(Vector3) ? Vec3Node(val) : null;
                if (v == null) { _warnings.Add($"{what}: can't set '{key}'"); continue; }
                p.SetValue(target, v);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                _warnings.Add($"{what}: bad value for '{key}': {val}");
            }
        }
    }

    // ===================================================================================== helpers

    private T Common<T>(T node, JsonObject o) where T : SceneNode
    {
        if (o["tags"] is JsonNode tags) node.Tags = tags is JsonArray ta ? string.Join(", ", ta.Select(x => x?.ToString())) : tags.ToString();
        if (o["props"] is JsonObject props)
            foreach (var (k, v) in props) node.Properties[k] = v switch { null => "", JsonValue jv when jv.TryGetValue<bool>(out var b) => b ? "true" : "false", JsonArray a => string.Join(" ", a.Select(x => x?.ToString())), _ => v.ToString() };
        if (o["note"] is JsonNode note) node.Properties["note"] = note.ToString();
        return node;
    }

    private static BrushNode BrushNodeFrom(Brush worldBrush, string name, BrushRole role)
    {
        var c = Vector3d.From(worldBrush.LocalBounds().Center);
        var b = worldBrush.Clone();
        b.Translate(-c);
        return new BrushNode { Name = name, Brush = b, Role = role, Position = c.ToVector3() };
    }

    private BrushRole Role(JsonObject o)
    {
        var r = Str(o, "role", "solid");
        if (Enum.TryParse<BrushRole>(r.Replace("-", "").Replace("_", ""), true, out var role)) return role;
        Fail($"unknown role '{r}' (solid, visualOnly, collisionOnly, trigger, liquid)");
        return BrushRole.Solid;
    }

    /// <summary>A box given as min/max, or pos (bottom center) + size.</summary>
    private (Vector3 Min, Vector3 Max) BoxSpec(JsonObject o, float defaultHeight)
    {
        if (o["min"] != null && o["max"] != null)
        {
            var a = Vec3(o, "min", Vector3.Zero); var b = Vec3(o, "max", Vector3.One);
            return (Vector3.Min(a, b), Vector3.Max(a, b));
        }
        if (o["size"] != null)
        {
            var pos = Vec3(o, "pos", Vector3.Zero);
            var s = Vec3(o, "size", Vector3.One);
            if (s.Y <= 0) s.Y = defaultHeight;
            return (new Vector3(pos.X - s.X / 2, pos.Y, pos.Z - s.Z / 2), new Vector3(pos.X + s.X / 2, pos.Y + s.Y, pos.Z + s.Z / 2));
        }
        throw Error("needs either \"min\" + \"max\" or \"pos\" (bottom center) + \"size\"");
    }

    private static Vector3d V(Vector3 v) => Vector3d.From(v);

    private static float F(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return (float)d;
            if (v.TryGetValue<string>(out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) return f;
        }
        throw new BlueprintException($"expected a number, got {n?.ToJsonString() ?? "null"}");
    }

    private float Num(JsonObject o, string key, float def)
    {
        if (o[key] is not JsonNode n) return def;
        try { return F(n); } catch (BlueprintException) { throw Error($"\"{key}\" must be a number"); }
    }

    private static string Str(JsonObject o, string key, string def) => o[key] is JsonNode n ? n.ToString() : def;

    private bool Bool(JsonObject o, string key, bool def)
    {
        if (o[key] is not JsonValue v) return def;
        if (v.TryGetValue<bool>(out var b)) return b;
        throw Error($"\"{key}\" must be true or false");
    }

    private Vector3 Vec3(JsonObject o, string key, Vector3 def)
    {
        if (o[key] is not JsonNode n) return def;
        try { return Vec3Node(n); } catch (BlueprintException) { throw Error($"\"{key}\" must be [x, y, z]"); }
    }

    private static Vector3 Vec3Node(JsonNode? n)
    {
        if (n is JsonArray a && a.Count == 3) return new Vector3(F(a[0]), F(a[1]), F(a[2]));
        throw new BlueprintException($"expected [x, y, z], got {n?.ToJsonString() ?? "null"}");
    }

    private Vector2 Vec2(JsonObject o, string key)
    {
        if (o[key] is JsonArray a && a.Count == 2) return new Vector2(F(a[0]), F(a[1]));
        if (o[key] is JsonArray b && b.Count == 3) return new Vector2(F(b[0]), F(b[2]));
        throw Error($"\"{key}\" must be [x, z]");
    }

    private string Where() => _path.Count == 0 ? "blueprint" : string.Join(" › ", _path.Reverse());
    private BlueprintException Error(string msg) => new($"{Where()}: {msg}");
    private void Fail(string msg) => throw Error(msg);

    private static string Pretty(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].Replace('_', ' ');
}
