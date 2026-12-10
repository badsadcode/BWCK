using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Blueprints;

/// <summary>What a connecting corridor looks like (the Connect tool's settings use the same fields).</summary>
public sealed class CorridorSpec
{
    public float Width { get; set; } = 3f;
    public float Height { get; set; } = 3f;
    /// <summary>Thickness of the corridor's own walls, floor and ceiling.</summary>
    public float Wall { get; set; } = 0.5f;
    public string WallMaterial { get; set; } = "gen_wall";
    public string FloorMaterial { get; set; } = "gen_floor";
    public string CeilingMaterial { get; set; } = "gen_ceiling";
    /// <summary>Height differences: stairs (true) or a ramp (false).</summary>
    public bool Stairs { get; set; } = true;
    public float StepHeight { get; set; } = 0.25f;
}

/// <summary>
/// One end of a connection: a doorway in a room's wall. <see cref="Point"/> is on the room's inner wall face, at
/// floor level, in the middle of the opening. <see cref="Outward"/> points out of the room through the wall
/// (horizontal; snapped to X or Z). <see cref="WallThickness"/> is how much wall to cut through.
/// </summary>
public readonly record struct Doorway(Vector3 Point, Vector3 Outward, float WallThickness);

/// <summary>
/// Joining separate parts of a level (two generated levels, a level and a hand-built wing...):
/// an axis-aligned corridor between two doorways (with stairs or a ramp when the floors differ), the openings
/// to cut into the rooms' walls, and teleporter pairs. Used by the editor's Connect tool (J); pure geometry,
/// no editor state, so it is unit-tested.
/// </summary>
public static class Connect
{
    /// <summary>Nearest horizontal axis direction (±X or ±Z).</summary>
    public static Vector3 SnapAxis(Vector3 d) =>
        MathF.Abs(d.X) >= MathF.Abs(d.Z) ? new Vector3(MathF.Sign(d.X) is 0 ? 1 : MathF.Sign(d.X), 0, 0) : new Vector3(0, 0, MathF.Sign(d.Z));

    /// <summary>
    /// The corridor's centre line at floor level, from the outside of wall A to the outside of wall B: leaves each
    /// room straight out for a short stub, then at most one corner between. Each point carries its own floor height:
    /// the change of height happens on the longest segment (<paramref name="stairSegment"/>, -1 if level).
    /// </summary>
    public static List<Vector3> Route(Doorway a, Doorway b, float width, out int stairSegment)
    {
        var da = SnapAxis(a.Outward); var db = SnapAxis(b.Outward);
        float stub = width / 2 + 0.5f;
        var s = a.Point + da * a.WallThickness;
        var e = b.Point + db * b.WallThickness;
        var s1 = s + da * stub;
        var e1 = e + db * stub;
        // Corner candidates (y is fixed later); pick the one that doesn't double back.
        var c1 = new Vector3(e1.X, 0, s1.Z);
        var c2 = new Vector3(s1.X, 0, e1.Z);
        float Penalty(Vector3 c)
        {
            float p = 0;
            var first = Flat(c - s1); var last = Flat(e1 - c);
            if (first.LengthSquared() > 1e-4f && Vector3.Dot(Vector3.Normalize(first), da) < -0.5f) p += 2;   // back into room A
            if (last.LengthSquared() > 1e-4f && Vector3.Dot(Vector3.Normalize(last), db) > 0.5f) p += 2;      // away from room B
            return p;
        }
        var corner = Penalty(c2) < Penalty(c1) ? c2 : c1;
        var pts = new List<Vector3> { Flat(s), Flat(s1), corner, Flat(e1), Flat(e) };

        // Drop repeated and collinear points.
        var clean = new List<Vector3>();
        foreach (var p in pts)
        {
            if (clean.Count > 0 && Vector3.Distance(clean[^1], p) < 0.01f) continue;
            if (clean.Count >= 2)
            {
                var d1 = Vector3.Normalize(clean[^1] - clean[^2]); var d2 = Vector3.Normalize(p - clean[^1]);
                if (Vector3.Dot(d1, d2) > 0.999f) clean.RemoveAt(clean.Count - 1);
            }
            clean.Add(p);
        }

        // Heights: A's floor up to the stair segment, B's after it.
        stairSegment = -1;
        if (MathF.Abs(a.Point.Y - b.Point.Y) > 0.01f && clean.Count >= 2)
        {
            float best = -1;
            for (int i = 0; i + 1 < clean.Count; i++)
            {
                float len = Vector3.Distance(clean[i], clean[i + 1]);
                if (len > best) { best = len; stairSegment = i; }
            }
        }
        for (int i = 0; i < clean.Count; i++)
            clean[i] = clean[i] with { Y = stairSegment >= 0 && i > stairSegment ? b.Point.Y : (stairSegment < 0 && i == clean.Count - 1 ? b.Point.Y : a.Point.Y) };
        return clean;
    }

