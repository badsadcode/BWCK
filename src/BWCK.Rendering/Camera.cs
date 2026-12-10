using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Rendering;

/// <summary>Which way a viewport looks. 2D views are orthographic and axis aligned.</summary>
public enum ViewKind
{
    Perspective,
    /// <summary>Looking down -Y. Screen right = +X, screen up = -Z.</summary>
    Top,
    /// <summary>Looking toward -Z. Screen right = +X, screen up = +Y.</summary>
    Front,
    /// <summary>Looking toward -X. Screen right = -Z, screen up = +Y.</summary>
    Side,
}

/// <summary>
/// Viewport camera. System.Numerics row-vector matrices; projection matrices follow OpenGL clip conventions
/// (z in -1..1) so they can be uploaded straight to GLSL (see <see cref="GlMath"/>).
/// </summary>
public sealed class Camera
{
    public ViewKind Kind { get; set; } = ViewKind.Perspective;

    /// <summary>Perspective: eye position. Ortho: the point at the center of the view (its depth is irrelevant).</summary>
    public Vector3 Position { get; set; } = new(8, 6, 8);

    /// <summary>Degrees. 0 = looking toward -Z, positive = turning left (counter-clockwise seen from above).</summary>
    public float Yaw { get; set; } = 45f;
    /// <summary>Degrees, positive = looking up.</summary>
    public float Pitch { get; set; } = -25f;
    public float FieldOfView { get; set; } = 70f;
    public float Near { get; set; } = 0.05f;
    public float Far { get; set; } = 5000f;

    /// <summary>Ortho: half of the visible height in meters.</summary>
    public float OrthoHalfHeight { get; set; } = 20f;

    public bool IsOrtho => Kind != ViewKind.Perspective;

    public Vector3 Forward => Kind switch
    {
        ViewKind.Top => -Vector3.UnitY,
        ViewKind.Front => -Vector3.UnitZ,
        ViewKind.Side => -Vector3.UnitX,
        _ => DirectionFromAngles(Yaw, Pitch),
    };

    public Vector3 Up => Kind switch
    {
        ViewKind.Top => -Vector3.UnitZ,
        ViewKind.Front or ViewKind.Side => Vector3.UnitY,
        _ => Vector3.Normalize(Vector3.Cross(Right, Forward)),
    };

    public Vector3 Right => Kind switch
    {
        ViewKind.Top or ViewKind.Front => Vector3.UnitX,
        ViewKind.Side => -Vector3.UnitZ,
        _ => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitY)),
    };

    public static Vector3 DirectionFromAngles(float yawDeg, float pitchDeg)
    {
        float y = yawDeg * MathUtil.Deg2Rad, p = pitchDeg * MathUtil.Deg2Rad;
        return new Vector3(-MathF.Sin(y) * MathF.Cos(p), MathF.Sin(p), -MathF.Cos(y) * MathF.Cos(p));
    }

    /// <summary>Eye used for rendering. Ortho cameras sit far back along the view axis.</summary>
    public Vector3 Eye => IsOrtho ? Position - Forward * (Far * 0.5f) : Position;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Eye, Eye + Forward, Up);

    public Matrix4x4 Projection(float aspect) => IsOrtho
        ? GlMath.OrthographicGL(OrthoHalfHeight * 2 * aspect, OrthoHalfHeight * 2, Near, Far)
        : GlMath.PerspectiveGL(FieldOfView * MathUtil.Deg2Rad, aspect, Near, Far);

    /// <summary>Ray through a pixel (origin top-left).</summary>
    public Ray ScreenRay(float px, float py, float width, float height)
    {
        float aspect = width / MathF.Max(1, height);
        float nx = (px / width) * 2 - 1, ny = 1 - (py / height) * 2;
        if (IsOrtho)
        {
            var origin = Eye + Right * (nx * OrthoHalfHeight * aspect) + Up * (ny * OrthoHalfHeight);
            return new Ray(origin, Forward);
        }
        float t = MathF.Tan(FieldOfView * MathUtil.Deg2Rad * 0.5f);
        var dir = Forward + Right * (nx * t * aspect) + Up * (ny * t);
        return new Ray(Position, dir);
    }

    /// <summary>World → pixel. Returns null if behind the camera.</summary>
    public Vector2? WorldToScreen(Vector3 world, float width, float height)
    {
        var vp = View * Projection(width / MathF.Max(1, height));
        var clip = Vector4.Transform(new Vector4(world, 1), vp);
        if (clip.W <= 1e-6f) return null;
        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        return new Vector2((ndc.X + 1) * 0.5f * width, (1 - ndc.Y) * 0.5f * height);
    }

    /// <summary>World units per pixel at a given point (constant for ortho).</summary>
    public float WorldPerPixel(Vector3 at, float height)
    {
        if (IsOrtho) return OrthoHalfHeight * 2 / MathF.Max(1, height);
        float dist = MathF.Max(0.01f, Vector3.Dot(at - Position, Forward));
        return 2 * dist * MathF.Tan(FieldOfView * MathUtil.Deg2Rad * 0.5f) / MathF.Max(1, height);
    }

    /// <summary>Moves the camera so <paramref name="bounds"/> fills the view.</summary>
    public void Frame(Bounds bounds)
    {
        if (bounds.IsEmpty) return;
        var c = bounds.Center;
        float radius = MathF.Max(0.5f, bounds.Size.Length() * 0.5f);
        if (IsOrtho)
        {
            Position = c;
            OrthoHalfHeight = radius * 1.2f;
        }
        else
        {
            float dist = radius / MathF.Tan(FieldOfView * MathUtil.Deg2Rad * 0.5f) * 1.1f;
            Position = c - Forward * dist;
        }
    }

    /// <summary>Unit axis (0=X,1=Y,2=Z) that a 2D view looks along, or -1 for perspective.</summary>
    public int DepthAxis => Kind switch { ViewKind.Top => 1, ViewKind.Front => 2, ViewKind.Side => 0, _ => -1 };
}

public static class GlMath
{
    /// <summary>OpenGL perspective projection in row-vector form (transpose of the textbook matrix).</summary>
    public static Matrix4x4 PerspectiveGL(float fovY, float aspect, float near, float far)
    {
        float t = 1f / MathF.Tan(fovY * 0.5f);
        return new Matrix4x4(
            t / aspect, 0, 0, 0,
            0, t, 0, 0,
            0, 0, (far + near) / (near - far), -1,
            0, 0, 2 * far * near / (near - far), 0);
    }

    public static Matrix4x4 OrthographicGL(float width, float height, float near, float far) => new(
        2 / width, 0, 0, 0,
        0, 2 / height, 0, 0,
        0, 0, -2 / (far - near), 0,
        0, 0, -(far + near) / (far - near), 1);
}
