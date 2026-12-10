namespace BWCK.Core.Geometry;

/// <summary>Shapes the brush tool can create.</summary>
public enum BrushShape
{
    Box,
    Cylinder,
    Cone,
    Wedge,
    Sphere,
    Stairs,
    Arch,
}

/// <summary>Factory for primitive brushes. All shapes fill the given box (min..max) in local space.</summary>
public static class BrushPrimitives
{
    public static Brush Box(Vector3d min, Vector3d max, string material)
    {
        var faces = new List<BrushFace>
        {
            new(new Plane3d(Vector3d.UnitX, max.X), material),
            new(new Plane3d(-Vector3d.UnitX, -min.X), material),
            new(new Plane3d(Vector3d.UnitY, max.Y), material),
            new(new Plane3d(-Vector3d.UnitY, -min.Y), material),
            new(new Plane3d(Vector3d.UnitZ, max.Z), material),
            new(new Plane3d(-Vector3d.UnitZ, -min.Z), material),
        };
        return new Brush(faces);
    }

    /// <summary>Vertical (Y axis) prism with <paramref name="sides"/> sides inscribed in the box footprint.</summary>
    public static Brush Cylinder(Vector3d min, Vector3d max, int sides, string material)
    {
        sides = Math.Clamp(sides, 3, 64);
        var c = (min + max) * 0.5;
        double rx = (max.X - min.X) * 0.5, rz = (max.Z - min.Z) * 0.5;
        var faces = new List<BrushFace>
        {
            new(new Plane3d(Vector3d.UnitY, max.Y), material),
            new(new Plane3d(-Vector3d.UnitY, -min.Y), material),
        };
        for (int i = 0; i < sides; i++)
        {
            double a0 = Math.PI * 2 * i / sides, a1 = Math.PI * 2 * (i + 1) / sides;
            var p0 = new Vector3d(c.X + Math.Cos(a0) * rx, min.Y, c.Z + Math.Sin(a0) * rz);
            var p1 = new Vector3d(c.X + Math.Cos(a1) * rx, min.Y, c.Z + Math.Sin(a1) * rz);
            var edge = p1 - p0;
            var normal = Vector3d.Cross(Vector3d.UnitY, edge).Normalized();
            // Make sure normal points away from the center.
            if (Vector3d.Dot(normal, p0 - new Vector3d(c.X, min.Y, c.Z)) < 0) normal = -normal;
            faces.Add(new BrushFace(Plane3d.FromPointNormal(p0, normal), material));
        }
        return new Brush(faces);
    }

    /// <summary>Pyramid/cone with apex at the top center.</summary>
    public static Brush Cone(Vector3d min, Vector3d max, int sides, string material)
    {
        sides = Math.Clamp(sides, 3, 64);
        var c = (min + max) * 0.5;
        double rx = (max.X - min.X) * 0.5, rz = (max.Z - min.Z) * 0.5;
        var pts = new List<Vector3d> { new(c.X, max.Y, c.Z) };
        for (int i = 0; i < sides; i++)
        {
            double a = Math.PI * 2 * i / sides;
            pts.Add(new Vector3d(c.X + Math.Cos(a) * rx, min.Y, c.Z + Math.Sin(a) * rz));
        }
        return Csg.HullFromPoints(pts, material) ?? Box(min, max, material);
    }

    /// <summary>Ramp: full height at max Z, zero height at min Z.</summary>
    public static Brush Wedge(Vector3d min, Vector3d max, string material)
    {
        var b = Box(min, max, material);
        b.Faces.RemoveAt(2); // drop +Y top
        var slopeNormal = new Vector3d(0, max.Z - min.Z, -(max.Y - min.Y)).Normalized();
        b.Faces.Add(new BrushFace(Plane3d.FromPointNormal(new Vector3d(0, min.Y, min.Z), slopeNormal), material));
        b.Invalidate();
        return b;
    }

