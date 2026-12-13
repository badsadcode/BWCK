namespace BWCK.Core.Geometry;

/// <summary>
/// Constructive solid geometry on convex brushes. Every operation returns brand new brushes
/// (inputs are never modified) so callers can wrap them in undo transactions easily.
/// All brushes passed to one call must be in the SAME coordinate space (usually world space).
/// </summary>
public static class Csg
{
    /// <summary>Splits a brush by a plane. Either side can be null if the brush lies entirely on the other side.
    /// The new cap faces get <paramref name="material"/> and a copy of <paramref name="uv"/> (default mapping if null).</summary>
    public static (Brush? Front, Brush? Back) Split(Brush brush, Plane3d plane, string material, UvParams? uv = null)
    {
        var front = brush.Clone();
        front.Faces.Add(new BrushFace(plane.Flipped(), material) { Uv = uv?.Clone() ?? new UvParams() });
        front.Invalidate();

        var back = brush.Clone();
        back.Faces.Add(new BrushFace(plane, material) { Uv = uv?.Clone() ?? new UvParams() });
        back.Invalidate();

        return (Finish(front), Finish(back));
    }

    /// <summary>
    /// Returns the pieces of <paramref name="a"/> that are outside <paramref name="b"/> (a − b).
    /// If they don't overlap, returns a single clone of <paramref name="a"/>.
    /// Surfaces of the faces created by the cut (the walls of the hole):
    /// <list type="bullet">
    ///   <item>a textured cutter face wins: its material and UVs are copied (texture the cutter with pool tiles,
    ///   get a tiled pool);</item>
    ///   <item>a cutter face with the default material (an untextured cutter) inherits the main surface of
    ///   <paramref name="a"/>, i.e. the material covering the most area, with the UVs of its biggest face
    ///   (a quick carve into a grass block gives grass walls, not dev grid).</item>
    /// </list>
    /// </summary>
    public static List<Brush> Subtract(Brush a, Brush b)
    {
        if (Intersect(a, b) == null) return new List<Brush> { a.Clone() };

        var inherited = MainSurface(a);
        var result = new List<Brush>();
        Brush? remaining = a.Clone();
        foreach (var face in b.Faces)
        {
            if (remaining == null) break;
            var surface = face.Material == Model.MaterialDef.DefaultName && inherited != null ? inherited : face;
            var (front, back) = Split(remaining, face.Plane, surface.Material, surface.Uv);
            if (front != null) result.Add(front);
            remaining = back;
        }
        // Whatever remains is inside b and is discarded.
        return result;
    }

    /// <summary>The face whose material covers the most area of the brush (the largest such face, for its UVs).
    /// Null if the brush has no face with area.</summary>
    public static BrushFace? MainSurface(Brush brush)
    {
        var areas = new Dictionary<string, double>();
        BrushFace? biggest = null; double biggestArea = 0;
        var faces = brush.Faces; var polys = brush.Polygons;
        for (int i = 0; i < faces.Count && i < polys.Count; i++)
        {
            if (polys[i].Count < 3) continue;
            double area = Polygon.Area(polys[i], faces[i].Plane.Normal);
            areas[faces[i].Material] = areas.GetValueOrDefault(faces[i].Material) + area;
        }
        if (areas.Count == 0) return null;
        var main = areas.MaxBy(kv => kv.Value).Key;
        for (int i = 0; i < faces.Count && i < polys.Count; i++)
        {
            if (polys[i].Count < 3 || faces[i].Material != main) continue;
            double area = Polygon.Area(polys[i], faces[i].Plane.Normal);
            if (biggest == null || area > biggestArea) { biggest = faces[i]; biggestArea = area; }
        }
        return biggest;
    }

    /// <summary>The overlapping volume of two brushes, or null if they don't overlap.</summary>
    public static Brush? Intersect(Brush a, Brush b)
    {
        var r = new Brush(a.Faces.Select(f => f.Clone()).Concat(b.Faces.Select(f => f.Clone())));
        return Finish(r);
    }

    /// <summary>Convex hull of all vertices of the given brushes ("merge" in TrenchBroom terms).</summary>
    public static Brush? Merge(IEnumerable<Brush> brushes, string material)
    {
        var points = brushes.SelectMany(b => b.Vertices()).ToList();
        var hull = HullFromPoints(points, material);
        if (hull == null) return null;
        // Try to inherit materials from source faces with matching planes.
        var sources = brushes.SelectMany(b => b.Faces).ToList();
        foreach (var f in hull.Faces)
        {
            var match = sources.FirstOrDefault(s => s.Plane.ApproxEquals(f.Plane, 1e-4, 1e-3));
            if (match != null) { f.Material = match.Material; f.Uv = match.Uv.Clone(); }
        }
        return hull;
    }

    /// <summary>
    /// Turns a solid brush into walls of the given thickness (the interior becomes empty space).
    /// Implemented as outer − inner, where inner has every plane pushed inward.
    /// </summary>
    public static List<Brush> Hollow(Brush brush, double thickness)
    {
        var inner = new Brush(brush.Faces.Select(f =>
        {
            var c = f.Clone();
            c.Plane = new Plane3d(f.Plane.Normal, f.Plane.Distance - thickness);
            return c;
        }));
        if (!inner.IsValid) return new List<Brush> { brush.Clone() }; // too thin to hollow
        return Subtract(brush, inner);
    }

    /// <summary>
    /// Builds a convex brush from a point cloud. Brute force O(n³·n) with early rejection; fine for the
    /// few hundred points an editor operation produces.
    /// </summary>
    public static Brush? HullFromPoints(IReadOnlyList<Vector3d> input, string material)
    {
        var pts = new List<Vector3d>();
        foreach (var p in input)
            if (!pts.Any(q => q.ApproxEquals(p, 1e-4))) pts.Add(p);
        if (pts.Count < 4) return null;

        var center = Polygon.Center(pts);
        var planes = new List<Plane3d>();
        const double eps = 1e-4;
        for (int i = 0; i < pts.Count; i++)
        for (int j = i + 1; j < pts.Count; j++)
        for (int k = j + 1; k < pts.Count; k++)
        {
            var n = Vector3d.Cross(pts[j] - pts[i], pts[k] - pts[i]);
            if (n.LengthSquared < 1e-12) continue;
            var plane = Plane3d.FromPointNormal(pts[i], n);
            if (plane.SignedDistance(center) > 0) plane = plane.Flipped();
            if (planes.Any(p => p.ApproxEquals(plane, 1e-5, 1e-4))) continue;

            bool ok = true;
            foreach (var p in pts)
                if (plane.SignedDistance(p) > eps) { ok = false; break; }
            if (ok) planes.Add(plane);
        }
        var brush = new Brush(planes.Select(p => new BrushFace(p, material)));
        return Finish(brush);
    }

    private static Brush? Finish(Brush b)
    {
        if (!b.IsValid) return null;
        b.RemoveRedundantFaces();
        return b.IsValid ? b : null;
    }
}
