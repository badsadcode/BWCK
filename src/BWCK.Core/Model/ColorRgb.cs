using System.Globalization;
using System.Numerics;

namespace BWCK.Core.Model;

/// <summary>An sRGB color with components in 0..1. Serialized as "#RRGGBB".</summary>
public readonly struct ColorRgb : IEquatable<ColorRgb>
{
    public readonly float R, G, B;

    public ColorRgb(float r, float g, float b) { R = r; G = g; B = b; }

    public static ColorRgb White => new(1, 1, 1);
    public static ColorRgb Black => new(0, 0, 0);

    public static ColorRgb FromBytes(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f);

    public string ToHex() =>
        $"#{(byte)Math.Round(Math.Clamp(R, 0, 1) * 255):X2}{(byte)Math.Round(Math.Clamp(G, 0, 1) * 255):X2}{(byte)Math.Round(Math.Clamp(B, 0, 1) * 255):X2}";

    public static bool TryParse(string? s, out ColorRgb color)
    {
        color = White;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        color = FromBytes((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static ColorRgb Parse(string s) => TryParse(s, out var c) ? c : White;

    /// <summary>Converts to linear space (what shaders and glTF expect for lighting math).</summary>
    public Vector3 ToLinear() => new(ToLinear(R), ToLinear(G), ToLinear(B));
    public Vector3 ToVector3() => new(R, G, B);

    private static float ToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    public bool Equals(ColorRgb o) => R == o.R && G == o.G && B == o.B;
    public override bool Equals(object? obj) => obj is ColorRgb o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(R, G, B);
    public override string ToString() => ToHex();
}
