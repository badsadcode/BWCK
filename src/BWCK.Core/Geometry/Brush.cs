using System.Numerics;
using System.Text.Json.Serialization;

namespace BWCK.Core.Geometry;

/// <summary>How a face's texture coordinates are generated.</summary>
public enum UvMapping
{
    /// <summary>Project along the dominant world axis (Quake/Hammer style). Faces sharing an axis line up seamlessly.</summary>
    WorldAligned,
    /// <summary>Project onto the face plane itself (good for slopes and rotated brushes).</summary>
    FaceAligned,
}

/// <summary>Texture placement for one brush face. All lengths are in meters.</summary>
public sealed class UvParams
{
    public UvMapping Mapping { get; set; } = UvMapping.WorldAligned;
    /// <summary>World size (meters) of one texture repeat along U and V. 1 = texture repeats every meter.</summary>
    public float ScaleU { get; set; } = 1f;
    public float ScaleV { get; set; } = 1f;
    /// <summary>Offset in texture repeats (0..1 wraps).</summary>
    public float OffsetU { get; set; }
    public float OffsetV { get; set; }
    /// <summary>Rotation in degrees.</summary>
    public float Rotation { get; set; }
    /// <summary>Shear in degrees (applied after rotation): U leans along V, V leans along U. 0 = none.</summary>
    public float ShearU { get; set; }
    public float ShearV { get; set; }

    public UvParams Clone() => (UvParams)MemberwiseClone();
}

/// <summary>One bounding plane of a convex brush, plus its surface (material + UVs).</summary>
public sealed class BrushFace
{
    public Plane3d Plane { get; set; }
    public string Material { get; set; } = Model.MaterialDef.DefaultName;
    public UvParams Uv { get; set; } = new();

    public BrushFace() { }
    public BrushFace(Plane3d plane, string material) { Plane = plane; Material = material; }

    public BrushFace Clone() => new() { Plane = Plane, Material = Material, Uv = Uv.Clone() };
}

/// <summary>
/// A convex polyhedron defined as the intersection of half-spaces (one per face), exactly like Quake/TrenchBroom brushes.
/// Geometry lives in the owning node's LOCAL space. Face polygons are derived on demand and cached.
/// </summary>
public sealed class Brush
{
    private List<BrushFace> _faces = new();
    private List<List<Vector3d>>? _polygons;

    public List<BrushFace> Faces
    {
        get => _faces;
        set { _faces = value; Invalidate(); }
    }

    public Brush() { }
    public Brush(IEnumerable<BrushFace> faces) { _faces = faces.ToList(); }

    /// <summary>Call after changing any face plane directly.</summary>
    public void Invalidate() => _polygons = null;

    /// <summary>
    /// Polygon (CCW seen from outside) for each face, same index as <see cref="Faces"/>.
    /// Redundant faces get an empty polygon.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<List<Vector3d>> Polygons => _polygons ??= BuildPolygons();

    /// <summary>A brush is valid when it encloses a volume (at least 4 faces with real polygons).</summary>
    [JsonIgnore]
    public bool IsValid => Polygons.Count(p => p.Count >= 3) >= 4;

    private List<List<Vector3d>> BuildPolygons()
    {
        var result = new List<List<Vector3d>>(_faces.Count);
        for (int i = 0; i < _faces.Count; i++)
        {
            var poly = Polygon.BaseWinding(_faces[i].Plane);
            for (int j = 0; j < _faces.Count && poly.Count > 0; j++)
            {
                if (i == j) continue;
                // Identical planes: the earlier face wins so we don't emit duplicate polygons.
                if (_faces[j].Plane.ApproxEquals(_faces[i].Plane))
                {
                    if (j < i) poly.Clear();
                    continue;
                }
                poly = Polygon.ClipBehind(poly, _faces[j].Plane);
            }
            poly = Polygon.Weld(poly);
            if (poly.Count < 3 || Polygon.Area(poly, _faces[i].Plane.Normal) < 1e-8) poly.Clear();
            result.Add(poly);
        }
        return result;
    }

