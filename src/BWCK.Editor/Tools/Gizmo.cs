using System.Numerics;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

public enum GizmoMode { None, Translate, Rotate, Scale }

/// <summary>Which part of the gizmo is under the mouse / being dragged.</summary>
public enum GizmoPart { None, AxisX, AxisY, AxisZ, PlaneYZ, PlaneXZ, PlaneXY, Center }

/// <summary>
/// Drawing and screen-space hit testing of the translate/rotate/scale gizmo.
/// The gizmo has a constant on-screen size. In 2D views: rotate passes onlyAxis = the view depth axis (one ring);
/// move/scale pass skipAxis = the depth axis (two arrows + the view-plane square; the other planes are edge-on).
/// </summary>
public static class Gizmo
{
    public const float ScreenLength = 95f;

    public static readonly Vector4[] AxisColors =
    {
        new(0.93f, 0.25f, 0.25f, 1), new(0.35f, 0.85f, 0.3f, 1), new(0.3f, 0.5f, 1f, 1),
    };
    private static readonly Vector4 Highlight = new(1f, 0.9f, 0.2f, 1);

    public static Vector3 Axis(int i) => i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;

    public static int AxisIndex(GizmoPart p) => p switch
    {
        GizmoPart.AxisX or GizmoPart.PlaneYZ => 0,
        GizmoPart.AxisY or GizmoPart.PlaneXZ => 1,
        GizmoPart.AxisZ or GizmoPart.PlaneXY => 2,
        _ => -1,
    };

    public static float WorldLength(ViewportHost vp, Vector3 pivot) => vp.WorldPerPixel(pivot) * ScreenLength;

    public static void Draw(ViewportHost vp, OverlayBatch o, GizmoMode mode, Vector3 pivot, GizmoPart hot, int onlyAxis = -1, int skipAxis = -1)
    {
        if (mode == GizmoMode.None) return;
        float len = WorldLength(vp, pivot);
        float thick = vp.WorldPerPixel(pivot) * 2.5f;
        for (int i = 0; i < 3; i++)
        {
            if ((onlyAxis >= 0 && i != onlyAxis) || i == skipAxis) continue;
            var axis = Axis(i);
            bool isHot = hot == (GizmoPart)((int)GizmoPart.AxisX + i);
            var col = isHot ? Highlight : AxisColors[i];
            switch (mode)
            {
                case GizmoMode.Translate:
                    o.Arrow(pivot, pivot + axis * len, thick, col, onTop: true);
                    break;
                case GizmoMode.Scale:
                    o.Arrow(pivot, pivot + axis * len, thick, col, onTop: true, cubeHead: true);
                    break;
                case GizmoMode.Rotate:
                {
                    var (a, b) = PlaneAxes(i);
                    var c = isHot ? Highlight : AxisColors[i];
                    // Draw the ring as a band of quads so it's visible without thick-line support.
                    int seg = 64;
                    for (int s = 0; s < seg; s++)
                    {
                        float a0 = MathF.PI * 2 * s / seg, a1 = MathF.PI * 2 * (s + 1) / seg;
                        var d0 = a * MathF.Cos(a0) + b * MathF.Sin(a0);
                        var d1 = a * MathF.Cos(a1) + b * MathF.Sin(a1);
                        o.Quad(pivot + d0 * (len - thick), pivot + d1 * (len - thick), pivot + d1 * (len + thick), pivot + d0 * (len + thick), c, onTop: true);
                    }
                    break;
                }
            }
        }
        if (mode == GizmoMode.Translate)
        {
            for (int i = 0; i < 3; i++)
            {
                if (skipAxis >= 0 && i != skipAxis) continue; // edge-on in this 2D view
                var (a, b) = PlaneAxes(i);
                var part = (GizmoPart)((int)GizmoPart.PlaneYZ + i);
                var col = hot == part ? Highlight : AxisColors[i] with { W = 0.55f };
                float s0 = len * 0.22f, s1 = len * 0.42f;
                o.Quad(pivot + a * s0 + b * s0, pivot + a * s1 + b * s0, pivot + a * s1 + b * s1, pivot + a * s0 + b * s1, col, onTop: true);
            }
        }
        if (mode is GizmoMode.Translate or GizmoMode.Scale)
        {
            float c = len * 0.07f;
            var col = hot == GizmoPart.Center ? Highlight : new Vector4(0.9f, 0.9f, 0.9f, 0.9f);
            o.SolidBox(new Vector3(-c), new Vector3(c), Matrix4x4.CreateTranslation(pivot), col, onTop: true);
        }
    }

