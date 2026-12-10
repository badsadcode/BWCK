using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Blueprints;

/// <summary>One line of a <see cref="MapDiff"/>: a verb ("Moved", "Added"...), the thing it is about, and the details.</summary>
public sealed record MapChange(string Verb, string Subject, string Detail = "")
{
    public override string ToString()
    {
        var d = Detail.TrimStart();
        return $"{Verb,-9} {Subject}{(d.Length == 0 ? "" : d[0] is ':' or ',' ? d : " " + d)}";
    }
}

/// <summary>
/// "What did Tom change?" Compares two versions of a map and lists the changes in plain words:
/// moved / resized / reshaped brushes, added and deleted things, property and material edits, notes.
/// Used by <c>bwck-cli diff old.bwmap new.bwmap</c> so a collaborator reads a short list instead of the
/// whole level again.
///
/// How nodes are paired: by <see cref="SceneNode.Id"/> first; what's left is paired by type + name + parent
/// name when that is unique on both sides (blueprint rebuilds give children fresh ids but the same names).
/// Geometry is compared in the parent's space when the parent didn't change, so moving a group is one line,
/// not one line per brush inside it. Added/deleted groups are one line with a count of what they hold.
/// </summary>
public static class MapDiff
{
    /// <summary>Distances below this (meters) count as "unchanged".</summary>
    public const float Epsilon = 0.005f;

    public static List<MapChange> Compare(Scene before, Scene after)
    {
        var changes = new List<MapChange>();
        SceneLevel(before, after, changes);

        var oldNodes = before.AllNodes().ToList();
        var newNodes = after.AllNodes().ToList();
        var pairs = Pair(oldNodes, newNodes);           // new -> old
        var matchedOld = new HashSet<SceneNode>(pairs.Values);

        // A name used twice ("Step", "Step"...) gets its position added so each line says which one.
        var labels = new Dictionary<SceneNode, string>();
        foreach (var list in new[] { oldNodes, newNodes })
        {
            var repeated = list.GroupBy(n => (n.GetType(), n.Name)).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
            foreach (var n in list) labels[n] = Label(n, repeated.Contains(n));
        }
        string L(SceneNode n) => labels[n];

        // Order: notes first (that's where the requests are), then edits, additions and deletions, each in tree order.
        var nodeChanges = new List<((int, int, int) Order, MapChange Change)>();
        (int, int, int) Order(SceneNode n, int category, List<SceneNode> list) => (n is NoteNode ? 0 : 1, category, list.IndexOf(n));
        foreach (var (n, o) in pairs)
            foreach (var c in NodeChanges(o, n, pairs, L)) nodeChanges.Add((Order(n, 0, newNodes), c));
        // Added: report the topmost added node only (its contents are summarised).
        foreach (var n in newNodes.Where(n => !pairs.ContainsKey(n)))
        {
            if (n.Parent != null && n.Parent != after.Root && !pairs.ContainsKey(n.Parent)) continue;
            nodeChanges.Add((Order(n, 1, newNodes), new MapChange("Added", L(n), Contents(n) + Where(n) + AddedDetail(n, L(n)))));
        }
        foreach (var o in oldNodes.Where(o => !matchedOld.Contains(o)))
        {
            if (o.Parent != null && o.Parent != before.Root && !matchedOld.Contains(o.Parent)) continue;
            nodeChanges.Add((Order(o, 2, oldNodes), new MapChange("Deleted", L(o), Contents(o).Trim())));
        }

        changes.AddRange(nodeChanges.OrderBy(c => c.Order).Select(c => c.Change));
        return changes;
    }

    /// <summary>The changes as text, one per line; "No changes." when there are none.</summary>
    public static string Format(IReadOnlyList<MapChange> changes)
    {
        if (changes.Count == 0) return "No changes.";
        var sb = new StringBuilder();
        foreach (var c in changes) sb.AppendLine(c.ToString());
        return sb.ToString().TrimEnd();
    }

    // ------------------------------------------------------------------ pairing