    /// <summary>Approximate sphere (ellipsoid filling the box) as a convex hull of lat/long points.</summary>
    public static Brush Sphere(Vector3d min, Vector3d max, int segments, string material)
    {
        segments = Math.Clamp(segments, 4, 24);
        var c = (min + max) * 0.5;
        var r = (max - min) * 0.5;
        int rings = Math.Max(2, segments / 2);
        var pts = new List<Vector3d> { new(c.X, c.Y + r.Y, c.Z), new(c.X, c.Y - r.Y, c.Z) };
        for (int i = 1; i < rings; i++)
        {
            double phi = Math.PI * i / rings;
            for (int j = 0; j < segments; j++)
            {
                double theta = Math.PI * 2 * j / segments;
                pts.Add(new Vector3d(
                    c.X + r.X * Math.Sin(phi) * Math.Cos(theta),
                    c.Y + r.Y * Math.Cos(phi),
                    c.Z + r.Z * Math.Sin(phi) * Math.Sin(theta)));
            }
        }
        return Csg.HullFromPoints(pts, material) ?? Box(min, max, material);
    }

    /// <summary>Staircase climbing toward max Z. Returns one box per step.</summary>
    public static List<Brush> Stairs(Vector3d min, Vector3d max, double stepHeight, string material)
    {
        double h = max.Y - min.Y;
        int steps = Math.Max(1, (int)Math.Round(h / Math.Max(0.05, stepHeight)));
        double rise = h / steps, run = (max.Z - min.Z) / steps;
        var list = new List<Brush>();
        for (int i = 0; i < steps; i++)
        {
            var smin = new Vector3d(min.X, min.Y, min.Z + run * i);
            var smax = new Vector3d(max.X, min.Y + rise * (i + 1), max.Z);
            list.Add(Box(smin, smax, material));
        }
        return list;
    }

    /// <summary>Half-ring arch in the XY plane with depth along Z. Thickness is the wall thickness of the ring.</summary>
    public static List<Brush> Arch(Vector3d min, Vector3d max, int segments, double thickness, string material)
    {
        segments = Math.Clamp(segments, 2, 32);
        var c = new Vector3d((min.X + max.X) * 0.5, min.Y, 0);
        double rOuterX = (max.X - min.X) * 0.5, rOuterY = max.Y - min.Y;
        double rInnerX = Math.Max(0.01, rOuterX - thickness), rInnerY = Math.Max(0.01, rOuterY - thickness);
        var list = new List<Brush>();
        for (int i = 0; i < segments; i++)
        {
            double a0 = Math.PI * i / segments, a1 = Math.PI * (i + 1) / segments;
            var pts = new List<Vector3d>();
            foreach (var z in new[] { min.Z, max.Z })
            {
                pts.Add(new Vector3d(c.X + Math.Cos(a0) * rOuterX, c.Y + Math.Sin(a0) * rOuterY, z));
                pts.Add(new Vector3d(c.X + Math.Cos(a1) * rOuterX, c.Y + Math.Sin(a1) * rOuterY, z));
                pts.Add(new Vector3d(c.X + Math.Cos(a0) * rInnerX, c.Y + Math.Sin(a0) * rInnerY, z));
                pts.Add(new Vector3d(c.X + Math.Cos(a1) * rInnerX, c.Y + Math.Sin(a1) * rInnerY, z));
            }
            var seg = Csg.HullFromPoints(pts, material);
            if (seg != null) list.Add(seg);
        }
        return list;
    }

    /// <summary>Creates the brush(es) for a shape filling min..max.</summary>
    public static List<Brush> Create(BrushShape shape, Vector3d min, Vector3d max, string material, int sides = 12, double stepHeight = 0.25, double thickness = 0.5)
    {
        return shape switch
        {
            BrushShape.Box => new List<Brush> { Box(min, max, material) },
            BrushShape.Cylinder => new List<Brush> { Cylinder(min, max, sides, material) },
            BrushShape.Cone => new List<Brush> { Cone(min, max, sides, material) },
            BrushShape.Wedge => new List<Brush> { Wedge(min, max, material) },
            BrushShape.Sphere => new List<Brush> { Sphere(min, max, sides, material) },
            BrushShape.Stairs => Stairs(min, max, stepHeight, material),
            BrushShape.Arch => Arch(min, max, Math.Max(2, sides / 2), thickness, material),
            _ => new List<Brush> { Box(min, max, material) },
        };
    }
}