    /// <summary>Unique vertices of the brush.</summary>
    public List<Vector3d> Vertices()
    {
        var verts = new List<Vector3d>();
        foreach (var poly in Polygons)
            foreach (var p in poly)
                if (!verts.Any(v => v.ApproxEquals(p, 1e-4))) verts.Add(p);
        return verts;
    }

    /// <summary>Unique edges (pairs of vertices) for wireframe drawing.</summary>
    public List<(Vector3d A, Vector3d B)> Edges()
    {
        var edges = new List<(Vector3d, Vector3d)>();
        foreach (var poly in Polygons)
        {
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                bool dup = edges.Any(e => (e.Item1.ApproxEquals(a, 1e-4) && e.Item2.ApproxEquals(b, 1e-4)) ||
                                          (e.Item1.ApproxEquals(b, 1e-4) && e.Item2.ApproxEquals(a, 1e-4)));
                if (!dup) edges.Add((a, b));
            }
        }
        return edges;
    }

    public Bounds LocalBounds()
    {
        var b = Bounds.Empty;
        foreach (var poly in Polygons)
            foreach (var p in poly) b.Encapsulate(p.ToVector3());
        return b;
    }

    /// <summary>True if point is inside (or on) every half-space.</summary>
    public bool Contains(Vector3d p, double eps = 1e-5) => _faces.All(f => f.Plane.SignedDistance(p) <= eps);

    /// <summary>Drops faces whose polygon is empty (planes that don't touch the solid).</summary>
    public void RemoveRedundantFaces()
    {
        var polys = Polygons;
        var keep = new List<BrushFace>();
        for (int i = 0; i < _faces.Count; i++) if (polys[i].Count >= 3) keep.Add(_faces[i]);
        _faces = keep;
        Invalidate();
    }

    /// <summary>Applies an affine transform to all planes (in place).</summary>
    public void Transform(in Matrix4x4 m)
    {
        foreach (var f in _faces) f.Plane = f.Plane.Transformed(m);
        Invalidate();
    }

    public void Translate(Vector3d offset)
    {
        foreach (var f in _faces) f.Plane = f.Plane.Translated(offset);
        Invalidate();
    }

    /// <summary>Moves a single face along its normal (push/pull). Returns false and reverts if the brush becomes invalid.</summary>
    public bool MoveFace(int faceIndex, double distance)
    {
        var old = _faces[faceIndex].Plane;
        _faces[faceIndex].Plane = new Plane3d(old.Normal, old.Distance + distance);
        Invalidate();
        if (IsValid && Polygons[faceIndex].Count >= 3) return true;
        _faces[faceIndex].Plane = old;
        Invalidate();
        return false;
    }

    public Brush Clone() => new(_faces.Select(f => f.Clone()));

    /// <summary>Ray intersection in local space. Returns (distance, faceIndex) or null.</summary>
    public (double Distance, int Face)? Raycast(Vector3d origin, Vector3d dir)
    {
        // Convex: entry point is max of entering-plane distances, exit is min of exiting.
        double tEnter = double.NegativeInfinity, tExit = double.PositiveInfinity;
        int enterFace = -1;
        for (int i = 0; i < _faces.Count; i++)
        {
            var pl = _faces[i].Plane;
            var denom = Vector3d.Dot(pl.Normal, dir);
            var dist = pl.SignedDistance(origin);
            if (Math.Abs(denom) < 1e-12)
            {
                if (dist > 0) return null;
                continue;
            }
            var t = -dist / denom;
            if (denom < 0) { if (t > tEnter) { tEnter = t; enterFace = i; } }
            else if (t < tExit) tExit = t;
            if (tEnter > tExit) return null;
        }
        if (enterFace < 0 || tEnter < 0) return null;
        return (tEnter, enterFace);
    }
}
