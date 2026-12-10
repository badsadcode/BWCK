using System.Numerics;
using BWCK.Core.Geometry;

namespace BWCK.Core.Physics;

/// <summary>
/// Static triangle soup with a uniform-grid broadphase. Good enough for the editor's walk/drive preview —
/// this is NOT meant to mimic any particular engine's physics.
/// </summary>
public sealed class CollisionWorld
{
    public readonly struct Triangle
    {
        public readonly Vector3 A, B, C, Normal;
        public Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            A = a; B = b; C = c;
            var n = Vector3.Cross(b - a, c - a);
            Normal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
        }
    }

    private readonly List<Triangle> _tris = new();
    private readonly Dictionary<(int, int, int), List<int>> _grid = new();
    private readonly float _cell;
    private readonly HashSet<int> _queryScratch = new();

    public CollisionWorld(float cellSize = 4f) { _cell = cellSize; }

    public int TriangleCount => _tris.Count;
    public Bounds Bounds { get; private set; } = Bounds.Empty;

    public void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        var t = new Triangle(a, b, c);
        if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-12f) return; // degenerate
        int index = _tris.Count;
        _tris.Add(t);
        var tb = Bounds.Empty;
        tb.Encapsulate(a); tb.Encapsulate(b); tb.Encapsulate(c);
        var bb = Bounds; bb.Encapsulate(tb); Bounds = bb;
        var (x0, y0, z0) = CellOf(tb.Min);
        var (x1, y1, z1) = CellOf(tb.Max);
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        for (int z = z0; z <= z1; z++)
        {
            if (!_grid.TryGetValue((x, y, z), out var list)) _grid[(x, y, z)] = list = new List<int>();
            list.Add(index);
        }
    }

    private (int, int, int) CellOf(Vector3 p) =>
        ((int)MathF.Floor(p.X / _cell), (int)MathF.Floor(p.Y / _cell), (int)MathF.Floor(p.Z / _cell));

    /// <summary>Triangles whose cells overlap the box.</summary>
    public IEnumerable<Triangle> Query(Bounds box)
    {
        _queryScratch.Clear();
        var (x0, y0, z0) = CellOf(box.Min);
        var (x1, y1, z1) = CellOf(box.Max);
        var result = new List<Triangle>();
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        for (int z = z0; z <= z1; z++)
            if (_grid.TryGetValue((x, y, z), out var list))
                foreach (var i in list)
                    if (_queryScratch.Add(i)) result.Add(_tris[i]);
        return result;
    }

    /// <summary>Raycast against all triangles (grid-marched in coarse steps). Returns distance and normal.</summary>
    public (float Distance, Vector3 Normal)? Raycast(Ray ray, float maxDistance)
    {
        // March the ray through the grid in segments of one cell; test triangles of each segment's box.
        float best = float.MaxValue; Vector3 bestN = default;
        float step = _cell;
        for (float t0 = 0; t0 < maxDistance; t0 += step)
        {
            float t1 = MathF.Min(maxDistance, t0 + step);
            var seg = Bounds.Empty;
            seg.Encapsulate(ray.At(t0)); seg.Encapsulate(ray.At(t1));
            foreach (var tri in Query(seg.Expanded(0.01f)))
            {
                var hit = ray.IntersectTriangle(tri.A, tri.B, tri.C);
                if (hit.HasValue && hit.Value < best && hit.Value <= maxDistance)
                {
                    best = hit.Value;
                    bestN = Vector3.Dot(tri.Normal, ray.Direction) > 0 ? -tri.Normal : tri.Normal;
                }
            }
            if (best <= t1) break; // nothing nearer can appear in later segments
        }
        return best < float.MaxValue ? (best, bestN) : null;
    }

    /// <summary>
    /// Pushes a sphere out of all overlapping triangles. Returns the corrected center and the
    /// most "upward" contact normal (to detect standing on ground).
    /// </summary>
    public Vector3 ResolveSphere(Vector3 center, float radius, out Vector3 groundNormal, out bool hitAnything, int iterations = 4)
    {
        groundNormal = Vector3.Zero;
        hitAnything = false;
        for (int it = 0; it < iterations; it++)
        {
            bool moved = false;
            var box = new Bounds(center - new Vector3(radius), center + new Vector3(radius));
            foreach (var tri in Query(box))
            {
                var closest = ClosestPointOnTriangle(center, tri.A, tri.B, tri.C);
                var d = center - closest;
                float dist2 = d.LengthSquared();
                if (dist2 >= radius * radius) continue;
                float dist = MathF.Sqrt(dist2);
                Vector3 n = dist > 1e-6f ? d / dist : tri.Normal;
                center += n * (radius - dist + 1e-4f);
                if (n.Y > groundNormal.Y) groundNormal = n;
                hitAnything = true;
                moved = true;
            }
            if (!moved) break;
        }
        return center;
    }

    /// <summary>Real-Time Collision Detection (Ericson) closest point on triangle.</summary>
    public static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        float denom = 1f / (va + vb + vc);
        float v = vb * denom, w = vc * denom;
        return a + ab * v + ac * w;
    }
}
