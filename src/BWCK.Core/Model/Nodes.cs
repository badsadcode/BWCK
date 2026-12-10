using System.ComponentModel;
using System.Numerics;
using System.Text.Json.Serialization;
using BWCK.Core.Geometry;

namespace BWCK.Core.Model;

/// <summary>What a brush means to the game.</summary>
public enum BrushRole
{
    /// <summary>Visible geometry with collision.</summary>
    Solid,
    /// <summary>Visible, no collision (decals, foliage cards, ceiling details...).</summary>
    VisualOnly,
    /// <summary>Invisible collision ("clip" / "player clip").</summary>
    CollisionOnly,
    /// <summary>Invisible volume that fires events (exported as an Area3D in Godot).</summary>
    Trigger,
    /// <summary>Visible volume of water/liquid (exported with metadata so the game can add buoyancy).</summary>
    Liquid,
}

/// <summary>A convex CSG brush. Its geometry is stored in local space; the node transform places it.</summary>
public sealed class BrushNode : SceneNode
{
    public BrushNode() { Name = "Brush"; }

    [Browsable(false)]
    public Brush Brush { get; set; } = new();

    [Category("Brush"), Description("Solid = visible + collision. Trigger/Clip volumes are invisible in game.")]
    public BrushRole Role { get; set; } = BrushRole.Solid;

    [Category("Brush"), DisplayName("Material (all faces)"), MaterialName]
    [Description("Setting this applies the material to every face of the brush.")]
    [JsonIgnore]
    public string AllFacesMaterial
    {
        get
        {
            var first = Brush.Faces.FirstOrDefault()?.Material ?? "";
            return Brush.Faces.All(f => f.Material == first) ? first : "(mixed)";
        }
        set
        {
            if (string.IsNullOrEmpty(value) || value == "(mixed)") return;
            foreach (var f in Brush.Faces) f.Material = value;
        }
    }

    [JsonIgnore, Browsable(false)]
    public override string TypeLabel => "Brush";

    public override Bounds LocalBounds() => Brush.LocalBounds();
}

/// <summary>How the game should build collision for an imported model.</summary>
public enum ModelCollision
{
    None,
    /// <summary>Exact triangle mesh (static geometry).</summary>
    Trimesh,
    /// <summary>Convex hull (cheap, good for props).</summary>
    Convex,
    /// <summary>Bounding box.</summary>
    Box,
}

/// <summary>An external model file (GLB/glTF/OBJ) placed in the map.</summary>
public sealed class ModelNode : SceneNode
{
    public ModelNode() { Name = "Model"; }

    [Category("Model"), DisplayName("File"), AssetPath("Models|*.glb;*.gltf;*.obj")]
    [Description("Path relative to the project folder.")]
    public string AssetPath { get; set; } = "";

    [Category("Model")]
    public ModelCollision Collision { get; set; } = ModelCollision.Trimesh;

    [Category("Model"), DisplayName("Cast shadows")]
    public bool CastShadows { get; set; } = true;

    [Category("Model"), DisplayName("Tint"), Description("Multiplied with the model's own colors in the editor and exported as metadata.")]
    public ColorRgb Tint { get; set; } = ColorRgb.White;

    /// <summary>Filled in by the editor once the model file has been loaded; used for picking and bounds.</summary>
    [JsonIgnore, Browsable(false)]
    public Bounds? CachedModelBounds { get; set; }

    public override Bounds LocalBounds() => CachedModelBounds ?? new Bounds(new Vector3(-0.5f), new Vector3(0.5f));
}

public enum LightType { Point, Spot, Directional }

/// <summary>A light source. Exported as KHR_lights_punctual so most engines import it natively.</summary>
public sealed class LightNode : SceneNode
{
    public LightNode() { Name = "Light"; }

    [Category("Light")]
    public LightType Type { get; set; } = LightType.Point;

    [Category("Light")]
    public ColorRgb Color { get; set; } = ColorRgb.Parse("#fff1d6");

    [Category("Light"), Range(0, 100), Description("Editor/engine-neutral brightness. Point/spot ≈ Godot light_energy.")]
    public float Intensity { get; set; } = 1.5f;

    [Category("Light"), Range(0.1, 500), Description("Attenuation radius in meters (point/spot).")]
    public float Range { get; set; } = 10f;

    [Category("Light"), DisplayName("Spot angle (°)"), Range(1, 179)]
    public float SpotAngle { get; set; } = 45f;

    [Category("Light"), DisplayName("Spot softness"), Range(0, 1)]
    public float SpotSoftness { get; set; } = 0.2f;

    [Category("Light"), DisplayName("Cast shadows")]
    public bool CastShadows { get; set; } = true;

    /// <summary>Lights shine along their local -Z axis (glTF/Godot convention).</summary>
    [JsonIgnore, Browsable(false)]
    public Vector3 WorldDirection => Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, WorldMatrix));

    public override Bounds LocalBounds() => new(new Vector3(-0.2f), new Vector3(0.2f));
}

