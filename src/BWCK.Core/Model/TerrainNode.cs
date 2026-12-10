using System.ComponentModel;
using System.Numerics;
using System.Text.Json.Serialization;
using BWCK.Core.Geometry;

namespace BWCK.Core.Model;

public enum TerrainBrushMode { Raise, Lower, Smooth, Flatten, Noise }

/// <summary>
/// Heightmap terrain for outdoor / open-world maps. A square grid of <see cref="Resolution"/>² vertices
/// covering <see cref="Size"/> meters, centered on the node origin.
/// </summary>
public sealed class TerrainNode : SceneNode
{
    private int _resolution = 129;

    public TerrainNode()
    {
        Name = "Terrain";
        Heights = new float[_resolution * _resolution];
    }

    [Category("Terrain"), Description("Vertices per side. Changing it resamples the heightmap."), Range(2, 1025)]
    public int Resolution
    {
        get => _resolution;
        set
        {
            value = Math.Clamp(value, 2, 1025);
            // Already the right size (e.g. Heights was deserialized before Resolution): just adopt it.
            if (Heights.Length == value * value) { _resolution = value; return; }
            Heights = Resample(Heights, _resolution, value);
            _resolution = value;
        }
    }

    [Category("Terrain"), Description("Width/depth in meters."), Range(1, 100000)]
    public float Size { get; set; } = 256f;

    [Category("Terrain"), MaterialName]
    public string Material { get; set; } = "grass";

    [Category("Terrain"), DisplayName("UV tiling (m)"), Description("Meters per texture repeat."), Range(0.1, 1000)]
    public float UvTiling { get; set; } = 8f;

    [Category("Terrain"), DisplayName("Collision")]
    public bool HasCollision { get; set; } = true;

    /// <summary>Row-major heights (Z rows, X columns), in meters, local space.</summary>
    [Browsable(false)]
    [JsonConverter(typeof(Serialization.FloatArrayBase64Converter))]
    public float[] Heights { get; set; }

    [JsonIgnore, Browsable(false)]
    public float CellSize => Size / (Resolution - 1);

    public float GetVertexHeight(int x, int z)
    {
        x = Math.Clamp(x, 0, Resolution - 1);
        z = Math.Clamp(z, 0, Resolution - 1);
        return Heights[z * Resolution + x];
    }

    public Vector3 VertexPosition(int x, int z) =>
        new(-Size * 0.5f + x * CellSize, GetVertexHeight(x, z), -Size * 0.5f + z * CellSize);

    /// <summary>Bilinear height at a local-space XZ position.</summary>
    public float SampleHeight(float localX, float localZ)
    {
        float fx = (localX + Size * 0.5f) / CellSize, fz = (localZ + Size * 0.5f) / CellSize;
        int x0 = (int)MathF.Floor(fx), z0 = (int)MathF.Floor(fz);
        float tx = fx - x0, tz = fz - z0;
        float h00 = GetVertexHeight(x0, z0), h10 = GetVertexHeight(x0 + 1, z0);
        float h01 = GetVertexHeight(x0, z0 + 1), h11 = GetVertexHeight(x0 + 1, z0 + 1);
        return (h00 * (1 - tx) + h10 * tx) * (1 - tz) + (h01 * (1 - tx) + h11 * tx) * tz;
    }

    public override Bounds LocalBounds()
    {
        float min = 0, max = 0;
        if (Heights.Length > 0) { min = Heights.Min(); max = Heights.Max(); }
        return new Bounds(new Vector3(-Size * 0.5f, min, -Size * 0.5f), new Vector3(Size * 0.5f, max + 0.01f, Size * 0.5f));
    }

    /// <summary>
    /// Applies a sculpting dab at a local-space position. Strength is meters per dab (scaled by falloff).
    /// Returns true if anything changed.
    /// </summary>
    public bool Sculpt(Vector3 localCenter, float radius, float strength, TerrainBrushMode mode, float flattenHeight = 0, int seed = 0)
    {
        if (radius <= 0) return false;
        float cs = CellSize;
        int cx = (int)MathF.Round((localCenter.X + Size * 0.5f) / cs);
        int cz = (int)MathF.Round((localCenter.Z + Size * 0.5f) / cs);
        int r = (int)MathF.Ceiling(radius / cs);
        var src = mode == TerrainBrushMode.Smooth ? (float[])Heights.Clone() : Heights;
        bool changed = false;
        var rng = new Random(seed);
        for (int z = Math.Max(0, cz - r); z <= Math.Min(Resolution - 1, cz + r); z++)
        for (int x = Math.Max(0, cx - r); x <= Math.Min(Resolution - 1, cx + r); x++)
        {
            var p = VertexPosition(x, z);
            float d = MathF.Sqrt((p.X - localCenter.X) * (p.X - localCenter.X) + (p.Z - localCenter.Z) * (p.Z - localCenter.Z));
            if (d > radius) continue;
            float t = d / radius;
            float falloff = 0.5f * (MathF.Cos(t * MathF.PI) + 1f); // smooth cosine falloff
            int i = z * Resolution + x;
            float h = Heights[i];
            switch (mode)
            {
                case TerrainBrushMode.Raise: h += strength * falloff; break;
                case TerrainBrushMode.Lower: h -= strength * falloff; break;
                case TerrainBrushMode.Flatten: h += (flattenHeight - h) * Math.Clamp(falloff * strength, 0, 1); break;
                case TerrainBrushMode.Smooth:
                {
                    float avg = 0; int n = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int sx = Math.Clamp(x + dx, 0, Resolution - 1), sz = Math.Clamp(z + dz, 0, Resolution - 1);
                        avg += src[sz * Resolution + sx]; n++;
                    }
                    avg /= n;
                    h += (avg - h) * Math.Clamp(falloff * strength, 0, 1);
                    break;
                }
                case TerrainBrushMode.Noise: h += ((float)rng.NextDouble() * 2 - 1) * strength * falloff; break;
            }
            if (h != Heights[i]) { Heights[i] = h; changed = true; }
        }
        return changed;
    }

    private static float[] Resample(float[] src, int srcRes, int dstRes)
    {
        var dst = new float[dstRes * dstRes];
        if (src.Length != srcRes * srcRes || srcRes < 2) return dst;
        for (int z = 0; z < dstRes; z++)
        for (int x = 0; x < dstRes; x++)
        {
            float fx = x * (srcRes - 1f) / (dstRes - 1f), fz = z * (srcRes - 1f) / (dstRes - 1f);
            int x0 = (int)fx, z0 = (int)fz;
            int x1 = Math.Min(x0 + 1, srcRes - 1), z1 = Math.Min(z0 + 1, srcRes - 1);
            float tx = fx - x0, tz = fz - z0;
            float h = (src[z0 * srcRes + x0] * (1 - tx) + src[z0 * srcRes + x1] * tx) * (1 - tz)
                    + (src[z1 * srcRes + x0] * (1 - tx) + src[z1 * srcRes + x1] * tx) * tz;
            dst[z * dstRes + x] = h;
        }
        return dst;
    }
}