    /// <summary>The two axes spanning the plane perpendicular to axis i.</summary>
    public static (Vector3 A, Vector3 B) PlaneAxes(int i) => i switch
    {
        0 => (Vector3.UnitY, Vector3.UnitZ),
        1 => (Vector3.UnitZ, Vector3.UnitX),
        _ => (Vector3.UnitX, Vector3.UnitY),
    };

    public static GizmoPart HitTest(ViewportHost vp, GizmoMode mode, Vector3 pivot, Vector2 mouse, int onlyAxis = -1, int skipAxis = -1)
    {
        if (mode == GizmoMode.None) return GizmoPart.None;
        float len = WorldLength(vp, pivot);
        var ps = vp.WorldToScreen(pivot);
        if (ps == null) return GizmoPart.None;
        const float tol = 8f;

        if (mode is GizmoMode.Translate or GizmoMode.Scale && Vector2.Distance(ps.Value, mouse) < 9) return GizmoPart.Center;

        if (mode == GizmoMode.Translate)
        {
            for (int i = 0; i < 3; i++)
            {
                if (skipAxis >= 0 && i != skipAxis) continue; // edge-on: its screen quad is degenerate
                var (a, b) = PlaneAxes(i);
                float s0 = len * 0.22f, s1 = len * 0.42f;
                var quad = new[] { pivot + a * s0 + b * s0, pivot + a * s1 + b * s0, pivot + a * s1 + b * s1, pivot + a * s0 + b * s1 }
                    .Select(vp.WorldToScreen).ToArray();
                if (quad.All(q => q != null) && PointInQuad(mouse, quad.Select(q => q!.Value).ToArray()))
                    return (GizmoPart)((int)GizmoPart.PlaneYZ + i);
            }
        }

        GizmoPart best = GizmoPart.None;
        float bestDist = tol;
        for (int i = 0; i < 3; i++)
        {
            if ((onlyAxis >= 0 && i != onlyAxis) || i == skipAxis) continue;
            float d;
            if (mode == GizmoMode.Rotate)
            {
                var (a, b) = PlaneAxes(i);
                d = float.MaxValue;
                Vector2? prev = null;
                for (int s = 0; s <= 48; s++)
                {
                    float ang = MathF.PI * 2 * s / 48;
                    var sp = vp.WorldToScreen(pivot + (a * MathF.Cos(ang) + b * MathF.Sin(ang)) * len);
                    if (sp != null && prev != null) d = MathF.Min(d, DistToSegment(mouse, prev.Value, sp.Value));
                    prev = sp;
                }
            }
            else
            {
                var end = vp.WorldToScreen(pivot + Axis(i) * len);
                if (end == null) continue;
                d = DistToSegment(mouse, ps.Value, end.Value);
            }
            if (d < bestDist) { bestDist = d; best = (GizmoPart)((int)GizmoPart.AxisX + i); }
        }
        return best;
    }

    public static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    private static bool PointInQuad(Vector2 p, Vector2[] q)
    {
        bool Sign(Vector2 a, Vector2 b) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X) > 0;
        bool s0 = Sign(q[0], q[1]), s1 = Sign(q[1], q[2]), s2 = Sign(q[2], q[3]), s3 = Sign(q[3], q[0]);
        return s0 == s1 && s1 == s2 && s2 == s3;
    }

    /// <summary>Parameter t of the point on the line (origin + dir·t) closest to the ray.</summary>
    public static float ClosestOnLine(Vector3 origin, Vector3 dir, BWCK.Core.Geometry.Ray ray)
    {
        var w0 = origin - ray.Origin;
        float a = Vector3.Dot(dir, dir), b = Vector3.Dot(dir, ray.Direction), c = Vector3.Dot(ray.Direction, ray.Direction);
        float d = Vector3.Dot(dir, w0), e = Vector3.Dot(ray.Direction, w0);
        float denom = a * c - b * b;
        if (MathF.Abs(denom) < 1e-8f) return 0;
        return (b * e - c * d) / denom;
    }

    /// <summary>Ray/plane intersection (plane through point with normal), even behind the ray origin.</summary>
    public static Vector3? PlanePoint(BWCK.Core.Geometry.Ray ray, Vector3 point, Vector3 normal)
    {
        float denom = Vector3.Dot(normal, ray.Direction);
        if (MathF.Abs(denom) < 1e-6f) return null;
        float t = Vector3.Dot(point - ray.Origin, normal) / denom;
        return ray.Origin + ray.Direction * t;
    }
}
