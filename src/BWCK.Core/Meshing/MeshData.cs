using System.Numerics;
using BWCK.Core.Geometry;

namespace BWCK.Core.Meshing;

/// <summary>How a model material uses alpha (mirrors glTF alphaMode).</summary>
public enum MeshAlphaMode { Opaque, Mask, Blend }

/// <summary>Material carried by imported model meshes (brushes reference scene materials by name instead).</summary>
public sealed class MeshMaterial
{
    public string Name { get; set; } = "material";
    /// <summary>Linear RGBA base color factor.</summary>
    public Vector4 BaseColor { get; set; } = Vector4.One;
    /// <summary>Absolute path of an external texture file, if any.</summary>
    public string? TexturePath { get; set; }
    /// <summary>Encoded image (PNG/JPG) embedded in the model file, if any.</summary>
    public byte[]? TextureBytes { get; set; }
    public float Roughness { get; set; } = 0.8f;
    public float Metallic { get; set; }
    public Vector3 Emissive { get; set; }
    public bool DoubleSided { get; set; }
    /// <summary>glTF alpha mode. Opaque ignores alpha; Mask discards pixels below <see cref="AlphaCutoff"/>
    /// (foliage, fences: crisp and depth-correct); Blend is real transparency (sorted, no depth writes).</summary>
    public MeshAlphaMode AlphaMode { get; set; }
    /// <summary>Mask threshold (glTF alphaCutoff, default 0.5).</summary>
    public float AlphaCutoff { get; set; } = 0.5f;
    /// <summary>Shorthand for <c>AlphaMode == Blend</c> (OBJ "d"/"Tr" &lt; 1 sets it).</summary>
    public bool AlphaBlend
    {
        get => AlphaMode == MeshAlphaMode.Blend;
        set => AlphaMode = value ? MeshAlphaMode.Blend : AlphaMode == MeshAlphaMode.Blend ? MeshAlphaMode.Opaque : AlphaMode;
    }

    /// <summary>Stable key for texture caches.</summary>
    public string? TextureKey => TexturePath ?? (TextureBytes != null ? $"embedded:{Name}:{TextureBytes.Length}:{TextureBytes.Take(64).Aggregate(17, (h, b) => h * 31 + b)}" : null);
}

/// <summary>A range of triangle indices sharing one material.</summary>
public sealed class SubMesh
{
    /// <summary>Scene material name (brushes, terrain) — resolved through the map's material library.</summary>
    public string MaterialName { get; set; } = "";
    /// <summary>Embedded material (imported models). Takes precedence over <see cref="MaterialName"/>.</summary>
    public MeshMaterial? Material { get; set; }
    public List<int> Indices { get; } = new();
}

/// <summary>Engine-neutral triangle mesh. Indices are counter-clockwise front faces (glTF convention).</summary>
public sealed class MeshData
{
    public List<Vector3> Positions { get; } = new();
    public List<Vector3> Normals { get; } = new();
    public List<Vector2> UVs { get; } = new();
    public List<SubMesh> SubMeshes { get; } = new();

    public int VertexCount => Positions.Count;
    public int TriangleCount => SubMeshes.Sum(s => s.Indices.Count) / 3;

    public SubMesh GetOrAddSubMesh(string materialName)
    {
        var s = SubMeshes.FirstOrDefault(x => x.Material == null && x.MaterialName == materialName);
        if (s == null) { s = new SubMesh { MaterialName = materialName }; SubMeshes.Add(s); }
        return s;
    }

    public int AddVertex(Vector3 p, Vector3 n, Vector2 uv)
    {
        Positions.Add(p); Normals.Add(n); UVs.Add(uv);
        return Positions.Count - 1;
    }

    public Bounds ComputeBounds()
    {
        var b = Bounds.Empty;
        foreach (var p in Positions) b.Encapsulate(p);
        return b;
    }

    /// <summary>Appends another mesh transformed by a matrix (used to merge brushes for export).</summary>
    public void Append(MeshData other, Matrix4x4 transform)
    {
        int baseIndex = Positions.Count;
        Matrix4x4.Invert(transform, out var inv);
        var normalMatrix = Matrix4x4.Transpose(inv);
        for (int i = 0; i < other.Positions.Count; i++)
        {
            Positions.Add(Vector3.Transform(other.Positions[i], transform));
            var n = Vector3.TransformNormal(other.Normals[i], normalMatrix);
            Normals.Add(n.LengthSquared() > 0 ? Vector3.Normalize(n) : n);
            UVs.Add(i < other.UVs.Count ? other.UVs[i] : Vector2.Zero);
        }
        bool flip = transform.GetDeterminant() < 0; // mirrored transforms invert winding
        foreach (var s in other.SubMeshes)
        {
            var dst = s.Material != null ? null : GetOrAddSubMesh(s.MaterialName);
            if (dst == null) { dst = new SubMesh { Material = s.Material, MaterialName = s.MaterialName }; SubMeshes.Add(dst); }
            for (int i = 0; i < s.Indices.Count; i += 3)
            {
                int a = s.Indices[i] + baseIndex, b = s.Indices[i + 1] + baseIndex, c = s.Indices[i + 2] + baseIndex;
                if (flip) dst.Indices.AddRange(new[] { a, c, b });
                else dst.Indices.AddRange(new[] { a, b, c });
            }
        }
    }

    /// <summary>All triangles transformed to world space (collision building, picking).</summary>
    public IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> Triangles(Matrix4x4 transform)
    {
        foreach (var s in SubMeshes)
            for (int i = 0; i + 2 < s.Indices.Count; i += 3)
                yield return (Vector3.Transform(Positions[s.Indices[i]], transform),
                              Vector3.Transform(Positions[s.Indices[i + 1]], transform),
                              Vector3.Transform(Positions[s.Indices[i + 2]], transform));
    }
}
