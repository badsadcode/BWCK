using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;

namespace BWCK.IO;

using VERTEX = VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>;
using MESH = MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>;

/// <summary>
/// Exports a map to glTF 2.0 binary (.glb) — the engine-agnostic delivery format.
///
/// Conventions (see docs/EXPORT.md):
///  * Geometry nodes use Godot's import suffixes when enabled: "-col" (mesh + trimesh collision),
///    "-colonly" (collision only), "-convcol" (mesh + convex collision).
///  * Lights use KHR_lights_punctual (imported natively by Godot, Blender, Unity glTFast, Unreal...).
///  * Everything game-specific goes into node "extras" under the key "bwck":
///    { "type": "entity", "classname": "...", "properties": {...}, "tags": [...] }.
///  * Scene-level extras carry the environment (sky, sun, fog) and map properties.
/// </summary>
public sealed class GltfExporter
{
    private readonly Scene _scene;
    private readonly ProjectPaths _paths;
    private readonly Func<ModelNode, MeshData?> _modelMesh;
    private readonly Dictionary<string, MaterialBuilder> _materials = new();
    private readonly Dictionary<MeshMaterial, MaterialBuilder> _modelMaterials = new();
    private readonly List<string> _warnings = new();

    public IReadOnlyList<string> Warnings => _warnings;

    public GltfExporter(Scene scene, ProjectPaths paths, Func<ModelNode, MeshData?> modelMesh)
    {
        _scene = scene; _paths = paths; _modelMesh = modelMesh;
    }

