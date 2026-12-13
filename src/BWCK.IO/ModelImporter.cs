using System.Globalization;
using System.Numerics;
using BWCK.Core.Meshing;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Schema2;

namespace BWCK.IO;

/// <summary>
/// Loads external model files into a flattened <see cref="MeshData"/> (all node transforms baked in).
/// The editor uses these as static decoration/level parts, so animation and skinning are ignored.
/// </summary>
public static class ModelImporter
{
    public static readonly string[] SupportedExtensions = { ".glb", ".gltf", ".obj" };

    public static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static MeshData Load(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".glb" or ".gltf" => LoadGltf(path),
            ".obj" => LoadObj(path),
            _ => throw new NotSupportedException($"Unsupported model format: {Path.GetExtension(path)}"),
        };
    }

    // ------------------------------------------------------------------ glTF

    private static MeshData LoadGltf(string path)
    {
        var settings = new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.TryFix };
        var model = ModelRoot.Load(path, settings);
        var mesh = new MeshData();
        var scene = model.DefaultScene ?? model.LogicalScenes.FirstOrDefault();
        if (scene == null) return mesh;

        var materials = new Dictionary<Material, SubMesh>();
        var noMaterial = new SubMesh { Material = new MeshMaterial { Name = "default" } };

        var tris = scene.EvaluateTriangles<VertexPositionNormal, VertexTexture1>(null, null, 0);
        foreach (var tri in tris)
        {
            var mat = tri.Material;
            SubMesh sub;
            if (mat == null) sub = noMaterial;
            else if (!materials.TryGetValue(mat, out sub!))
            {
                sub = new SubMesh { Material = ConvertMaterial(mat) };
                materials[mat] = sub;
            }
            int i0 = Add(mesh, tri.A), i1 = Add(mesh, tri.B), i2 = Add(mesh, tri.C);
            sub.Indices.Add(i0); sub.Indices.Add(i1); sub.Indices.Add(i2);
        }
        if (noMaterial.Indices.Count > 0) mesh.SubMeshes.Add(noMaterial);
        mesh.SubMeshes.AddRange(materials.Values);
        return mesh;

        static int Add(MeshData m, SharpGLTF.Geometry.VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> v)
        {
            var g = v.Geometry;
            var uv = v.Material.TexCoord;
            var n = g.Normal.LengthSquared() > 0 ? Vector3.Normalize(g.Normal) : Vector3.UnitY;
            return m.AddVertex(g.Position, n, uv);
        }
    }

    private static MeshMaterial ConvertMaterial(Material mat)
    {
        var mm = new MeshMaterial
        {
            Name = mat.Name ?? $"material_{mat.LogicalIndex}", DoubleSided = mat.DoubleSided,
            AlphaMode = mat.Alpha switch { AlphaMode.MASK => MeshAlphaMode.Mask, AlphaMode.BLEND => MeshAlphaMode.Blend, _ => MeshAlphaMode.Opaque },
            AlphaCutoff = mat.AlphaCutoff,
        };
        var baseColor = mat.FindChannel("BaseColor") ?? mat.FindChannel("Diffuse");
        if (baseColor is { } bc)
        {
            mm.BaseColor = bc.Color;
            var image = bc.Texture?.PrimaryImage;
            if (image != null)
            {
                var content = image.Content;
                if (!content.IsEmpty) mm.TextureBytes = content.Content.ToArray();
            }
        }
        if (mat.FindChannel("MetallicRoughness") is { } mr)
        {
            mm.Metallic = mr.GetFactor("MetallicFactor");
            mm.Roughness = mr.GetFactor("RoughnessFactor");
        }
        if (mat.FindChannel("Emissive") is { } em)
        {
            var c = em.Color;
            mm.Emissive = new Vector3(c.X, c.Y, c.Z);
        }
        return mm;
    }

    // ------------------------------------------------------------------ OBJ

    private static MeshData LoadObj(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var mesh = new MeshData();
        var materials = new Dictionary<string, MeshMaterial>(StringComparer.OrdinalIgnoreCase);
        var subs = new Dictionary<string, SubMesh>(StringComparer.OrdinalIgnoreCase);
        SubMesh current = GetSub("default");
        var faceVerts = new List<(int P, int T, int N)>();

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "v": positions.Add(new Vector3(F(parts, 1), F(parts, 2), F(parts, 3))); break;
                case "vn": normals.Add(new Vector3(F(parts, 1), F(parts, 2), F(parts, 3))); break;
                case "vt": uvs.Add(new Vector2(F(parts, 1), 1 - F(parts, 2))); break; // OBJ V points up; glTF/GL textures here use top-left origin
                case "mtllib":
                    var mtlPath = Path.Combine(dir, string.Join(' ', parts.Skip(1)));
                    if (File.Exists(mtlPath)) LoadMtl(mtlPath, materials);
                    break;
                case "usemtl": current = GetSub(parts.Length > 1 ? parts[1] : "default"); break;
                case "f":
                    faceVerts.Clear();
                    for (int i = 1; i < parts.Length; i++)
                    {
                        var idx = parts[i].Split('/');
                        int p = Index(idx, 0, positions.Count), t = Index(idx, 1, uvs.Count), n = Index(idx, 2, normals.Count);
                        faceVerts.Add((p, t, n));
                    }
                    if (faceVerts.Count < 3) break;
                    var faceNormal = Vector3.Cross(positions[faceVerts[1].P] - positions[faceVerts[0].P], positions[faceVerts[2].P] - positions[faceVerts[0].P]);
                    faceNormal = faceNormal.LengthSquared() > 0 ? Vector3.Normalize(faceNormal) : Vector3.UnitY;
                    int first = mesh.VertexCount;
                    foreach (var (p, t, n) in faceVerts)
                        mesh.AddVertex(positions[p], n >= 0 ? Vector3.Normalize(normals[n]) : faceNormal, t >= 0 ? uvs[t] : Vector2.Zero);
                    for (int i = 1; i + 1 < faceVerts.Count; i++)
                        current.Indices.AddRange(new[] { first, first + i, first + i + 1 });
                    break;
            }
        }
        mesh.SubMeshes.AddRange(subs.Values.Where(s => s.Indices.Count > 0));
        return mesh;

        SubMesh GetSub(string name)
        {
            if (!subs.TryGetValue(name, out var s))
            {
                if (!materials.TryGetValue(name, out var m)) materials[name] = m = new MeshMaterial { Name = name };
                subs[name] = s = new SubMesh { Material = m };
            }
            return s;
        }
    }

    private static int Index(string[] idx, int i, int count)
    {
        if (idx.Length <= i || idx[i].Length == 0) return -1;
        int v = int.Parse(idx[i], CultureInfo.InvariantCulture);
        return v < 0 ? count + v : v - 1;
    }

    private static float F(string[] parts, int i) =>
        parts.Length > i ? float.Parse(parts[i], CultureInfo.InvariantCulture) : 0f;

    private static void LoadMtl(string path, Dictionary<string, MeshMaterial> materials)
    {
        var dir = Path.GetDirectoryName(path)!;
        MeshMaterial? cur = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "newmtl":
                    cur = new MeshMaterial { Name = parts.Length > 1 ? parts[1] : "material" };
                    materials[cur.Name] = cur;
                    break;
                case "Kd" when cur != null:
                    cur.BaseColor = new Vector4(SrgbToLinear(F(parts, 1)), SrgbToLinear(F(parts, 2)), SrgbToLinear(F(parts, 3)), cur.BaseColor.W);
                    break;
                case "d" when cur != null:
                    cur.BaseColor = cur.BaseColor with { W = F(parts, 1) };
                    cur.AlphaBlend = F(parts, 1) < 0.999f;
                    break;
                case "map_Kd" when cur != null:
                    var tex = Path.Combine(dir, parts[^1]);
                    if (File.Exists(tex)) cur.TexturePath = tex;
                    break;
            }
        }
    }

    private static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
}
