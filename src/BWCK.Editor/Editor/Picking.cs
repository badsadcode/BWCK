using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Editor.Editor;

/// <summary>Result of a viewport raycast.</summary>
public readonly record struct PickHit(SceneNode Node, float Distance, Vector3 Point, Vector3 Normal, int Face);

/// <summary>
/// Flat list of everything pickable (visible, unlocked) with its world matrix, inverse and world box, so a pick
/// is a cheap ray/box test per node plus exact tests for the few boxes the ray hits. Without it every hover
/// recomputed world matrices up the parent chain for every node (~7 ms per mouse move on a 7k-brush level).
/// Rebuilt lazily after any <see cref="EditorDocument.Changed"/>.
/// </summary>
public sealed class PickIndex
{
    internal readonly record struct Entry(SceneNode Node, Matrix4x4 World, Matrix4x4 Inverse, Bounds Box, bool AlwaysTest);

    private readonly EditorDocument _doc;
    private readonly List<Entry> _entries = new();
    private bool _dirty = true;

    public PickIndex(EditorDocument doc)
    {
        _doc = doc;
        doc.Changed += _ => _dirty = true;
    }

    /// <summary>Forces a rebuild before the next pick (for changes made outside <see cref="EditorDocument.Execute"/>).</summary>
    public void Invalidate() => _dirty = true;

    internal List<Entry> Entries
    {
        get
        {
            if (_dirty) Rebuild();
            return _entries;
        }
    }

    private void Rebuild()
    {
        _entries.Clear();
        foreach (var c in _doc.Scene.Root.Children) Visit(c, Matrix4x4.Identity);
        _dirty = false;
    }

    private void Visit(SceneNode node, Matrix4x4 parentWorld)
    {
        // Hidden or locked parents hide/lock their whole subtree.
        if (!node.Visible || node.Locked) return;
        var world = node.LocalMatrix * parentWorld;
        if (node is BrushNode or TerrainNode or ModelNode or PathNode or NoteNode or LightNode or EntityNode
            && Matrix4x4.Invert(world, out var inv))
        {
            // Models and entities get their bounds lazily (mesh load / entity definition), so they are always
            // tested exactly (RaycastNode does its own box check for them).
            bool always = node is ModelNode or EntityNode;
            _entries.Add(new Entry(node, world, inv, always ? Bounds.Empty : WorldBox(node, world), always));
        }
        foreach (var c in node.Children) Visit(c, world);
    }

    /// <summary>A world box that contains everything <see cref="Picking.RaycastNode"/> can hit on this node.</summary>
    private static Bounds WorldBox(SceneNode node, Matrix4x4 world)
    {
        Bounds local;
        switch (node)
        {
            case PathNode p:
                local = Bounds.Empty;
                foreach (var pt in p.Points) local.Encapsulate(new Bounds(pt - new Vector3(0.35f), pt + new Vector3(0.35f)));
                break;
            case NoteNode note:
                local = note.LocalBounds();
                local.Encapsulate(note.PinBounds());
                local = local.Expanded(0.15f);
                break;
            case LightNode:
                local = node.LocalBounds().Expanded(0.15f);
                break;
            default:
                local = node.LocalBounds().Expanded(0.02f);
                break;
        }
        return local.IsEmpty ? local : local.Transformed(world);
    }
}

/// <summary>Ray picking against the scene (brushes exactly, models per triangle, helpers by box).</summary>
public static class Picking
{
    /// <summary>Nearest hit. Boxes are visited front to back and the search stops once a box starts behind the best hit.</summary>
    public static PickHit? Raycast(EditorDocument doc, Ray ray, Func<SceneNode, bool>? filter = null, bool includeHelpers = true)
    {
        var candidates = new List<(float Enter, PickIndex.Entry Entry)>();
        foreach (var e in doc.Picks.Entries)
        {
            if (filter != null && !filter(e.Node)) continue;
            float? t = e.AlwaysTest ? 0 : e.Box.Raycast(ray);
            if (t != null) candidates.Add((t.Value, e));
        }
        candidates.Sort((a, b) => a.Enter.CompareTo(b.Enter));
        PickHit? best = null;
        foreach (var (enter, e) in candidates)
        {
            if (best != null && enter > best.Value.Distance) break;
            var hit = RaycastNode(doc, e.Node, ray, includeHelpers, e.World, e.Inverse);
            if (hit is { } h && (best == null || h.Distance < best.Value.Distance)) best = h;
        }
        return best;
    }

    /// <summary>Every hit along the ray (any order): the 2D views pick through walls.</summary>
    public static List<PickHit> RaycastAll(EditorDocument doc, Ray ray, bool includeHelpers = true)
    {
        var hits = new List<PickHit>();
        foreach (var e in doc.Picks.Entries)
        {
            if (!e.AlwaysTest && e.Box.Raycast(ray) == null) continue;
            if (RaycastNode(doc, e.Node, ray, includeHelpers, e.World, e.Inverse) is { } h) hits.Add(h);
        }
        return hits;
    }

    public static PickHit? RaycastNode(EditorDocument doc, SceneNode node, Ray ray, bool includeHelpers = true)
    {
        var world = node.WorldMatrix;
        if (!Matrix4x4.Invert(world, out var inv)) return null;
        return RaycastNode(doc, node, ray, includeHelpers, world, inv);
    }

