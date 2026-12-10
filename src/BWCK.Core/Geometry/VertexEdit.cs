namespace BWCK.Core.Geometry;

/// <summary>
/// Vertex editing for convex brushes. Brushes are stored as planes, so editing works on the derived corner
/// points: move (or remove) some of them, then rebuild the brush as the convex hull of the new point set.
/// <para>
/// Rules, so that what the user drags is what they get:
/// <list type="bullet">
///   <item>Every corner must still be a corner afterwards. A move that would push a corner inside the shape
///   (it would silently vanish) is refused. Corners landing exactly on each other are fine: they merge.</item>
///   <item>The result must enclose a volume (no flattening to a plane).</item>
///   <item>Each new face takes material and UVs from the old face it matches best, so texturing survives.</item>
/// </list>
/// Non-planar faces can't exist on a plane brush: dragging one corner of a quad splits it into two triangles,
/// the same as in other brush editors.
/// </para>
/// All positions are in the brush's local space.
/// </summary>
public static class VertexEdit
{
    /// <summary>Tolerance for "this is the same corner" (local units, i.e. meters for unscaled nodes).</summary>
    public const double Epsilon = 1e-3;

    /// <summary>
    /// Moves the corners at <paramref name="selected"/> by <paramref name="delta"/>. Returns the new brush, or null
    /// with <paramref name="error"/> explaining why the move isn't allowed. The input brush isn't changed.
    /// </summary>
    public static Brush? MoveVertices(Brush brush, IReadOnlyCollection<Vector3d> selected, Vector3d delta, out string? error)
    {
        var verts = brush.Vertices();
        var moved = new List<Vector3d>(verts.Count);
        int count = 0;
        foreach (var v in verts)
        {
            bool sel = selected.Any(s => s.ApproxEquals(v, Epsilon));
            if (sel) count++;
            moved.Add(sel ? v + delta : v);
        }
        if (count == 0) { error = "No corners selected"; return null; }
        return Rebuild(brush, verts, moved, requireAll: true, out error);
    }

    /// <summary>
    /// Removes the corners at <paramref name="selected"/> (the brush becomes the hull of the remaining ones),
    /// e.g. delete a top corner of a box to get a sloped wedge. Returns null with an error if too few remain.
    /// </summary>
    public static Brush? RemoveVertices(Brush brush, IReadOnlyCollection<Vector3d> selected, out string? error)
    {
        var verts = brush.Vertices();
        var keep = verts.Where(v => !selected.Any(s => s.ApproxEquals(v, Epsilon))).ToList();
        if (keep.Count == verts.Count) { error = "No corners selected"; return null; }
        if (keep.Count < 4) { error = "A brush needs at least 4 corners"; return null; }
        // Corners that end up inside the hull of the rest are simply dropped too (nothing to keep them there).
        return Rebuild(brush, keep, keep, requireAll: false, out error);
    }

    /// <param name="original">Corner positions before the edit (same index as <paramref name="moved"/>).</param>
    private static Brush? Rebuild(Brush brush, List<Vector3d> original, List<Vector3d> moved, bool requireAll, out string? error)
    {
        var fallbackMaterial = brush.Faces.Count > 0 ? brush.Faces[0].Material : Model.MaterialDef.DefaultName;
        var hull = Csg.HullFromPoints(moved, fallbackMaterial);
        if (hull == null) { error = "That would flatten the brush"; return null; }

        var hullVerts = hull.Vertices();
        if (requireAll && moved.Any(p => !hullVerts.Any(h => h.ApproxEquals(p, Epsilon))))
        {
            error = "A corner would end up inside the brush";
            return null;
        }

        // Material/UV transfer: score each old face by how many of the new face's corners (at their original
        // positions) lay on it, plus how well the normals agree.
        for (int f = 0; f < hull.Faces.Count; f++)
        {
            var poly = hull.Polygons[f];
            var origins = new List<Vector3d>();
            foreach (var p in poly)
                for (int i = 0; i < moved.Count; i++)
                    if (moved[i].ApproxEquals(p, Epsilon)) origins.Add(original[i]);
            BrushFace? best = null;
            double bestScore = double.NegativeInfinity;
            for (int o = 0; o < brush.Faces.Count; o++)
            {
                if (brush.Polygons[o].Count < 3) continue;
                var old = brush.Faces[o];
                int onPlane = origins.Count(p => Math.Abs(old.Plane.SignedDistance(p)) < Epsilon);
                // Tiny bias toward upward-facing old faces: on a tie (a box edge pulled down to a ramp matches the
                // top and the side equally) the ramp keeps the top's material, which is what people expect.
                double score = onPlane + Vector3d.Dot(old.Plane.Normal, hull.Faces[f].Plane.Normal) + 1e-3 * old.Plane.Normal.Y;
                if (score > bestScore) { bestScore = score; best = old; }
            }
            if (best != null)
            {
                hull.Faces[f].Material = best.Material;
                hull.Faces[f].Uv = best.Uv.Clone();
            }
        }
        error = null;
        return hull;
    }
}