    private static Dictionary<SceneNode, SceneNode> Pair(List<SceneNode> oldNodes, List<SceneNode> newNodes)
    {
        var result = new Dictionary<SceneNode, SceneNode>();
        var oldById = new Dictionary<Guid, SceneNode>();
        foreach (var o in oldNodes) oldById.TryAdd(o.Id, o);
        foreach (var n in newNodes)
            if (oldById.TryGetValue(n.Id, out var o) && o.GetType() == n.GetType()) result[n] = o;

        // Leftovers: same type, name and parent name. Several with one name (eight "Step"s) pair nearest-first.
        var usedOld = new HashSet<SceneNode>(result.Values);
        string Key(SceneNode x) => $"{x.GetType().Name}|{x.Name}|{x.Parent?.Name}";
        var oldByKey = oldNodes.Where(o => !usedOld.Contains(o)).GroupBy(Key).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var g in newNodes.Where(n => !result.ContainsKey(n)).GroupBy(Key))
        {
            if (!oldByKey.TryGetValue(g.Key, out var olds)) continue;
            var news = g.ToList();
            var candidates = from n in news from o in olds
                             orderby Vector3.DistanceSquared(Center(n), Center(o))
                             select (n, o);
            var takenN = new HashSet<SceneNode>(); var takenO = new HashSet<SceneNode>();
            foreach (var (n, o) in candidates.ToList())
                if (!takenN.Contains(n) && !takenO.Contains(o)) { result[n] = o; takenN.Add(n); takenO.Add(o); }
        }
        return result;
    }

    // ------------------------------------------------------------------ per node

    private static IEnumerable<MapChange> NodeChanges(SceneNode o, SceneNode n, Dictionary<SceneNode, SceneNode> pairs, Func<SceneNode, string> label)
    {
        var subject = label(n);
        if (o.Name != n.Name) yield return new MapChange("Renamed", label(o), $"→ \"{n.Name}\"");

        bool sameParent = (o.Parent == null && n.Parent == null)
            || (n.Parent != null && o.Parent != null && pairs.TryGetValue(n.Parent, out var po) && po == o.Parent)
            || (n.Parent?.Parent == null && o.Parent?.Parent == null); // both directly under the root
        if (!sameParent)
            yield return new MapChange("Regrouped", subject, $"from {ParentName(o)} to {ParentName(n)}");

        // Geometry / placement.
        if (n is BrushNode nb && o is BrushNode ob)
        {
            foreach (var c in BrushGeometry(ob, nb, sameParent, subject)) yield return c;
            var om = Materials(ob); var nm = Materials(nb);
            if (om != nm) yield return new MapChange("Material", subject, $"{om} → {nm}");
        }
        else
        {
            Vector3 op = sameParent ? o.Position : o.WorldPosition, np = sameParent ? n.Position : n.WorldPosition;
            if (Vector3.Distance(op, np) > Epsilon)
                yield return new MapChange("Moved", subject, Direction(np - op) + (n is GroupNode && n.Children.Count > 0 ? $" (with its {Count(n.Children.Count, "child", "children")})" : ""));
            if (Changed(o.Rotation, n.Rotation, 0.05f))
            {
                var dy = n.Rotation.Y - o.Rotation.Y;
                if (!Changed(o.Rotation with { Y = 0 }, n.Rotation with { Y = 0 }, 0.05f))
                    yield return new MapChange("Turned", subject, $"{(dy > 0 ? "left" : "right")} {N(MathF.Abs(dy))}° (yaw {N(o.Rotation.Y)}° → {N(n.Rotation.Y)}°)");
                else
                    yield return new MapChange("Rotated", subject, $"{V(o.Rotation)} → {V(n.Rotation)}");
            }
            if (Changed(o.Scale, n.Scale, 0.001f)) yield return new MapChange("Scaled", subject, $"{V(o.Scale)} → {V(n.Scale)}");
        }

        // Type-specific settings (light intensity, entity class, note text...), found by reflection so new
        // node properties show up here without touching this file.
        foreach (var p in SettingProperties(n.GetType()))
        {
            var ov = p.GetValue(o); var nv = p.GetValue(n);
            if (ValuesEqual(ov, nv)) continue;
            yield return SettingChange(n, subject, p, ov, nv);
        }

        if (o.Visible != n.Visible) yield return new MapChange(n.Visible ? "Shown" : "Hidden", subject);
        if (o.Locked != n.Locked) yield return new MapChange(n.Locked ? "Locked" : "Unlocked", subject);
        if (o.Tags != n.Tags) yield return new MapChange("Tags", subject, $"[{o.Tags}] → [{n.Tags}]");
        foreach (var c in DictChanges(o.Properties, n.Properties, subject)) yield return c;
    }

    private static IEnumerable<MapChange> BrushGeometry(BrushNode o, BrushNode n, bool sameParent, string subject)
    {
        // Corners in the parent's space (or the world when it moved to another group).
        var ov = Corners(o, sameParent); var nv = Corners(n, sameParent);
        if (ov.Count == nv.Count && ov.Zip(nv).All(t => Vector3.Distance(t.First, t.Second) <= Epsilon)) yield break;

        var ob = BoundsOf(ov); var nb = BoundsOf(nv);
        bool sameSize = !Changed(ob.Size, nb.Size, Epsilon);
        var shifted = ov.Select(v => v + (nb.Min - ob.Min)).ToList();
        bool sameShape = sameSize && ov.Count == nv.Count && SortedPoints(shifted).Zip(nv).All(t => Vector3.Distance(t.First, t.Second) <= Epsilon);

        if (sameShape) { yield return new MapChange("Moved", subject, Direction(nb.Min - ob.Min)); yield break; }
        if (!Changed(ob.Min, nb.Min, Epsilon) && !Changed(ob.Max, nb.Max, Epsilon))
        {
            yield return new MapChange("Reshaped", subject, ov.Count == nv.Count ? "(corners moved, same extent)" : $"({ov.Count} → {nv.Count} corners, same extent)");
            yield break;
        }
        if (sameSize)
        {
            yield return new MapChange("Moved", subject, Direction(nb.Min - ob.Min) + " and reshaped");
            yield break;
        }

        // Resized: say per axis how long it was and which side moved.
        var parts = new List<string>();
        string[] axis = { "east-west", "tall", "north-south" };
        string[] minSide = { "west", "bottom", "north" }, maxSide = { "east", "top", "south" };
        for (int a = 0; a < 3; a++)
        {
            float os = Get(ob.Size, a), ns = Get(nb.Size, a);
            if (MathF.Abs(os - ns) <= Epsilon)
            {
                float d = Get(nb.Min, a) - Get(ob.Min, a);
                if (MathF.Abs(d) > Epsilon) parts.Add($"moved {Direction(Axis(a) * d)}");
                continue;
            }
            var sides = new List<string>();
            float dmin = Get(nb.Min, a) - Get(ob.Min, a), dmax = Get(nb.Max, a) - Get(ob.Max, a);
            if (MathF.Abs(dmin) > Epsilon) sides.Add($"{minSide[a]} side {Direction(Axis(a) * dmin)}");
            if (MathF.Abs(dmax) > Epsilon) sides.Add($"{maxSide[a]} side {Direction(Axis(a) * dmax)}");
            parts.Add($"{N(os)} → {N(ns)} m {axis[a]}" + (sides.Count > 0 ? $" ({string.Join(", ", sides)})" : ""));
        }
        bool boxy = IsBox(o) && IsBox(n);
        yield return new MapChange("Resized", subject, string.Join("; ", parts) + (boxy || ov.Count == nv.Count ? "" : $"; {ov.Count} → {nv.Count} corners"));
    }

    private static MapChange SettingChange(SceneNode n, string subject, PropertyInfo p, object? ov, object? nv)
    {
        var name = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? p.Name;
        if (n is NoteNode note)
        {
            if (p.Name == nameof(NoteNode.Done)) return new MapChange(note.Done ? "Done" : "Reopened", subject, Quote(note.Text));
            if (p.Name == nameof(NoteNode.Text)) return new MapChange("Edited", subject, $"{Quote((string?)ov)} → {Quote((string?)nv)}");
        }
        if (ov is IList ol && nv is IList nl)
            return new MapChange("Changed", subject, ol.Count == nl.Count ? $"{name} edited" : $"{name}: {ol.Count} → {nl.Count} {(p.Name == "Points" ? "points" : "items")}");
        if (ov is Array || nv is Array) return new MapChange("Changed", subject, $"{name} edited");
        return new MapChange("Changed", subject, $"{name}: {Value(ov)} → {Value(nv)}");
    }

    private static IEnumerable<MapChange> DictChanges(Dictionary<string, string> o, Dictionary<string, string> n, string subject, string what = "property")
    {
        foreach (var kv in n)
        {
            if (!o.TryGetValue(kv.Key, out var old)) yield return new MapChange("Changed", subject, $"{what} {kv.Key} added = {kv.Value}");
            else if (old != kv.Value) yield return new MapChange("Changed", subject, $"{what} {kv.Key}: {old} → {kv.Value}");
        }
        foreach (var kv in o)
            if (!n.ContainsKey(kv.Key)) yield return new MapChange("Changed", subject, $"{what} {kv.Key} removed (was {kv.Value})");
    }

    // ------------------------------------------------------------------ scene level

    private static void SceneLevel(Scene o, Scene n, List<MapChange> changes)
    {
        if (o.Name != n.Name) changes.Add(new MapChange("Renamed", "map", $"\"{o.Name}\" → \"{n.Name}\""));
        if (o.Description.Trim() != n.Description.Trim()) changes.Add(new MapChange("Changed", "map", "description edited"));
        changes.AddRange(DictChanges(o.Properties, n.Properties, "map"));
        foreach (var (section, ov, nv) in new (string, object, object)[] { ("environment", o.Environment, n.Environment), ("export settings", o.Export, n.Export) })
            foreach (var p in ov.GetType().GetProperties().Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() == null))
            {
                var a = p.GetValue(ov); var b = p.GetValue(nv);
                if (!ValuesEqual(a, b)) changes.Add(new MapChange("Changed", section, $"{p.Name}: {Value(a)} → {Value(b)}"));
            }

        var om = o.Materials.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var nm = n.Materials.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var m in n.Materials)
        {
            if (!om.TryGetValue(m.Name, out var old)) { changes.Add(new MapChange("Added", $"material \"{m.Name}\"", m.TexturePath.Length > 0 ? $"({m.TexturePath})" : $"({m.Color.ToHex()})")); continue; }
            foreach (var p in typeof(MaterialDef).GetProperties().Where(p => p.CanRead && p.CanWrite && p.Name != nameof(MaterialDef.Name)))
            {
                var a = p.GetValue(old); var b = p.GetValue(m);
                if (!ValuesEqual(a, b)) changes.Add(new MapChange("Changed", $"material \"{m.Name}\"", $"{p.Name}: {Value(a)} → {Value(b)}"));
            }
        }
        foreach (var m in o.Materials.Where(m => !nm.ContainsKey(m.Name))) changes.Add(new MapChange("Deleted", $"material \"{m.Name}\""));
    }

    // ------------------------------------------------------------------ helpers

    private static readonly HashSet<string> SkippedSettings = new()
    {
        nameof(SceneNode.Id), nameof(SceneNode.Name), nameof(SceneNode.Tags), nameof(SceneNode.Visible), nameof(SceneNode.Locked),
        nameof(SceneNode.Position), nameof(SceneNode.Rotation), nameof(SceneNode.Scale), nameof(SceneNode.Properties),
        nameof(SceneNode.Children), nameof(BrushNode.Brush),
    };

    private static IEnumerable<PropertyInfo> SettingProperties(Type t) =>
        t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
         .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && !SkippedSettings.Contains(p.Name)
                  && p.GetCustomAttribute<JsonIgnoreAttribute>() == null);

    private static bool ValuesEqual(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is float fa && b is float fb) return MathF.Abs(fa - fb) <= 1e-4f;
        if (a is Vector3 va && b is Vector3 vb) return !Changed(va, vb, Epsilon);
        if (a is IList la && b is IList lb)
        {
            if (la.Count != lb.Count) return false;
            for (int i = 0; i < la.Count; i++) if (!ValuesEqual(la[i], lb[i])) return false;
            return true;
        }
        return a.Equals(b);
    }

    private static string Value(object? v) => v switch
    {
        null => "none",
        string s => s.Length == 0 ? "\"\"" : $"\"{s}\"",
        float f => N(f),
        double d => N((float)d),
        bool b => b ? "on" : "off",
        Vector3 vec => V(vec),
        ColorRgb c => "#" + c.ToHex().TrimStart('#'),
        _ => v.ToString() ?? "?",
    };

    private static List<Vector3> Corners(BrushNode b, bool parentSpace)
    {
        var m = parentSpace ? b.LocalMatrix : b.WorldMatrix;
        return SortedPoints(b.Brush.Vertices().Select(v => Vector3.Transform(new Vector3((float)v.X, (float)v.Y, (float)v.Z), m)));
    }

    // Rounded to the epsilon grid so the same corners sort the same way.
    private static List<Vector3> SortedPoints(IEnumerable<Vector3> pts) =>
        pts.Select(p => new Vector3(R(p.X), R(p.Y), R(p.Z))).OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z).ToList();
    private static float R(float f) => MathF.Round(f / 0.01f) * 0.01f;

    private static Bounds BoundsOf(List<Vector3> pts)
    {
        var b = Bounds.Empty;
        foreach (var p in pts) b.Encapsulate(p);
        return b;
    }

    private static Vector3 Center(SceneNode n) => n is GroupNode ? n.WorldPosition : n.WorldBounds().Center;

    private static bool IsBox(BrushNode b) => b.Brush.Vertices().Count == 8 && b.Brush.Faces.Count == 6;

    private static bool Changed(Vector3 a, Vector3 b, float eps) =>
        MathF.Abs(a.X - b.X) > eps || MathF.Abs(a.Y - b.Y) > eps || MathF.Abs(a.Z - b.Z) > eps;

    private static float Get(Vector3 v, int a) => a == 0 ? v.X : a == 1 ? v.Y : v.Z;
    private static Vector3 Axis(int a) => a == 0 ? Vector3.UnitX : a == 1 ? Vector3.UnitY : Vector3.UnitZ;

    /// <summary>"2 m east, 1 m up". +X east, +Y up, -Z north.</summary>
    public static string Direction(Vector3 d)
    {
        var parts = new List<string>();
        if (MathF.Abs(d.X) > Epsilon) parts.Add($"{N(MathF.Abs(d.X))} m {(d.X > 0 ? "east" : "west")}");
        if (MathF.Abs(d.Z) > Epsilon) parts.Add($"{N(MathF.Abs(d.Z))} m {(d.Z > 0 ? "south" : "north")}");
        if (MathF.Abs(d.Y) > Epsilon) parts.Add($"{N(MathF.Abs(d.Y))} m {(d.Y > 0 ? "up" : "down")}");
        return parts.Count == 0 ? "in place" : string.Join(", ", parts);
    }

    private static string Materials(BrushNode b)
    {
        var m = b.Brush.Faces.Select(f => f.Material).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        return m.Count == 1 ? m[0] : string.Join("/", m);
    }

    private static string Kind(SceneNode n) => n switch
    {
        BrushNode b => b.Role == BrushRole.Solid ? "brush" : $"{b.Role.ToString().ToLowerInvariant()} brush",
        EntityNode e => $"entity {e.ClassName}",
        NoteNode note => note.Kind == NoteKind.Note ? "note" : note.Kind.ToString().ToLowerInvariant(),
        _ => n.GetType().Name.Replace("Node", "").ToLowerInvariant(),
    };

    /// <summary>brush "Floor", or brush at (3, 0, -2) when the name says nothing.</summary>
    private static string Label(SceneNode n, bool nameRepeated)
    {
        if (n is NoteNode note)
        {
            var who = note.Author.Length > 0 ? $" ({note.Author})" : "";
            return $"{Kind(n)}{who} at {V(n.WorldPosition)}";
        }
        bool generic = n.Name.Length == 0 || n.Name == n.TypeLabel || n.Name == n.GetType().Name.Replace("Node", "");
        return generic ? $"{Kind(n)} at {V(Center(n))}"
             : nameRepeated ? $"{Kind(n)} \"{n.Name}\" at {V(Center(n))}"
             : $"{Kind(n)} \"{n.Name}\"";
    }

    private static string AddedDetail(SceneNode n, string label) => n switch
    {
        BrushNode b when label.Contains(" at (") => $", size {V(b.WorldBounds().Size)}",
        _ when label.Contains(" at (") && n is not NoteNode => "",
        NoteNode note => $": {Quote(note.Text)}" + (note.Wants.Length > 0 ? $" (wants {note.Wants})" : ""),
        BrushNode b when n.Name != n.TypeLabel => $" at {V(b.WorldBounds().Center)}, size {V(b.WorldBounds().Size)}",
        BrushNode b => $", size {V(b.WorldBounds().Size)}",
        GroupNode => "",
        _ when n.Name != n.TypeLabel => $" at {V(n.WorldPosition)}",
        _ => "",
    };

    private static string Contents(SceneNode n)
    {
        var inside = n.SelfAndDescendants().Skip(1).ToList();
        if (inside.Count == 0) return "";
        var parts = inside.GroupBy(c => c switch
        {
            BrushNode => "brush", LightNode => "light", EntityNode => "entity", ModelNode => "model",
            NoteNode => "note", PathNode => "path", GroupNode => "group", _ => "other",
        }).Select(g => Count(g.Count(), g.Key, g.Key == "entity" ? "entities" : g.Key + (g.Key.EndsWith("sh") ? "es" : "s")));
        return $" ({string.Join(", ", parts)})";
    }

    private static string Where(SceneNode n) => n.Parent is { Parent: not null } p ? $" in \"{p.Name}\"" : "";
    private static string ParentName(SceneNode n) => n.Parent is { Parent: not null } p ? $"\"{p.Name}\"" : "the top level";
    private static string Count(int c, string one, string many) => $"{c} {(c == 1 ? one : many)}";
    private static string Quote(string? s)
    {
        s = (s ?? "").Replace("\r", "").Replace("\n", " / ").Trim();
        return $"\"{(s.Length > 80 ? s[..77] + "…" : s)}\"";
    }
    private static string V(Vector3 v) => $"({N(v.X)}, {N(v.Y)}, {N(v.Z)})";
    private static string N(float f) => (MathF.Abs(f) < 0.005f ? 0 : f).ToString("0.##", CultureInfo.InvariantCulture);
}
