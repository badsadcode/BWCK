using System.Numerics;

namespace BWCK.Core.Geometry;

/// <summary>Axis-aligned bounding box (float). <see cref="Empty"/> is an inverted box that grows with Encapsulate.</summary>
public struct Bounds
{
    public Vector3 Min;
    public Vector3 Max;

    public Bounds(Vector3 min, Vector3 max) { Min = min; Max = max; }

    public static Bounds Empty => new(new Vector3(float.MaxValue), new Vector3(float.MinValue));

    public readonly bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;
    public readonly Vector3 Center => (Min + Max) * 0.5f;
    public readonly Vector3 Size => IsEmpty ? Vector3.Zero : Max - Min;

    public void Encapsulate(Vector3 p)
    {
        Min = Vector3.Min(Min, p);
        Max = Vector3.Max(Max, p);
    }

    public void Encapsulate(Bounds b)
    {
        if (b.IsEmpty) return;
        Encapsulate(b.Min);
        Encapsulate(b.Max);
    }

    public readonly bool Intersects(Bounds o, float eps = 0) =>
        Min.X <= o.Max.X + eps && Max.X >= o.Min.X - eps &&
        Min.Y <= o.Max.Y + eps && Max.Y >= o.Min.Y - eps &&
        Min.Z <= o.Max.Z + eps && Max.Z >= o.Min.Z - eps;

    public readonly bool Contains(Vector3 p) =>
        p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    public readonly Bounds Expanded(float amount) => new(Min - new Vector3(amount), Max + new Vector3(amount));

    /// <summary>Bounds of this box after transformation (the 8 corners are transformed).</summary>
    public readonly Bounds Transformed(in Matrix4x4 m)
    {
        if (IsEmpty) return this;
        var r = Empty;
        for (int i = 0; i < 8; i++)
        {
            var c = new Vector3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
            r.Encapsulate(Vector3.Transform(c, m));
        }
        return r;
    }

    /// <summary>Ray/box slab test. Returns entry distance or null.</summary>
    public readonly float? Raycast(Ray ray)
    {
        float tmin = 0, tmax = float.MaxValue;
        for (int a = 0; a < 3; a++)
        {
            float o = a == 0 ? ray.Origin.X : a == 1 ? ray.Origin.Y : ray.Origin.Z;
            float d = a == 0 ? ray.Direction.X : a == 1 ? ray.Direction.Y : ray.Direction.Z;
            float mn = a == 0 ? Min.X : a == 1 ? Min.Y : Min.Z;
            float mx = a == 0 ? Max.X : a == 1 ? Max.Y : Max.Z;
            if (MathF.Abs(d) < 1e-9f)
            {
                if (o < mn || o > mx) return null;
                continue;
            }
            float t1 = (mn - o) / d, t2 = (mx - o) / d;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tmin = MathF.Max(tmin, t1);
            tmax = MathF.Min(tmax, t2);
            if (tmin > tmax) return null;
        }
        return tmin;
    }
}

/// <summary>A ray with a normalized direction.</summary>
public readonly struct Ray
{
    public readonly Vector3 Origin;
    public readonly Vector3 Direction;

    public Ray(Vector3 origin, Vector3 direction)
    {
        Origin = origin;
        Direction = Vector3.Normalize(direction);
    }

    public Vector3 At(float t) => Origin + Direction * t;

    public Ray Transformed(in Matrix4x4 m) =>
        new(Vector3.Transform(Origin, m), Vector3.TransformNormal(Direction, m));

    /// <summary>Möller–Trumbore. Returns distance along the ray, or null. Double-sided.</summary>
    public float? IntersectTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(Direction, e2);
        var det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) return null;
        var inv = 1f / det;
        var t0 = Origin - a;
        var u = Vector3.Dot(t0, p) * inv;
        if (u < 0 || u > 1) return null;
        var q = Vector3.Cross(t0, e1);
        var v = Vector3.Dot(Direction, q) * inv;
        if (v < 0 || u + v > 1) return null;
        var t = Vector3.Dot(e2, q) * inv;
        return t >= 0 ? t : null;
    }

    /// <summary>Intersection with the plane Dot(n, p) = d.</summary>
    public float? IntersectPlane(Vector3 normal, float d)
    {
        var denom = Vector3.Dot(normal, Direction);
        if (MathF.Abs(denom) < 1e-9f) return null;
        var t = (d - Vector3.Dot(normal, Origin)) / denom;
        return t >= 0 ? t : null;
    }
}