    /// <summary>The corridor: shell brushes (floor, walls, ceiling) along <see cref="Route"/>, plus stairs or a ramp
    /// where the floor height changes. World coordinates. <paramref name="warning"/> says if it came out awkward.</summary>
    public static GroupNode Corridor(Doorway a, Doorway b, CorridorSpec spec, out string? warning)
    {
        warning = null;
        var pts = Route(a, b, spec.Width, out int stair);
        float hw = spec.Width / 2, w = spec.Wall;
        var interiors = new List<Brush>();
        var shells = new List<Brush>();
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var p = pts[i]; var q = pts[i + 1];
            float floor = MathF.Min(p.Y, q.Y), ceil = MathF.Max(p.Y, q.Y) + spec.Height;
            var dir = Vector3.Normalize(Flat(q - p));
            bool alongX = MathF.Abs(dir.X) > 0.5f;
            // Inner joints extend by half the width so corners close; the two ends stop at the room walls.
            float extP = i > 0 ? hw : 0, extQ = i + 2 < pts.Count ? hw : 0;
            var lo = Vector3.Min(p, q); var hi = Vector3.Max(p, q);
            bool pIsLow = alongX ? p.X <= q.X : p.Z <= q.Z;
            float extLo = pIsLow ? extP : extQ, extHi = pIsLow ? extQ : extP;
            var min = alongX ? new Vector3(lo.X - extLo, floor, lo.Z - hw) : new Vector3(lo.X - hw, floor, lo.Z - extLo);
            var max = alongX ? new Vector3(hi.X + extHi, ceil, hi.Z + hw) : new Vector3(hi.X + hw, ceil, hi.Z + extHi);
            // Shell = interior grown by the wall thickness: sideways, up, down, and along the leg at inner joints
            // (so the outer corner closes) but not at the two open ends, which butt against the rooms' walls.
            var smin = min - new Vector3(alongX ? 0 : w, w, alongX ? w : 0);
            var smax = max + new Vector3(alongX ? 0 : w, w, alongX ? w : 0);
            if (extLo > 0) { if (alongX) smin.X -= w; else smin.Z -= w; }
            if (extHi > 0) { if (alongX) smax.X += w; else smax.Z += w; }
            shells.Add(BrushPrimitives.Box(V(smin), V(smax), spec.WallMaterial));
            // The interior; at the corridor's two ends it also punches through the end (into the room's doorway).
            var imin = min; var imax = max;
            if (i == 0) Extend(ref imin, ref imax, -dir, w + 0.1f);
            if (i + 2 == pts.Count) Extend(ref imin, ref imax, dir, w + 0.1f);
            interiors.Add(BrushPrimitives.Box(V(imin), V(imax), spec.WallMaterial));
        }
        var pieces = shells;
        foreach (var cut in interiors) pieces = pieces.SelectMany(s => Csg.Subtract(s, cut)).ToList();

        var group = new GroupNode { Name = "Corridor" };
        int n = 1;
        foreach (var piece in pieces.Where(x => x.IsValid))
        {
            Paint(piece, spec);
            group.AddChild(Node(piece, $"Corridor {n++}"));
        }

