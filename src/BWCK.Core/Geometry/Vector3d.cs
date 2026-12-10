using System.Numerics;

namespace BWCK.Core.Geometry;

/// <summary>
/// Double precision 3D vector. Brush (CSG) geometry is computed in double precision
/// because plane intersection math in float drifts quickly and produces cracks.
/// Everything that goes to the GPU is converted to <see cref="Vector3"/>.
/// </summary>
public readonly struct Vector3d : IEquatable<Vector3d>
{
    public readonly double X, Y, Z;

    public Vector3d(double x, double y, double z) { X = x; Y = y; Z = z; }

    public static readonly Vector3d Zero = new(0, 0, 0);
    public static readonly Vector3d One = new(1, 1, 1);
    public static readonly Vector3d UnitX = new(1, 0, 0);
    public static readonly Vector3d UnitY = new(0, 1, 0);
    public static readonly Vector3d UnitZ = new(0, 0, 1);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double LengthSquared => X * X + Y * Y + Z * Z;

    public Vector3d Normalized()
    {
        var l = Length;
        return l > 1e-12 ? new Vector3d(X / l, Y / l, Z / l) : Zero;
    }

    public double this[int axis] => axis switch { 0 => X, 1 => Y, _ => Z };

    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vector3d Cross(Vector3d a, Vector3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public static Vector3d Min(Vector3d a, Vector3d b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static Vector3d Max(Vector3d a, Vector3d b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    public static Vector3d Lerp(Vector3d a, Vector3d b, double t) => a + (b - a) * t;

    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3d operator -(Vector3d a) => new(-a.X, -a.Y, -a.Z);
    public static Vector3d operator *(Vector3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3d operator *(double s, Vector3d a) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3d operator *(Vector3d a, Vector3d b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
    public static Vector3d operator /(Vector3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    /// <summary>Transforms a point (w = 1) by a System.Numerics matrix (row-vector convention).</summary>
    public Vector3d TransformPoint(in Matrix4x4 m) => new(
        X * m.M11 + Y * m.M21 + Z * m.M31 + m.M41,
        X * m.M12 + Y * m.M22 + Z * m.M32 + m.M42,
        X * m.M13 + Y * m.M23 + Z * m.M33 + m.M43);

    /// <summary>Transforms a direction (w = 0).</summary>
    public Vector3d TransformDirection(in Matrix4x4 m) => new(
        X * m.M11 + Y * m.M21 + Z * m.M31,
        X * m.M12 + Y * m.M22 + Z * m.M32,
        X * m.M13 + Y * m.M23 + Z * m.M33);

    public bool ApproxEquals(Vector3d o, double eps = 1e-6) =>
        Math.Abs(X - o.X) <= eps && Math.Abs(Y - o.Y) <= eps && Math.Abs(Z - o.Z) <= eps;

    /// <summary>Rounds every component to the nearest multiple of <paramref name="step"/>.</summary>
    public Vector3d Snap(double step) => step <= 0 ? this :
        new(Math.Round(X / step) * step, Math.Round(Y / step) * step, Math.Round(Z / step) * step);

    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
    public static Vector3d From(Vector3 v) => new(v.X, v.Y, v.Z);

    public bool Equals(Vector3d o) => X == o.X && Y == o.Y && Z == o.Z;
    public override bool Equals(object? obj) => obj is Vector3d o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public static bool operator ==(Vector3d a, Vector3d b) => a.Equals(b);
    public static bool operator !=(Vector3d a, Vector3d b) => !a.Equals(b);
    public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
}
