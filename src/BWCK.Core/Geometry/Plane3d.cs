using System.Numerics;

namespace BWCK.Core.Geometry;

/// <summary>
/// Plane in Hessian normal form: Dot(Normal, p) == Distance for points on the plane.
/// For brushes, the normal points OUT of the solid.
/// </summary>
public readonly struct Plane3d : IEquatable<Plane3d>
{
    public readonly Vector3d Normal;
    public readonly double Distance;

    public Plane3d(Vector3d normal, double distance)
    {
        Normal = normal;
        Distance = distance;
    }

    public static Plane3d FromPointNormal(Vector3d point, Vector3d normal)
    {
        var n = normal.Normalized();
        return new Plane3d(n, Vector3d.Dot(n, point));
    }

    /// <summary>Plane through three points; normal follows the right-hand rule (a→b→c counter-clockwise seen from the front).</summary>
    public static Plane3d FromPoints(Vector3d a, Vector3d b, Vector3d c)
    {
        var n = Vector3d.Cross(b - a, c - a).Normalized();
        return new Plane3d(n, Vector3d.Dot(n, a));
    }

    /// <summary>Signed distance; positive in front (outside the brush).</summary>
    public double SignedDistance(Vector3d p) => Vector3d.Dot(Normal, p) - Distance;

    public Vector3d PointOnPlane => Normal * Distance;

    public Plane3d Flipped() => new(-Normal, -Distance);

    public Plane3d Translated(Vector3d offset) => new(Normal, Distance + Vector3d.Dot(Normal, offset));

    /// <summary>Transforms the plane by an affine matrix (handles non-uniform scale).</summary>
    public Plane3d Transformed(in Matrix4x4 m)
    {
        // Build two tangent vectors, transform three points, rebuild. Robust for any invertible affine matrix
        // and keeps orientation correct even when the matrix mirrors (we fix that below).
        var (u, v) = Tangents();
        var p0 = PointOnPlane;
        var a = p0.TransformPoint(m);
        var b = (p0 + u).TransformPoint(m);
        var c = (p0 + v).TransformPoint(m);
        var plane = FromPoints(a, b, c);
        // Ensure the normal still points to the transformed "outside": test with a point in front.
        var front = (p0 + Normal).TransformPoint(m);
        return plane.SignedDistance(front) >= 0 ? plane : plane.Flipped();
    }

    /// <summary>Two orthonormal vectors u, v on the plane with Cross(u, v) == Normal.</summary>
    public (Vector3d U, Vector3d V) Tangents()
    {
        var n = Normal;
        var reference = Math.Abs(n.Y) < 0.9 ? Vector3d.UnitY : Vector3d.UnitZ;
        var u = Vector3d.Cross(reference, n).Normalized();
        var v = Vector3d.Cross(n, u);
        return (u, v);
    }

    /// <summary>Intersection point of three planes, or null if (nearly) parallel.</summary>
    public static Vector3d? Intersect(Plane3d a, Plane3d b, Plane3d c)
    {
        var n1 = a.Normal; var n2 = b.Normal; var n3 = c.Normal;
        var denom = Vector3d.Dot(n1, Vector3d.Cross(n2, n3));
        if (Math.Abs(denom) < 1e-10) return null;
        return (Vector3d.Cross(n2, n3) * a.Distance + Vector3d.Cross(n3, n1) * b.Distance + Vector3d.Cross(n1, n2) * c.Distance) / denom;
    }

    public bool ApproxEquals(Plane3d o, double normalEps = 1e-6, double distEps = 1e-4) =>
        Normal.ApproxEquals(o.Normal, normalEps) && Math.Abs(Distance - o.Distance) <= distEps;

    public bool Equals(Plane3d o) => Normal == o.Normal && Distance == o.Distance;
    public override bool Equals(object? obj) => obj is Plane3d o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(Normal, Distance);
    public override string ToString() => $"Plane(n={Normal}, d={Distance:0.###})";
}