        if (stair >= 0)
        {
            var p = pts[stair]; var q = pts[stair + 1];
            bool rising = q.Y > p.Y;
            var low = rising ? p : q; var high = rising ? q : p;
            var f = Vector3.Normalize(Flat(high - low));
            float len = Vector3.Distance(Flat(high), Flat(low)), rise = MathF.Abs(q.Y - p.Y);
            if (rise > len) warning = $"Steep: {rise:0.#} m up over {len:0.#} m. Move the doorways further apart.";
            // Local frame: +Z rises along the segment, +X to its right, origin at the low end's floor.
            var right = Vector3.Cross(Vector3.UnitY, f);
            var frame = new Matrix4x4(right.X, right.Y, right.Z, 0, 0, 1, 0, 0, f.X, f.Y, f.Z, 0, low.X, low.Y, low.Z, 1);
            var parts = spec.Stairs
                ? BrushPrimitives.Stairs(new Vector3d(-hw, 0, 0), new Vector3d(hw, rise, len), spec.StepHeight, spec.FloorMaterial)
                : new List<Brush> { BrushPrimitives.Wedge(new Vector3d(-hw, 0, 0), new Vector3d(hw, rise, len), spec.FloorMaterial) };
            int k = 1;
            foreach (var part in parts)
            {
                part.Transform(frame);
                Paint(part, spec);
                group.AddChild(Node(part, spec.Stairs ? $"Step {k++}" : "Ramp"));
            }
        }
        return group;
    }

    /// <summary>The opening to cut into a room's wall for a doorway (world box).</summary>
    public static (Vector3 Min, Vector3 Max) DoorBox(Doorway d, CorridorSpec spec)
    {
        var o = SnapAxis(d.Outward);
        var side = new Vector3(MathF.Abs(o.Z), 0, MathF.Abs(o.X)) * (spec.Width / 2);
        var a = d.Point - o * 0.05f - side;
        var b = d.Point + o * (d.WallThickness + 0.05f) + side + new Vector3(0, spec.Height, 0);
        return (Vector3.Min(a, b), Vector3.Max(a, b));
    }

    /// <summary>Cuts a world-space box out of a brush node. Null if they don't touch, else the remaining pieces in
    /// the node's local space (empty if the whole brush is inside the box).</summary>
    public static List<Brush>? Carve(BrushNode node, Vector3 min, Vector3 max)
    {
        var wb = node.WorldBounds();
        if (wb.Max.X <= min.X || wb.Min.X >= max.X || wb.Max.Y <= min.Y || wb.Min.Y >= max.Y || wb.Max.Z <= min.Z || wb.Min.Z >= max.Z) return null;
        var world = node.WorldMatrix;
        var brush = node.Brush.Clone();
        brush.Transform(world);
        var cutter = BrushPrimitives.Box(V(min), V(max), node.Brush.Faces.FirstOrDefault()?.Material ?? MaterialDef.DefaultName);
        if (Csg.Intersect(brush, cutter) == null) return null;
        Matrix4x4.Invert(world, out var inv);
        var pieces = Csg.Subtract(brush, cutter).Where(p => p.IsValid).ToList();
        foreach (var p in pieces) p.Transform(inv);
        return pieces;
    }

    /// <summary>A teleporter (trigger volume at <paramref name="from"/>) and its destination (at <paramref name="to"/>,
    /// facing <paramref name="yaw"/>), linked by <c>target</c> / <c>targetname</c> = <paramref name="link"/>.</summary>
    public static (EntityNode Teleporter, EntityNode Destination) TeleporterPair(Vector3 from, Vector3 to, float yaw, string link)
    {
        var tp = new EntityNode { Name = $"Teleporter {link}", ClassName = "teleporter", Position = from };
        tp.Properties["target"] = link;
        tp.AddChild(new BrushNode
        {
            Name = "Teleporter volume", Role = BrushRole.Trigger,
            Brush = BrushPrimitives.Box(new Vector3d(-0.75, 0, -0.75), new Vector3d(0.75, 2, 0.75), "trigger"),
        });
        var dest = new EntityNode { Name = $"Destination {link}", ClassName = "teleport_destination", Position = to, Rotation = new Vector3(0, yaw, 0) };
        dest.Properties["targetname"] = link;
        return (tp, dest);
    }

    // ------------------------------------------------------------------ helpers

    private static void Extend(ref Vector3 min, ref Vector3 max, Vector3 dir, float by)
    {
        if (dir.X > 0.5f) max.X += by; else if (dir.X < -0.5f) min.X -= by;
        if (dir.Z > 0.5f) max.Z += by; else if (dir.Z < -0.5f) min.Z -= by;
    }

    /// <summary>Floor material on faces looking up, ceiling material on faces looking down, wall material on the rest.</summary>
    private static void Paint(Brush b, CorridorSpec spec)
    {
        foreach (var f in b.Faces)
            f.Material = f.Plane.Normal.Y > 0.5 ? spec.FloorMaterial : f.Plane.Normal.Y < -0.5 ? spec.CeilingMaterial : spec.WallMaterial;
    }

    /// <summary>A brush node with its origin at the brush's bottom centre (nice gizmo pivot).</summary>
    private static BrushNode Node(Brush worldBrush, string name)
    {
        var bb = worldBrush.LocalBounds();
        var origin = new Vector3(bb.Center.X, bb.Min.Y, bb.Center.Z);
        var b = worldBrush.Clone();
        b.Translate(-Vector3d.From(origin));
        return new BrushNode { Name = name, Brush = b, Position = origin };
    }

    private static Vector3 Flat(Vector3 v) => v with { Y = 0 };
    private static Vector3d V(Vector3 v) => Vector3d.From(v);
}
