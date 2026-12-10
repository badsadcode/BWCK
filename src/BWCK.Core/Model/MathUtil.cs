using System.Numerics;

namespace BWCK.Core.Model;

public static class MathUtil
{
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    /// <summary>
    /// Inverse of Quaternion.CreateFromYawPitchRoll (YXZ order). Returns degrees (pitch=X, yaw=Y, roll=Z).
    /// </summary>
    public static Vector3 QuaternionToEulerYXZ(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
        // For R = Rz(roll) * Rx(pitch) * Ry(yaw) in row-vector form: M32 = -sin(pitch)
        float sinPitch = Math.Clamp(-m.M32, -1f, 1f);
        float pitch = MathF.Asin(sinPitch);
        float yaw, roll;
        if (MathF.Abs(sinPitch) < 0.9999f)
        {
            yaw = MathF.Atan2(m.M31, m.M33);
            roll = MathF.Atan2(m.M12, m.M22);
        }
        else
        {
            yaw = MathF.Atan2(-m.M13, m.M11);
            roll = 0;
        }
        return new Vector3(pitch, yaw, roll) * Rad2Deg;
    }

    public static float Snap(float v, float step) => step <= 0 ? v : MathF.Round(v / step) * step;

    public static Vector3 Snap(Vector3 v, float step) => new(Snap(v.X, step), Snap(v.Y, step), Snap(v.Z, step));

    /// <summary>Direction the sun light travels (from sun toward the ground) for azimuth/elevation in degrees.</summary>
    public static Vector3 SunDirection(float azimuthDeg, float elevationDeg)
    {
        float az = azimuthDeg * Deg2Rad, el = elevationDeg * Deg2Rad;
        // Vector pointing TO the sun; azimuth 0 = from -Z (north), increasing clockwise toward +X (east).
        var toSun = new Vector3(MathF.Sin(az) * MathF.Cos(el), MathF.Sin(el), -MathF.Cos(az) * MathF.Cos(el));
        return -Vector3.Normalize(toSun);
    }
}