/// <summary>
/// A game object marker: player start, spawn point, pickup, vehicle... The class name and the custom
/// properties are defined by the project's entity definitions file, so any game can bring its own.
/// An entity can also own brushes (children), like Quake "brush entities" (doors, platforms...).
/// </summary>
public sealed class EntityNode : SceneNode
{
    public EntityNode() { Name = "Entity"; }

    [Category("Entity"), DisplayName("Class"), EntityClass]
    public string ClassName { get; set; } = "info_null";

    [JsonIgnore, Browsable(false)]
    public override string TypeLabel => ClassName;

    /// <summary>Set by the editor from the entity definition so bounds match the definition's size.</summary>
    [JsonIgnore, Browsable(false)]
    public Bounds? DefinitionBounds { get; set; }

    public override Bounds LocalBounds() => DefinitionBounds ?? new Bounds(new Vector3(-0.25f), new Vector3(0.25f));
}

/// <summary>
/// A polyline / route: roads, AI waypoints, patrol routes, rails, rivers.
/// Points are in local space. Exported as metadata plus an optional debug line mesh.
/// </summary>
public sealed class PathNode : SceneNode
{
    public PathNode() { Name = "Path"; }

    [Browsable(false)]
    public List<Vector3> Points { get; set; } = new();

    [Category("Path"), Description("Connect the last point back to the first.")]
    public bool Closed { get; set; }

    [Category("Path"), Description("What this path is for; exported so the game can interpret it (road, waypoints, rail...).")]
    public string Purpose { get; set; } = "waypoints";

    [Category("Path"), DisplayName("Road width"), Range(0, 50), Description("If > 0, a flat road strip of this width is generated along the path.")]
    public float RoadWidth { get; set; }

    [Category("Path"), DisplayName("Road material"), MaterialName]
    public string RoadMaterial { get; set; } = "asphalt";

    public override Bounds LocalBounds()
    {
        var b = Bounds.Empty;
        foreach (var p in Points) b.Encapsulate(p);
        if (b.IsEmpty) return new Bounds(new Vector3(-0.25f), new Vector3(0.25f));
        return b.Expanded(MathF.Max(0.25f, RoadWidth * 0.5f));
    }
}

/// <summary>
/// Note flavours. <see cref="Placeholder"/> is "put something here": its position, facing (rotation),
/// area size, <see cref="NoteNode.Wants"/> and custom properties tell a collaborator exactly what to build.
/// </summary>
public enum NoteKind { Note, Todo, Question, Idea, Issue, Placeholder }

/// <summary>
/// A sticky note in the level: a message between level designers (human or AI). A point note when
/// <see cref="Size"/> is zero, otherwise an area (box centered on the node). Editor-only: never exported
/// to the game, but always listed first in the map's AI brief (.brief.md).
/// </summary>
public sealed class NoteNode : SceneNode
{
    public NoteNode() { Name = "Note"; }

    [Category("Note"), Multiline, Description("What should happen here. Read by humans and by AI collaborators.")]
    public string Text { get; set; } = "";

    [Category("Note")]
    public NoteKind Kind { get; set; } = NoteKind.Note;

    [Category("Note"), DisplayName("Wants here"), Description("For placeholders: what should be placed, e.g. \"enemy: sniper\", \"ladder\", \"health pack\". Facing = the node's rotation (arrow).")]
    public string Wants { get; set; } = "";

    [Category("Note"), Description("Who wrote it (e.g. Tom, Sage, Noor).")]
    public string Author { get; set; } = "";

    [Category("Note"), Description("Resolved notes are drawn faded and listed separately.")]
    public bool Done { get; set; }

    [Category("Note"), DisplayName("Area size (m)"), Description("0 0 0 = point note. Otherwise the note covers a box of this size.")]
    public Vector3 Size { get; set; }

    [JsonIgnore, Browsable(false)]
    public bool IsArea => Size.X > 0.01f || Size.Y > 0.01f || Size.Z > 0.01f;

    [JsonIgnore, Browsable(false)]
    public override string TypeLabel => (Kind == NoteKind.Placeholder && Wants.Length > 0 ? "wants " + Wants : Kind.ToString().ToLowerInvariant()) + (Done ? " ✓" : "");

    [JsonIgnore, Browsable(false)]
    public ColorRgb KindColor => Kind switch
    {
        NoteKind.Todo => ColorRgb.Parse("#ffb020"),
        NoteKind.Question => ColorRgb.Parse("#40b0ff"),
        NoteKind.Idea => ColorRgb.Parse("#b070ff"),
        NoteKind.Issue => ColorRgb.Parse("#ff4040"),
        NoteKind.Placeholder => ColorRgb.Parse("#40e0a0"),
        _ => ColorRgb.Parse("#ffe060"),
    };

    public override Bounds LocalBounds() => IsArea ? new Bounds(-Size * 0.5f, Size * 0.5f) : PinBounds();

    /// <summary>The clickable "pin" (local space): at the origin for point notes, on top of the box for areas.</summary>
    public Bounds PinBounds()
    {
        var baseY = IsArea ? Size.Y * 0.5f : 0f;
        return new Bounds(new Vector3(-0.2f, baseY, -0.2f), new Vector3(0.2f, baseY + 1.2f, 0.2f));
    }
}
