using System.ComponentModel;

namespace BWCK.Core.Model;

/// <summary>
/// A named surface in the map's material library. Brush faces and terrains reference materials by name.
/// Kept deliberately close to glTF's metallic-roughness model so export is lossless.
/// </summary>
public sealed class MaterialDef
{
    public const string DefaultName = "dev_grid";

    [Category("Material"), Description("Unique name. Brush faces refer to materials by this name.")]
    public string Name { get; set; } = DefaultName;

    [Category("Material"), DisplayName("Base color")]
    public ColorRgb Color { get; set; } = ColorRgb.White;

    [Category("Material"), DisplayName("Texture"), AssetPath("Images|*.png;*.jpg;*.jpeg;*.bmp;*.tga")]
    [Description("Albedo texture, relative to the project folder. Leave empty for a flat color.")]
    public string TexturePath { get; set; } = "";

    [Category("Material"), DisplayName("Dev grid"), Description("Draw a 1 m checker grid (handy while blocking out). Exported as a plain color.")]
    public bool DevGrid { get; set; }

    [Category("PBR"), Range(0, 1)]
    public float Roughness { get; set; } = 0.9f;

    [Category("PBR"), Range(0, 1)]
    public float Metallic { get; set; }

    [Category("PBR"), DisplayName("Emission strength"), Range(0, 20)]
    public float Emission { get; set; }

    [Category("PBR"), DisplayName("Opacity"), Range(0, 1)]
    public float Opacity { get; set; } = 1f;

    public MaterialDef Clone() => (MaterialDef)MemberwiseClone();

    public override string ToString() => Name;

    /// <summary>The starter material library of a new map.</summary>
    public static List<MaterialDef> CreateDefaults() => new()
    {
        new() { Name = DefaultName, Color = ColorRgb.Parse("#9aa0a8"), DevGrid = true },
        new() { Name = "dev_orange", Color = ColorRgb.Parse("#d9822b"), DevGrid = true },
        new() { Name = "dev_blue", Color = ColorRgb.Parse("#3b7dd8"), DevGrid = true },
        new() { Name = "concrete", Color = ColorRgb.Parse("#8c8c88") },
        new() { Name = "brick", Color = ColorRgb.Parse("#8a4b3a") },
        new() { Name = "wood", Color = ColorRgb.Parse("#8b6a43") },
        new() { Name = "grass", Color = ColorRgb.Parse("#4f7a35") },
        new() { Name = "asphalt", Color = ColorRgb.Parse("#3a3b3d") },
        new() { Name = "metal", Color = ColorRgb.Parse("#a9adb3"), Metallic = 1, Roughness = 0.4f },
        new() { Name = "glass", Color = ColorRgb.Parse("#a8d4e6"), Roughness = 0.05f, Opacity = 0.35f },
        new() { Name = "lamp", Color = ColorRgb.Parse("#fff2c4"), Emission = 4 },
        new() { Name = "trigger", Color = ColorRgb.Parse("#c050ff"), Opacity = 0.35f },
        new() { Name = "clip", Color = ColorRgb.Parse("#ff6060"), Opacity = 0.35f },
    };
}
