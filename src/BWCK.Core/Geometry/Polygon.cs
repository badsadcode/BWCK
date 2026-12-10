namespace BWCK.Core.Geometry;

/// <summary>Convex polygon helpers used by the brush/CSG code.</summary>
public static class Polygon
{
    public const double Epsilon = 1e-5;

    /// <summary>
    /// A huge quad lying on <paramref name="plane"/>, wound counter-clockwise when viewed from the front
    /// (i.e. looking against the plane normal). Used as the seed polygon for brush face construction.
    /// </summary>
    public static List<Vector3d> BaseWinding(Plane3d plane, double halfSize = 1e6)
    {
        var (u, v) = plane.Tangents();
        var c = plane.PointOnPlane;
        u *= halfSize; v *= halfSize;
        return new List<Vector3d> { c - u - v, c + u - v, c + u + v, c - u + v };
    }

    /// <summary>
    /// Clips a convex polygon, keeping the part BEHIND the plane (signed distance &lt;= 0).
    /// Returns an empty list if nothing remains.
    /// </summary>
    public static List<Vector3d> ClipBehind(IReadOnlyList<Vector3d> poly, Plane3d plane, double eps = Epsilon)
    {
        var result = new List<Vector3d>(poly.Count + 2);
        if (poly.Count == 0) return result;
        var dists = new double[poly.Count];
        int front = 0, back = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            dists[i] = plane.SignedDistance(poly[i]);
            if (dists[i] > eps) front++;
            else if (dists[i] < -eps) back++;
        }
        if (front == 0) return new List<Vector3d>(poly); // entirely behind / on plane
        if (back == 0) return result;                     // entirely in front

        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            var da = dists[i];
            var db = dists[(i + 1) % poly.Count];
            bool aIn = da <= eps;
            bool bIn = db <= eps;
            if (aIn) result.Add(a);
            if ((da > eps && db < -eps) || (da < -eps && db > eps))
            {
                var t = da / (da - db);
                result.Add(Vector3d.Lerp(a, b, t));
            }
            _ = bIn;
        }
        return result;
    }

    /// <summary>Removes consecutive (and wrap-around) duplicate vertices.</summary>
    public static List<Vector3d> Weld(List<Vector3d> poly, double eps = 1e-4)
    {
        var result = new List<Vector3d>(poly.Count);
        foreach (var p in poly)
            if (result.Count == 0 || !result[^1].ApproxEquals(p, eps)) result.Add(p);
        while (result.Count > 1 && result[0].ApproxEquals(result[^1], eps)) result.RemoveAt(result.Count - 1);
        return result;
    }

    public static double Area(IReadOnlyList<Vector3d> poly, Vector3d normal)
    {
        var sum = Vector3d.Zero;
        for (int i = 0; i < poly.Count; i++) sum += Vector3d.Cross(poly[i], poly[(i + 1) % poly.Count]);
        return Vector3d.Dot(sum, normal) * 0.5;
    }

    public static Vector3d Center(IReadOnlyList<Vector3d> poly)
    {
        var c = Vector3d.Zero;
        foreach (var p in poly) c += p;
        return poly.Count > 0 ? c / poly.Count : c;
    }
}
