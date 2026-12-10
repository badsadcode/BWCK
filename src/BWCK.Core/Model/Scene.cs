using System.ComponentModel;
using System.Numerics;
using System.Text.Json.Serialization;

namespace BWCK.Core.Model;

public enum SkyMode { Gradient, SolidColor, Panorama }
public enum FogMode { Off, Linear, Exponential }

/// <summary>World / environment settings: sky, sun, ambient light, fog. Exported to the engine (Godot: WorldEnvironment + DirectionalLight3D).</summary>
public sealed class EnvironmentSettings
{
    [Category("Sky"), DisplayName("Sky mode")]
    public SkyMode SkyMode { get; set; } = SkyMode.Gradient;

    [Category("Sky"), DisplayName("Zenith color")]
    public ColorRgb SkyTopColor { get; set; } = ColorRgb.Parse("#3d6fb8");

    [Category("Sky"), DisplayName("Horizon color")]
    public ColorRgb SkyHorizonColor { get; set; } = ColorRgb.Parse("#b9d3ea");

    [Category("Sky"), DisplayName("Ground color")]
    public ColorRgb GroundColor { get; set; } = ColorRgb.Parse("#5b5348");

    [Category("Sky"), DisplayName("Panorama"), AssetPath("Images|*.png;*.jpg;*.jpeg;*.hdr")]
    [Description("Equirectangular sky image (used when Sky mode = Panorama).")]
    public string SkyTexturePath { get; set; } = "";

    [Category("Sun"), DisplayName("Sun enabled")]
    public bool SunEnabled { get; set; } = true;

    [Category("Sun"), DisplayName("Sun color")]
    public ColorRgb SunColor { get; set; } = ColorRgb.Parse("#fff4e0");

    [Category("Sun"), DisplayName("Sun intensity"), Range(0, 10)]
    public float SunIntensity { get; set; } = 1.2f;

    [Category("Sun"), DisplayName("Azimuth (°)"), Range(0, 360), Description("0 = north (-Z), 90 = east (+X).")]
    public float SunAzimuth { get; set; } = 135f;

    [Category("Sun"), DisplayName("Elevation (°)"), Range(-10, 90)]
    public float SunElevation { get; set; } = 50f;

    [Category("Sun"), DisplayName("Shadows")]
    public bool SunShadows { get; set; } = true;

    [Category("Ambient"), DisplayName("Ambient color")]
    public ColorRgb AmbientColor { get; set; } = ColorRgb.Parse("#9fb4cc");

    [Category("Ambient"), DisplayName("Ambient intensity"), Range(0, 4)]
    public float AmbientIntensity { get; set; } = 0.45f;

    [Category("Fog"), DisplayName("Fog")]
    public FogMode FogMode { get; set; } = FogMode.Off;

    [Category("Fog"), DisplayName("Fog color")]
    public ColorRgb FogColor { get; set; } = ColorRgb.Parse("#b9c7d6");

    [Category("Fog"), DisplayName("Fog start (m)"), Range(0, 10000)]
    public float FogStart { get; set; } = 30f;

    [Category("Fog"), DisplayName("Fog end (m)"), Range(0, 20000)]
    public float FogEnd { get; set; } = 400f;

    [Category("Fog"), DisplayName("Fog density"), Range(0, 1)]
    public float FogDensity { get; set; } = 0.01f;

    [Category("Camera"), DisplayName("Exposure"), Range(0.05, 8)]
    public float Exposure { get; set; } = 1f;

    [JsonIgnore, Browsable(false)]
    public Vector3 SunDirection => MathUtil.SunDirection(SunAzimuth, SunElevation);

    public EnvironmentSettings Clone() => (EnvironmentSettings)MemberwiseClone();
}

/// <summary>Map-wide export options, saved with the map so re-exporting is one keypress.</summary>
public sealed class ExportSettings
{
    [Category("Export"), DisplayName("Output file"), Description("Where File ▸ Export writes the .glb (relative to the map file).")]
    public string OutputPath { get; set; } = "";

    [Category("Export"), DisplayName("Merge brushes"), Description("Combine all world brushes into one mesh per material (fewer draw calls). Brush entities stay separate.")]
    public bool MergeBrushes { get; set; } = true;

    [Category("Export"), DisplayName("Embed models"), Description("Copy model geometry into the .glb. Otherwise only a reference (path in metadata) is written and the engine instances its own asset.")]
    public bool EmbedModels { get; set; } = false;

    [Category("Export"), DisplayName("Godot collision suffixes"), Description("Name collision meshes with -col / -colonly so Godot generates StaticBody3D automatically.")]
    public bool GodotCollisionSuffixes { get; set; } = true;

    [Category("Export"), DisplayName("Write JSON sidecar"), Description("Also write <name>.entities.json with every entity/light/path for engines that don't read glTF extras.")]
    public bool WriteJsonSidecar { get; set; } = true;

    [Category("Collaboration"), DisplayName("Write AI brief on save"), Description("Write <map>.brief.md next to the map on every save: a readable summary (notes first) for AI collaborators.")]
    public bool WriteBrief { get; set; } = true;
}

/// <summary>The whole map document.</summary>
public sealed class Scene
{
    public const int CurrentFormatVersion = 1;

    [Browsable(false)]
    public int FormatVersion { get; set; } = CurrentFormatVersion;

    [Category("Map")]
    public string Name { get; set; } = "Untitled";

    [Category("Map"), Description("Free text for whoever opens this map next.")]
    public string Description { get; set; } = "";

    public EnvironmentSettings Environment { get; set; } = new();
    public ExportSettings Export { get; set; } = new();
    public List<MaterialDef> Materials { get; set; } = MaterialDef.CreateDefaults();

    /// <summary>Map-level custom properties (game mode, music track, ...).</summary>
    public Dictionary<string, string> Properties { get; set; } = new();

    /// <summary>Top-level nodes live under this root. The root itself is never exported or selectable.</summary>
    public GroupNode Root { get; set; } = new() { Name = "World" };

    public IEnumerable<SceneNode> AllNodes() => Root.Children.SelectMany(c => c.SelfAndDescendants());

    public SceneNode? FindNode(Guid id) => id == Root.Id ? Root : Root.SelfAndDescendants().FirstOrDefault(n => n.Id == id);

    public MaterialDef? FindMaterial(string name) => Materials.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    public MaterialDef MaterialOrDefault(string name) =>
        FindMaterial(name) ?? FindMaterial(MaterialDef.DefaultName) ?? new MaterialDef();

    /// <summary>Generates a unique node name like "Brush 12".</summary>
    public string UniqueName(string baseName)
    {
        var existing = new HashSet<string>(AllNodes().Select(n => n.Name));
        if (!existing.Contains(baseName)) return baseName;
        for (int i = 2; ; i++)
        {
            var candidate = $"{baseName} {i}";
            if (!existing.Contains(candidate)) return candidate;
        }
    }
}