    private static PickHit? RaycastNode(EditorDocument doc, SceneNode node, Ray ray, bool includeHelpers, Matrix4x4 world, Matrix4x4 inv)
    {
        var local = ray.Transformed(inv);
        switch (node)
        {
            case BrushNode b:
            {
                var r = b.Brush.Raycast(Vector3d.From(local.Origin), Vector3d.From(local.Direction));
                if (r == null) return null;
                var lp = local.Origin + local.Direction * (float)r.Value.Distance;
                return Finish(node, ray, world, lp, b.Brush.Faces[r.Value.Face].Plane.Normal.ToVector3(), r.Value.Face);
            }
            case TerrainNode t:
                return RaycastTerrain(t, ray, local, world);
            case ModelNode m:
            {
                var bb = m.LocalBounds();
                if (bb.Raycast(local) == null) return null;
                var mesh = doc.Assets.GetModelMesh(m);
                if (mesh == null) return BoxHit(node, ray, local, world, bb);
                float best = float.MaxValue; Vector3 bn = Vector3.UnitY;
                foreach (var (a, b2, c) in mesh.Triangles(Matrix4x4.Identity))
                {
                    var d = local.IntersectTriangle(a, b2, c);
                    if (d.HasValue && d.Value < best) { best = d.Value; bn = Vector3.Normalize(Vector3.Cross(b2 - a, c - a)); }
                }
                if (best == float.MaxValue) return null;
                if (Vector3.Dot(bn, local.Direction) > 0) bn = -bn;
                return Finish(node, ray, world, local.At(best), bn, -1);
            }
            case PathNode p when includeHelpers:
            {
                // Path: pick its points (small boxes) or the road surface bounds.
                PickHit? best = null;
                foreach (var pt in p.Points)
                {
                    var bb = new Bounds(pt - new Vector3(0.3f), pt + new Vector3(0.3f));
                    var h = BoxHit(node, ray, local, world, bb);
                    if (h is { } hh && (best == null || hh.Distance < best.Value.Distance)) best = hh;
                }
                return best;
            }
            case NoteNode note when includeHelpers:
                return BoxHit(node, ray, local, world, note.PinBounds().Expanded(0.1f));
            case LightNode or EntityNode when includeHelpers:
                return BoxHit(node, ray, local, world, node.LocalBounds().Expanded(node is LightNode ? 0.1f : 0f));
        }
        return null;
    }

    private static PickHit? BoxHit(SceneNode node, Ray ray, Ray local, Matrix4x4 world, Bounds bb)
    {
        var t = bb.Raycast(local);
        if (t == null) return null;
        var lp = local.At(t.Value);
        // Normal of the box face that was hit.
        var c = bb.Center; var e = bb.Size * 0.5f; var d = (lp - c) / new Vector3(MathF.Max(e.X, 1e-4f), MathF.Max(e.Y, 1e-4f), MathF.Max(e.Z, 1e-4f));
        var ad = Vector3.Abs(d);
        var n = ad.X > ad.Y && ad.X > ad.Z ? new Vector3(MathF.Sign(d.X), 0, 0) : ad.Y > ad.Z ? new Vector3(0, MathF.Sign(d.Y), 0) : new Vector3(0, 0, MathF.Sign(d.Z));
        return Finish(node, ray, world, lp, n, -1);
    }

    private static PickHit Finish(SceneNode node, Ray ray, Matrix4x4 world, Vector3 localPoint, Vector3 localNormal, int face)
    {
        var wp = Vector3.Transform(localPoint, world);
        Matrix4x4.Invert(world, out var inv);
        var wn = Vector3.TransformNormal(localNormal, Matrix4x4.Transpose(inv));
        wn = wn.LengthSquared() > 0 ? Vector3.Normalize(wn) : Vector3.UnitY;
        return new PickHit(node, Vector3.Distance(ray.Origin, wp), wp, wn, face);
    }

    private static PickHit? RaycastTerrain(TerrainNode t, Ray ray, Ray local, Matrix4x4 world)
    {
        var bb = t.LocalBounds().Expanded(0.01f);
        var enter = bb.Raycast(local);
        if (enter == null) return null;
        float step = MathF.Max(0.05f, t.CellSize * 0.5f);
        float maxT = enter.Value + bb.Size.Length() + step;
        float prev = enter.Value;
        float Above(float dist)
        {
            var p = local.At(dist);
            return p.Y - t.SampleHeight(p.X, p.Z);
        }
        if (Above(prev) < 0) return null; // starting below the terrain
        for (float d = enter.Value + step; d <= maxT; d += step)
        {
            if (!bb.Contains(local.At(d)) && d > enter.Value + step) { if (Above(d) >= 0) continue; }
            if (Above(d) < 0)
            {
                float lo = prev, hi = d;
                for (int i = 0; i < 12; i++)
                {
                    float mid = (lo + hi) * 0.5f;
                    if (Above(mid) < 0) hi = mid; else lo = mid;
                }
                var lp = local.At(hi);
                float e = t.CellSize;
                var n = Vector3.Normalize(new Vector3(
                    t.SampleHeight(lp.X - e, lp.Z) - t.SampleHeight(lp.X + e, lp.Z), 2 * e,
                    t.SampleHeight(lp.X, lp.Z - e) - t.SampleHeight(lp.X, lp.Z + e)));
                return Finish(t, ray, world, lp, n, -1);
            }
            prev = d;
        }
        return null;
    }

    /// <summary>Intersection with the horizontal plane y = height (used when nothing is hit).</summary>
    public static Vector3? GroundPoint(Ray ray, float height = 0)
    {
        var t = ray.IntersectPlane(Vector3.UnitY, height);
        return t.HasValue ? ray.At(t.Value) : null;
    }
}
