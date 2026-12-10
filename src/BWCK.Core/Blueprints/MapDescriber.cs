using System.Globalization;
using System.Numerics;
using System.Text;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Blueprints;

/// <summary>
/// Writes a compact Markdown "brief" of a map for a collaborator who can't see the viewport (an AI, a
/// reviewer on a phone...): notes and placeholders first (that's where the requests are), then the layout,
/// gameplay objects with world coordinates, lights, props, materials and environment.
/// The editor writes it next to the map on every save as <c>&lt;map&gt;.brief.md</c>.
/// </summary>
public static class MapDescriber
{
    public static string Describe(Scene scene, string? mapPath = null)
    {
        var sb = new StringBuilder();
        var nodes = scene.AllNodes().ToList();
        sb.AppendLine($"# Map brief: {scene.Name}");
        if (mapPath != null) sb.AppendLine($"File: `{Path.GetFileName(mapPath)}`  ·  generated {DateTime.Now:yyyy-MM-dd HH:mm}");
        if (!string.IsNullOrWhiteSpace(scene.Description)) sb.AppendLine().AppendLine(scene.Description.Trim());
        sb.AppendLine();
        sb.AppendLine("Units: meters. Y is up. North = -Z, south = +Z, east = +X, west = -X. Yaw in degrees (0 faces -Z, 90 faces -X). Positions are world coordinates.");
        var bounds = WorldBounds(nodes.Where(n => n is not NoteNode));
        if (!bounds.IsEmpty) sb.AppendLine($"Level bounds: {V(bounds.Min)} → {V(bounds.Max)} (size {V(bounds.Size)}).");
        sb.AppendLine($"Objects: {string.Join(", ", nodes.GroupBy(n => Kind(n)).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}"))}.");
        if (scene.Properties.Count > 0) sb.AppendLine($"Map properties: {string.Join(", ", scene.Properties.Select(kv => $"{kv.Key}={kv.Value}"))}.");

        // ---- notes
        var notes = nodes.OfType<NoteNode>().Where(n => n.IsEffectivelyVisible).ToList();
        var open = notes.Where(n => !n.Done).ToList();
        sb.AppendLine().AppendLine($"## Notes & placeholders ({open.Count} open, {notes.Count - open.Count} done)");
        if (notes.Count == 0) sb.AppendLine("_None._");
        foreach (var n in open.OrderBy(n => n.Kind == NoteKind.Issue ? 0 : n.Kind == NoteKind.Todo ? 1 : n.Kind == NoteKind.Placeholder ? 2 : 3)) sb.AppendLine(NoteLine(n));
        if (notes.Count > open.Count)
        {
            sb.AppendLine().AppendLine("Done:");
            foreach (var n in notes.Where(n => n.Done)) sb.AppendLine(NoteLine(n));
        }

        // ---- layout
        sb.AppendLine().AppendLine("## Layout");
        foreach (var top in scene.Root.Children) Outline(sb, top, 0);

        // ---- gameplay
        var entities = nodes.OfType<EntityNode>().ToList();
        sb.AppendLine().AppendLine($"## Entities ({entities.Count})");
        if (entities.Count == 0) sb.AppendLine("_None._");
        foreach (var e in entities)
        {
            var line = $"- **{e.ClassName}** \"{e.Name}\" at {V(e.WorldPosition)} yaw {Yaw(e)}";
            if (e.Children.OfType<BrushNode>().Any()) line += $", volume {Box(e.HierarchyBounds())}";
            sb.AppendLine(line + Props(e) + Tags(e) + In(e) + Hidden(e));
        }

        var triggers = nodes.OfType<BrushNode>().Where(b => b.Role == BrushRole.Trigger && b.Parent is not EntityNode).ToList();
        if (triggers.Count > 0)
        {
            sb.AppendLine().AppendLine("## Loose trigger volumes");
            foreach (var t in triggers) sb.AppendLine($"- \"{t.Name}\" {Box(t.WorldBounds())}{Props(t)}");
        }

        var lights = nodes.OfType<LightNode>().ToList();
        sb.AppendLine().AppendLine($"## Lights ({lights.Count})");
        if (lights.Count > 40)
        {
            // A generated level has hundreds: summarise by kind, position omitted (see the layout for where).
            sb.AppendLine("_Many lights: summarised by kind._");
            foreach (var g in lights.GroupBy(l => (l.Type, l.Name, Hex: l.Color.ToHex(), l.Intensity, l.Range)).OrderByDescending(g => g.Count()))
                sb.AppendLine($"- {g.Count()} × {g.Key.Type} \"{g.Key.Name}\" color {g.Key.Hex} intensity {N(g.Key.Intensity)} range {N(g.Key.Range)}");
        }
        else foreach (var l in lights)
            sb.AppendLine($"- {l.Type} \"{l.Name}\" at {V(l.WorldPosition)} color {l.Color.ToHex()} intensity {N(l.Intensity)}" +
                          (l.Type != LightType.Directional ? $" range {N(l.Range)}" : "") + (l.Type == LightType.Spot ? $" angle {N(l.SpotAngle)}° dir {V(l.WorldDirection)}" : "") + Hidden(l));

        var models = nodes.OfType<ModelNode>().ToList();
        if (models.Count > 0)
        {
            sb.AppendLine().AppendLine($"## Props / models ({models.Count})");
            foreach (var g in models.GroupBy(m => m.AssetPath))
            {
                sb.AppendLine($"- `{g.Key}` ×{g.Count()}:");
                foreach (var m in g.Take(30)) sb.AppendLine($"  - \"{m.Name}\" at {V(m.WorldPosition)} yaw {Yaw(m)}{(m.Scale != Vector3.One ? $" scale {V(m.Scale)}" : "")}{Props(m)}{Hidden(m)}");
                if (g.Count() > 30) sb.AppendLine($"  - … {g.Count() - 30} more");
            }
        }

        var paths = nodes.OfType<PathNode>().ToList();
        if (paths.Count > 0)
        {
            sb.AppendLine().AppendLine($"## Paths ({paths.Count})");
            foreach (var p in paths)
            {
                var w = p.WorldMatrix;
                var pts = p.Points.Select(pt => V(Vector3.Transform(pt, w))).ToList();
                sb.AppendLine($"- {p.Purpose} \"{p.Name}\"{(p.RoadWidth > 0 ? $" width {N(p.RoadWidth)} ({p.RoadMaterial})" : "")}{(p.Closed ? " closed loop" : "")}: {string.Join(" → ", pts.Take(24))}{(pts.Count > 24 ? " …" : "")}");
            }
        }

        foreach (var t in nodes.OfType<TerrainNode>())
        {
            float min = t.Heights.Length > 0 ? t.Heights.Min() : 0, max = t.Heights.Length > 0 ? t.Heights.Max() : 0;
            sb.AppendLine().AppendLine($"## Terrain \"{t.Name}\"");
            sb.AppendLine($"- center {V(t.WorldPosition)}, size {N(t.Size)} m, {t.Resolution}² samples, heights {N(min + t.WorldPosition.Y)} … {N(max + t.WorldPosition.Y)}, material {t.Material}");
        }

        // ---- look
        var used = nodes.OfType<BrushNode>().SelectMany(b => b.Brush.Faces.Select(f => f.Material)).GroupBy(m => m).OrderByDescending(g => g.Count()).ToList();
        sb.AppendLine().AppendLine("## Materials");
        foreach (var m in scene.Materials)
        {
            int uses = used.FirstOrDefault(g => string.Equals(g.Key, m.Name, StringComparison.OrdinalIgnoreCase))?.Count() ?? 0;
            sb.AppendLine($"- {m.Name}: {m.Color.ToHex()}{(m.TexturePath.Length > 0 ? $" texture `{m.TexturePath}`" : "")}{(m.Emission > 0 ? $" emissive {N(m.Emission)}" : "")}{(m.Opacity < 1 ? $" opacity {N(m.Opacity)}" : "")} — {(uses > 0 ? $"{uses} faces" : "unused")}");
        }

        var env = scene.Environment;
        sb.AppendLine().AppendLine("## Environment");
        sb.AppendLine($"- sky {env.SkyMode} ({env.SkyTopColor.ToHex()} → {env.SkyHorizonColor.ToHex()}), sun {(env.SunEnabled ? $"az {N(env.SunAzimuth)}° el {N(env.SunElevation)}° intensity {N(env.SunIntensity)} {env.SunColor.ToHex()}{(env.SunShadows ? " shadows" : "")}" : "off")}");
        sb.AppendLine($"- ambient {env.AmbientColor.ToHex()} × {N(env.AmbientIntensity)}, fog {env.FogMode}{(env.FogMode == FogMode.Linear ? $" {N(env.FogStart)}–{N(env.FogEnd)} m" : env.FogMode == FogMode.Exponential ? $" density {N(env.FogDensity)}" : "")}, exposure {N(env.Exposure)}");
        return sb.ToString();
    }

    private static string NoteLine(NoteNode n)
    {
        var sb = new StringBuilder($"- [{n.Kind.ToString().ToUpperInvariant()}]");
        if (n.Wants.Length > 0) sb.Append($" **wants: {n.Wants}**");
        if (n.Author.Length > 0) sb.Append($" ({n.Author})");
        sb.Append(n.IsArea ? $" area {Box(n.WorldBounds())}" : $" at {V(n.WorldPosition)}");
        if (n.Kind == NoteKind.Placeholder || n.Rotation != Vector3.Zero) sb.Append($" facing yaw {Yaw(n)}");
        if (n.Name != n.Wants && n.Name != "Note" && n.Name != n.Kind.ToString()) sb.Append($" \"{n.Name}\"");
        var text = n.Text.Trim().Replace("\r", "");
        if (text.Length > 0) sb.Append(": ").Append(text.Replace("\n", "\n    "));
        sb.Append(Props(n));
        return sb.Append(In(n)).ToString();
    }

    /// <summary>Tree outline. Groups with many plain brushes are summarized instead of listed.</summary>
    private static void Outline(StringBuilder sb, SceneNode n, int depth)
    {
        if (n is NoteNode) return; // listed above
        var indent = new string(' ', depth * 2);
        if (n is GroupNode or EntityNode)
        {
            var hb = n.HierarchyBounds();
            int brushes = n.SelfAndDescendants().Count(x => x is BrushNode);
            var blueprint = n.Properties.TryGetValue(BlueprintBuilder.IdProperty, out var id) ? $" [blueprint \"{id}\"]" : "";
            sb.AppendLine($"{indent}- {(n is EntityNode e ? $"entity {e.ClassName}" : "group")} \"{n.Name}\"{blueprint}{(hb.IsEmpty ? "" : " " + Box(hb))}{(brushes > 0 ? $", {brushes} brushes" : "")}{Hidden(n)}");
            var kids = n.Children.Where(c => c is not NoteNode).ToList();
            if (depth >= 2)
            {
                var mats = kids.OfType<BrushNode>().SelectMany(b => b.Brush.Faces.Select(f => f.Material)).Distinct().Take(4);
                if (kids.Count > 0) sb.AppendLine($"{indent}  - ({kids.Count} children; materials: {string.Join(", ", mats)})");
                return;
            }
            // Many brushes (a generated room has hundreds) or lights: one summary line each, the rest one by one.
            var brushKids = kids.OfType<BrushNode>().ToList();
            var lightKids = kids.OfType<LightNode>().ToList();
            bool manyBrushes = brushKids.Count > 6, manyLights = lightKids.Count > 3;
            if (manyBrushes)
            {
                var names = brushKids.GroupBy(b => b.Name).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key} ×{g.Count()}");
                var mats = brushKids.SelectMany(b => b.Brush.Faces.Select(f => f.Material)).Distinct().Take(5);
                sb.AppendLine($"{indent}  - {brushKids.Count} brushes ({string.Join(", ", names)}); materials: {string.Join(", ", mats)}");
            }
            if (manyLights) sb.AppendLine($"{indent}  - {lightKids.Count} lights");
            foreach (var c in kids)
            {
                if (manyBrushes && c is BrushNode || manyLights && c is LightNode) continue;
                Outline(sb, c, depth + 1);
            }
            return;
        }
        switch (n)
        {
            case BrushNode b:
                sb.AppendLine($"{indent}- brush \"{b.Name}\" {Box(b.WorldBounds())} {Materials(b)}{(b.Role != BrushRole.Solid ? $" role {b.Role}" : "")}{Props(b)}{Hidden(b)}");
                break;
            case TerrainNode t:
                sb.AppendLine($"{indent}- terrain \"{t.Name}\" (see Terrain)");
                break;
            default:
                // Entities/lights/models/paths are listed in their own sections; keep the outline short.
                sb.AppendLine($"{indent}- {Singular(n)} \"{n.Name}\" at {V(n.WorldPosition)}");
                break;
        }
    }

    /// <summary>
    /// " in Hall": the smallest named group (room, corridor...) whose bounds contain the node's position.
    /// Blueprint root groups and the world root are skipped: they contain everything.
    /// </summary>
    private static string In(SceneNode n)
    {
        var scene = n;
        while (scene.Parent != null) scene = scene.Parent;
        var pos = n.WorldPosition + new Vector3(0, 0.05f, 0);
        GroupNode? best = null;
        float bestVolume = float.MaxValue;
        foreach (var g in scene.SelfAndDescendants().OfType<GroupNode>())
        {
            if (g.Parent == null || g.Properties.ContainsKey(BlueprintBuilder.IdProperty)) continue;
            var b = g.HierarchyBounds();
            if (b.IsEmpty || pos.X < b.Min.X || pos.Y < b.Min.Y || pos.Z < b.Min.Z || pos.X > b.Max.X || pos.Y > b.Max.Y || pos.Z > b.Max.Z) continue;
            float vol = b.Size.X * b.Size.Y * b.Size.Z;
            if (vol < bestVolume) { bestVolume = vol; best = g; }
        }
        return best != null ? $" — in \"{best.Name}\"" : "";
    }

    private static string Materials(BrushNode b)
    {
        var m = b.Brush.Faces.Select(f => f.Material).Distinct().ToList();
        return m.Count == 1 ? m[0] : string.Join("/", m.Take(3)) + (m.Count > 3 ? "/…" : "");
    }

    private static string Kind(SceneNode n) => n switch
    {
        BrushNode => "brushes", ModelNode => "models", LightNode => "lights", EntityNode => "entities",
        TerrainNode => "terrains", PathNode => "paths", NoteNode => "notes", GroupNode => "groups", _ => "other",
    };

    private static string Singular(SceneNode n) => n switch
    {
        ModelNode => "model", LightNode => "light", PathNode => "path", EntityNode => "entity", _ => n.GetType().Name.Replace("Node", "").ToLowerInvariant(),
    };

    private static Bounds WorldBounds(IEnumerable<SceneNode> nodes)
    {
        var b = Bounds.Empty;
        foreach (var n in nodes) if (n is not GroupNode) b.Encapsulate(n.WorldBounds());
        return b;
    }

    private static string Props(SceneNode n) => n.Properties.Count == 0 ? "" : " {" + string.Join(", ", n.Properties.Select(kv => $"{kv.Key}: {kv.Value}")) + "}";
    private static string Tags(SceneNode n) => string.IsNullOrWhiteSpace(n.Tags) ? "" : $" tags [{n.Tags}]";
    private static string Hidden(SceneNode n) => n.IsEffectivelyVisible ? "" : " (hidden)";
    private static string Yaw(SceneNode n)
    {
        // World yaw from the world matrix's forward (-Z) axis.
        var f = Vector3.TransformNormal(-Vector3.UnitZ, n.WorldMatrix);
        float yaw = MathF.Atan2(-f.X, -f.Z) * MathUtil.Rad2Deg;
        return N(MathF.Round(yaw)) + "°";
    }
    private static string Box(Bounds b) => $"{V(b.Min)}–{V(b.Max)}";
    private static string V(Vector3 v) => $"({N(v.X)}, {N(v.Y)}, {N(v.Z)})";
    private static string N(float f) => (MathF.Abs(f) < 0.005f ? 0 : f).ToString("0.##", CultureInfo.InvariantCulture);
}