    public void Export(string outputPath)
    {
        var sb = BuildScene();
        var model = sb.ToGltf2();
        model.LogicalScenes[0].Extras = BuildSceneExtras();
        model.SaveGLB(outputPath);

        if (_scene.Export.WriteJsonSidecar)
        {
            var sidecar = Path.ChangeExtension(outputPath, ".entities.json");
            File.WriteAllText(sidecar, BuildSidecar().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    // ------------------------------------------------------------------ scene graph

    private SceneBuilder BuildScene()
    {
        var sb = new SceneBuilder(_scene.Name);
        _usedNames.Clear();
        _usedNames.UnionWith(new[] { "worldspawn", "world_visual", "clip", "liquid" });
        var ex = _scene.Export;
        var col = ex.GodotCollisionSuffixes;

        // World brushes (not owned by a brush entity) can be merged per role.
        var worldBrushes = _scene.AllNodes().OfType<BrushNode>()
            .Where(b => b.IsEffectivelyVisible && b.Brush.IsValid && !HasEntityAncestor(b) && !KeepSeparate(b)).ToList();

        if (ex.MergeBrushes)
        {
            AddMerged(sb, worldBrushes.Where(b => b.Role == BrushRole.Solid), col ? "worldspawn-col" : "worldspawn", "solid");
            AddMerged(sb, worldBrushes.Where(b => b.Role == BrushRole.VisualOnly), "world_visual", "visual");
            AddMerged(sb, worldBrushes.Where(b => b.Role == BrushRole.CollisionOnly), col ? "clip-colonly" : "clip", "clip");
            AddMerged(sb, worldBrushes.Where(b => b.Role == BrushRole.Liquid), "liquid", "liquid");
        }
        foreach (var top in _scene.Root.Children)
            AddNodeRecursive(sb, top, null, Matrix4x4.Identity);
        return sb;
    }

    /// <summary>
    /// Brushes with custom properties are never merged into worldspawn: their properties (e.g. glow = 2) belong to
    /// that one piece of geometry, so the engine needs it as its own node with its own extras.
    /// </summary>
    private static bool KeepSeparate(BrushNode b) => b.Properties.Count > 0;

    private static bool HasEntityAncestor(SceneNode n)
    {
        for (var p = n.Parent; p != null; p = p.Parent) if (p is EntityNode) return true;
        return false;
    }

    private void AddMerged(SceneBuilder sb, IEnumerable<BrushNode> brushes, string name, string role)
    {
        var merged = new MeshData();
        foreach (var b in brushes) merged.Append(Meshers.BuildBrush(b.Brush, b.WorldMatrix), b.WorldMatrix);
        if (merged.TriangleCount == 0) return;
        var node = new NodeBuilder(name);
        node.Extras = Extras(new JsonObject { ["type"] = "brushes", ["role"] = role });
        sb.AddRigidMesh(ToMesh(merged, name), node);
    }

    /// <param name="parentWorld">World matrix of the exported parent (identity at the root).</param>
    private void AddNodeRecursive(SceneBuilder sb, SceneNode n, NodeBuilder? parent, Matrix4x4 parentWorld)
    {
        if (!n.Visible) return;
        var ex = _scene.Export;
        bool col = ex.GodotCollisionSuffixes;
        NodeBuilder? created = null;
        string safe = UniqueName(SafeName(n.Name));

        NodeBuilder Make(string name)
        {
            var nb = parent != null ? parent.CreateNode(name) : new NodeBuilder(name);
            nb.LocalMatrix = n.LocalMatrix;
            return nb;
        }

        switch (n)
        {
            case NoteNode:
                return; // editor-only collaboration markers never reach the game

            case GroupNode:
                created = Make(safe);
                created.Extras = Extras(BaseInfo(n, "group"));
                sb.AddNode(created);
                break;

            case BrushNode b:
            {
                bool inEntity = HasEntityAncestor(b);
                if (ex.MergeBrushes && !inEntity && b.Role != BrushRole.Trigger && !KeepSeparate(b)) return; // already in a merged mesh
                if (!b.Brush.IsValid) return;
                string name = b.Role switch
                {
                    BrushRole.Solid when col => safe + "-col",
                    BrushRole.CollisionOnly when col => safe + "-colonly",
                    _ => safe,
                };
                created = Make(name);
                var info = BaseInfo(n, b.Role == BrushRole.Trigger ? "trigger" : "brush");
                info["role"] = b.Role.ToString().ToLowerInvariant();
                created.Extras = Extras(info);
                sb.AddRigidMesh(ToMesh(Meshers.BuildBrush(b.Brush, b.WorldMatrix), name), created);
                break;
            }

            case TerrainNode t:
            {
                string name = t.HasCollision && col ? safe + "-col" : safe;
                created = Make(name);
                created.Extras = Extras(BaseInfo(n, "terrain"));
                sb.AddRigidMesh(ToMesh(Meshers.BuildTerrain(t), name), created);
                break;
            }

            case ModelNode m:
            {
                var info = BaseInfo(n, "model");
                info["asset"] = m.AssetPath;
                if (_paths.IsGodotProject) info["res_path"] = _paths.ToResPath(m.AssetPath);
                info["collision"] = m.Collision.ToString().ToLowerInvariant();
                info["embedded"] = ex.EmbedModels;
                info["tint"] = m.Tint.ToHex();
                var mesh = ex.EmbedModels ? _modelMesh(m) : null;
                if (mesh != null)
                {
                    string suffix = !col ? "" : m.Collision switch
                    {
                        ModelCollision.Trimesh => "-col",
                        ModelCollision.Convex => "-convcol",
                        _ => "",
                    };
                    created = Make(safe + suffix);
                    created.Extras = Extras(info);
                    sb.AddRigidMesh(ToMesh(mesh, safe), created);
                }
                else
                {
                    if (ex.EmbedModels) _warnings.Add($"Model '{m.Name}' ({m.AssetPath}) could not be loaded; exported as reference.");
                    created = Make(safe);
                    created.Extras = Extras(info);
                    sb.AddNode(created);
                }
                break;
            }

            case LightNode l:
            {
                created = Make(safe);
                var info = BaseInfo(n, "light");
                info["cast_shadows"] = l.CastShadows;
                info["intensity"] = l.Intensity;
                created.Extras = Extras(info);
                var c = l.Color.ToLinear();
                LightBuilder lb = l.Type switch
                {
                    LightType.Directional => new LightBuilder.Directional(),
                    LightType.Spot => new LightBuilder.Spot
                    {
                        Range = l.Range,
                        OuterConeAngle = l.SpotAngle * 0.5f * MathUtil.Deg2Rad,
                        InnerConeAngle = l.SpotAngle * 0.5f * (1 - l.SpotSoftness) * MathUtil.Deg2Rad,
                    },
                    _ => new LightBuilder.Point { Range = l.Range },
                };
                lb.Color = c;
                // glTF uses physical units (candela / lux). We keep the editor's neutral number and
                // scale it so Godot's importer lands close to light_energy == Intensity.
                lb.Intensity = l.Type == LightType.Directional ? l.Intensity : l.Intensity * 100f;
                lb.Name = safe;
                sb.AddLight(lb, created);
                break;
            }

            case EntityNode e:
            {
                created = Make(safe);
                var info = BaseInfo(n, "entity");
                info["classname"] = e.ClassName;
                created.Extras = Extras(info);
                sb.AddNode(created);
                break;
            }

            case PathNode p:
            {
                var info = BaseInfo(n, "path");
                info["purpose"] = p.Purpose;
                info["closed"] = p.Closed;
                info["road_width"] = p.RoadWidth;
                var pts = new JsonArray();
                foreach (var pt in p.Points) pts.Add(new JsonArray(pt.X, pt.Y, pt.Z));
                info["points"] = pts;
                var road = Meshers.BuildRoad(p);
                if (road.TriangleCount > 0)
                {
                    created = Make(col ? safe + "-col" : safe);
                    created.Extras = Extras(info);
                    sb.AddRigidMesh(ToMesh(road, safe), created);
                }
                else
                {
                    created = Make(safe);
                    created.Extras = Extras(info);
                    sb.AddNode(created);
                }
                break;
            }
        }

        if (created == null) return;
        var world = n.LocalMatrix * parentWorld;
        foreach (var child in n.Children) AddNodeRecursive(sb, child, created, world);
    }

    private static JsonObject BaseInfo(SceneNode n, string type)
    {
        var o = new JsonObject { ["type"] = type, ["id"] = n.Id.ToString(), ["name"] = n.Name };
        var tags = n.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tags.Length > 0) o["tags"] = new JsonArray(tags.Select(t => (JsonNode)t!).ToArray());
        if (n.Properties.Count > 0)
        {
            var props = new JsonObject();
            foreach (var kv in n.Properties) props[kv.Key] = kv.Value;
            o["properties"] = props;
        }
        return o;
    }

    private static JsonNode Extras(JsonObject info) => new JsonObject { ["bwck"] = info };

    // glTF (SharpGLTF) refuses duplicate node names, and so many engines key nodes by name: "Floor", "Floor 2"...
    private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);
    private string UniqueName(string name)
    {
        var n = name;
        for (int i = 2; !_usedNames.Add(n); i++) n = $"{name} {i}";
        return n;
    }

    private static string SafeName(string name)
    {
        var s = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == ' ' ? c : '_').ToArray()).Trim();
        return s.Length == 0 ? "node" : s;
    }

    // ------------------------------------------------------------------ meshes & materials

    private MESH ToMesh(MeshData data, string name)
    {
        var mesh = new MESH(name);
        foreach (var sub in data.SubMeshes)
        {
            if (sub.Indices.Count < 3) continue;
            var prim = mesh.UsePrimitive(sub.Material != null ? ModelMaterial(sub.Material) : SceneMaterial(sub.MaterialName));
            for (int i = 0; i + 2 < sub.Indices.Count; i += 3)
                prim.AddTriangle(V(data, sub.Indices[i]), V(data, sub.Indices[i + 1]), V(data, sub.Indices[i + 2]));
        }
        return mesh;
    }

    private static VERTEX V(MeshData d, int i) =>
        new(new VertexPositionNormal(d.Positions[i], d.Normals[i]), new VertexTexture1(d.UVs[i]));

    private MaterialBuilder SceneMaterial(string name)
    {
        var def = _scene.MaterialOrDefault(name);
        if (_materials.TryGetValue(def.Name, out var mb)) return mb;
        var c = def.Color.ToLinear();
        mb = new MaterialBuilder(def.Name)
            .WithMetallicRoughnessShader()
            .WithMetallicRoughness(def.Metallic, def.Roughness);
        var tex = _paths.Resolve(def.TexturePath);
        if (!string.IsNullOrEmpty(def.TexturePath) && File.Exists(tex))
            mb.WithBaseColor(new SharpGLTF.Memory.MemoryImage(tex), new Vector4(c, def.Opacity));
        else
        {
            if (!string.IsNullOrEmpty(def.TexturePath)) _warnings.Add($"Texture not found for material '{def.Name}': {def.TexturePath}");
            mb.WithBaseColor(new Vector4(c, def.Opacity));
        }
        if (def.Opacity < 0.999f) mb.WithAlpha(SharpGLTF.Materials.AlphaMode.BLEND);
        if (def.Emission > 0) mb.WithEmissive(c * MathF.Min(1, def.Emission));
        _materials[def.Name] = mb;
        return mb;
    }

    private MaterialBuilder ModelMaterial(MeshMaterial m)
    {
        if (_modelMaterials.TryGetValue(m, out var mb)) return mb;
        mb = new MaterialBuilder(m.Name).WithMetallicRoughnessShader().WithMetallicRoughness(m.Metallic, m.Roughness);
        if (m.TextureBytes != null) mb.WithBaseColor(new SharpGLTF.Memory.MemoryImage(m.TextureBytes), m.BaseColor);
        else if (m.TexturePath != null && File.Exists(m.TexturePath)) mb.WithBaseColor(new SharpGLTF.Memory.MemoryImage(m.TexturePath), m.BaseColor);
        else mb.WithBaseColor(m.BaseColor);
        if (m.AlphaMode == MeshAlphaMode.Blend) mb.WithAlpha(SharpGLTF.Materials.AlphaMode.BLEND);
        else if (m.AlphaMode == MeshAlphaMode.Mask) mb.WithAlpha(SharpGLTF.Materials.AlphaMode.MASK, m.AlphaCutoff);
        if (m.DoubleSided) mb.WithDoubleSide(true);
        if (m.Emissive != Vector3.Zero) mb.WithEmissive(m.Emissive);
        _modelMaterials[m] = mb;
        return mb;
    }

    // ------------------------------------------------------------------ extras

    private JsonNode BuildSceneExtras()
    {
        var env = _scene.Environment;
        var props = new JsonObject();
        foreach (var kv in _scene.Properties) props[kv.Key] = kv.Value;
        var sun = env.SunDirection;
        return new JsonObject
        {
            ["bwck"] = new JsonObject
            {
                ["format"] = "bwck-map",
                ["version"] = Scene.CurrentFormatVersion,
                ["name"] = _scene.Name,
                ["properties"] = props,
                ["environment"] = new JsonObject
                {
                    ["sky_mode"] = env.SkyMode.ToString().ToLowerInvariant(),
                    ["sky_top"] = env.SkyTopColor.ToHex(),
                    ["sky_horizon"] = env.SkyHorizonColor.ToHex(),
                    ["ground"] = env.GroundColor.ToHex(),
                    ["sky_texture"] = env.SkyTexturePath,
                    ["sun_enabled"] = env.SunEnabled,
                    ["sun_color"] = env.SunColor.ToHex(),
                    ["sun_intensity"] = env.SunIntensity,
                    ["sun_azimuth"] = env.SunAzimuth,
                    ["sun_elevation"] = env.SunElevation,
                    ["sun_direction"] = new JsonArray(sun.X, sun.Y, sun.Z),
                    ["sun_shadows"] = env.SunShadows,
                    ["ambient_color"] = env.AmbientColor.ToHex(),
                    ["ambient_intensity"] = env.AmbientIntensity,
                    ["fog_mode"] = env.FogMode.ToString().ToLowerInvariant(),
                    ["fog_color"] = env.FogColor.ToHex(),
                    ["fog_start"] = env.FogStart,
                    ["fog_end"] = env.FogEnd,
                    ["fog_density"] = env.FogDensity,
                    ["exposure"] = env.Exposure,
                },
            },
        };
    }

    /// <summary>Flat JSON list of every non-geometry object with world transforms (for engines that skip glTF extras).</summary>
    private JsonObject BuildSidecar()
    {
        var list = new JsonArray();
        foreach (var n in _scene.AllNodes().Where(n => n.IsEffectivelyVisible))
        {
            JsonObject? info = n switch
            {
                EntityNode e => BaseInfo(e, "entity").Also(o => o["classname"] = e.ClassName),
                LightNode l => BaseInfo(l, "light").Also(o =>
                {
                    o["light_type"] = l.Type.ToString().ToLowerInvariant(); o["color"] = l.Color.ToHex();
                    o["intensity"] = l.Intensity; o["range"] = l.Range; o["spot_angle"] = l.SpotAngle; o["cast_shadows"] = l.CastShadows;
                }),
                ModelNode m => BaseInfo(m, "model").Also(o => { o["asset"] = m.AssetPath; o["collision"] = m.Collision.ToString().ToLowerInvariant(); }),
                PathNode p => BaseInfo(p, "path").Also(o =>
                {
                    o["purpose"] = p.Purpose; o["closed"] = p.Closed;
                    var w = p.WorldMatrix;
                    o["world_points"] = new JsonArray(p.Points.Select(pt => { var v = Vector3.Transform(pt, w); return (JsonNode)new JsonArray(v.X, v.Y, v.Z); }).ToArray());
                }),
                BrushNode b when b.Role == BrushRole.Trigger => BaseInfo(b, "trigger").Also(o =>
                {
                    var bb = b.WorldBounds();
                    o["bounds_min"] = new JsonArray(bb.Min.X, bb.Min.Y, bb.Min.Z);
                    o["bounds_max"] = new JsonArray(bb.Max.X, bb.Max.Y, bb.Max.Z);
                }),
                _ => null,
            };
            if (info == null) continue;
            var wm = n.WorldMatrix;
            Matrix4x4.Decompose(wm, out var s, out var q, out var t);
            info["position"] = new JsonArray(t.X, t.Y, t.Z);
            info["rotation_quat"] = new JsonArray(q.X, q.Y, q.Z, q.W);
            info["scale"] = new JsonArray(s.X, s.Y, s.Z);
            info["parent"] = n.Parent?.Id.ToString();
            list.Add(info);
        }
        return new JsonObject
        {
            ["format"] = "bwck-entities",
            ["version"] = 1,
            ["map"] = _scene.Name,
            ["environment"] = BuildSceneExtras()["bwck"]!["environment"]!.DeepClone(),
            ["objects"] = list,
        };
    }
}

internal static class JsonExt
{
    public static JsonObject Also(this JsonObject o, Action<JsonObject> a) { a(o); return o; }
}
