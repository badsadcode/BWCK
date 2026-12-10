using System.Numerics;
using System.Text.Json;

namespace BWCK.Core.Model;

public enum EntityPropertyType { String, Float, Int, Bool, Color, Choice, Vector3 }

/// <summary>A property an entity class exposes in the inspector.</summary>
public sealed class EntityPropertyDef
{
    public string Name { get; set; } = "";
    public EntityPropertyType Type { get; set; } = EntityPropertyType.String;
    public string Default { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Allowed values when Type == Choice.</summary>
    public List<string> Choices { get; set; } = new();
}

/// <summary>
/// Describes one entity class (like a Quake FGD entry). Games ship their own list in
/// <c>bwck.entities.json</c> next to the project, so the editor never hard-codes game logic.
/// </summary>
public sealed class EntityClassDef
{
    public string ClassName { get; set; } = "";
    public string Category { get; set; } = "Misc";
    public string Description { get; set; } = "";
    /// <summary>Editor color "#RRGGBB".</summary>
    public string Color { get; set; } = "#40c0ff";
    /// <summary>Box size in meters (point entities). The box sits on the origin's floor when <see cref="OriginAtFeet"/> is true.</summary>
    public float[] Size { get; set; } = { 0.5f, 0.5f, 0.5f };
    public bool OriginAtFeet { get; set; }
    /// <summary>Brush entities (doors, triggers, platforms) own brush children instead of being a box.</summary>
    public bool IsBrushEntity { get; set; }
    /// <summary>Show a direction arrow (spawn points, cameras...).</summary>
    public bool ShowDirection { get; set; }
    public List<EntityPropertyDef> Properties { get; set; } = new();

    public ColorRgb EditorColor => ColorRgb.Parse(Color);

    public Bounds3 GetBounds()
    {
        var s = new Vector3(Size.ElementAtOrDefault(0), Size.ElementAtOrDefault(1), Size.ElementAtOrDefault(2));
        if (s.X <= 0) s = new Vector3(0.5f);
        var half = s * 0.5f;
        return OriginAtFeet ? new Bounds3(new Vector3(-half.X, 0, -half.Z), new Vector3(half.X, s.Y, half.Z)) : new Bounds3(-half, half);
    }

    public readonly record struct Bounds3(Vector3 Min, Vector3 Max);
}

/// <summary>The set of entity classes available in the current project.</summary>
public sealed class EntityDefinitions
{
    public const string FileName = "bwck.entities.json";

    public List<EntityClassDef> Classes { get; set; } = new();

    public EntityClassDef? Find(string className) =>
        Classes.FirstOrDefault(c => string.Equals(c.ClassName, className, StringComparison.OrdinalIgnoreCase));

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static EntityDefinitions Load(string path)
    {
        var defs = JsonSerializer.Deserialize<EntityDefinitions>(File.ReadAllText(path), JsonOptions) ?? new EntityDefinitions();
        return defs;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));

    /// <summary>Adds classes from <paramref name="other"/>, replacing ones with the same name.</summary>
    public void MergeFrom(EntityDefinitions other)
    {
        foreach (var c in other.Classes)
        {
            Classes.RemoveAll(x => string.Equals(x.ClassName, c.ClassName, StringComparison.OrdinalIgnoreCase));
            Classes.Add(c);
        }
    }

    /// <summary>A generic starter set that covers FPS and open-world games alike.</summary>
    public static EntityDefinitions CreateDefaults()
    {
        static EntityPropertyDef P(string name, EntityPropertyType t, string def, string desc = "", params string[] choices) =>
            new() { Name = name, Type = t, Default = def, Description = desc, Choices = choices.ToList() };

        return new EntityDefinitions
        {
            Classes =
            {
                new() { ClassName = "player_start", Category = "Player", Color = "#30e070", Size = new[] { 0.6f, 1.8f, 0.6f }, OriginAtFeet = true, ShowDirection = true,
                        Description = "Where the player spawns. Play mode starts here.",
                        Properties = { P("team", EntityPropertyType.String, "", "Optional team/faction") } },
                new() { ClassName = "spawn_point", Category = "Player", Color = "#60c060", Size = new[] { 0.6f, 1.8f, 0.6f }, OriginAtFeet = true, ShowDirection = true,
                        Description = "Respawn / multiplayer spawn.", Properties = { P("team", EntityPropertyType.String, "") } },
                new() { ClassName = "npc_spawn", Category = "AI", Color = "#e05050", Size = new[] { 0.6f, 1.8f, 0.6f }, OriginAtFeet = true, ShowDirection = true,
                        Properties = { P("npc_type", EntityPropertyType.String, "grunt"), P("count", EntityPropertyType.Int, "1"), P("hostile", EntityPropertyType.Bool, "true") } },
                new() { ClassName = "vehicle_spawn", Category = "Vehicles", Color = "#e0a030", Size = new[] { 2f, 1.5f, 4.5f }, OriginAtFeet = true, ShowDirection = true,
                        Description = "Spawns a vehicle. Drive preview can start here.",
                        Properties = { P("vehicle", EntityPropertyType.Choice, "car", "", "car", "truck", "bike", "boat", "heli"), P("locked", EntityPropertyType.Bool, "false"), P("color", EntityPropertyType.Color, "#c03030") } },
                new() { ClassName = "pickup", Category = "Items", Color = "#f0e040", Size = new[] { 0.5f, 0.5f, 0.5f },
                        Properties = { P("item", EntityPropertyType.String, "health"), P("amount", EntityPropertyType.Int, "25"), P("respawn_time", EntityPropertyType.Float, "30") } },
                new() { ClassName = "weapon", Category = "Items", Color = "#f08040", Size = new[] { 0.8f, 0.3f, 0.3f },
                        Properties = { P("weapon", EntityPropertyType.String, "shotgun"), P("ammo", EntityPropertyType.Int, "8") } },
                new() { ClassName = "audio_source", Category = "Audio", Color = "#40a0ff", Size = new[] { 0.4f, 0.4f, 0.4f },
                        Properties = { P("sound", EntityPropertyType.String, ""), P("volume_db", EntityPropertyType.Float, "0"), P("radius", EntityPropertyType.Float, "20"), P("loop", EntityPropertyType.Bool, "true") } },
                new() { ClassName = "camera_point", Category = "Cinematic", Color = "#a0a0ff", Size = new[] { 0.4f, 0.4f, 0.6f }, ShowDirection = true,
                        Properties = { P("fov", EntityPropertyType.Float, "70") } },
                new() { ClassName = "waypoint", Category = "AI", Color = "#ff60c0", Size = new[] { 0.3f, 0.3f, 0.3f },
                        Properties = { P("next", EntityPropertyType.String, "", "Name of the next waypoint"), P("wait", EntityPropertyType.Float, "0") } },
                new() { ClassName = "info_null", Category = "Misc", Color = "#c0c0c0", Size = new[] { 0.25f, 0.25f, 0.25f },
                        Description = "Generic marker the game can look up by name." },
                new() { ClassName = "trigger_volume", Category = "Logic", Color = "#c050ff", IsBrushEntity = true,
                        Description = "Brush entity: put trigger brushes inside. Fires 'target' when entered.",
                        Properties = { P("target", EntityPropertyType.String, ""), P("once", EntityPropertyType.Bool, "false"), P("filter", EntityPropertyType.Choice, "player", "", "player", "npc", "vehicle", "any") } },
                new() { ClassName = "teleporter", Category = "Logic", Color = "#30e0e0", IsBrushEntity = true,
                        Description = "Brush entity: entering its trigger brush moves the player to the teleport_destination whose targetname = target.",
                        Properties = { P("target", EntityPropertyType.String, "", "targetname of the destination"), P("keep_velocity", EntityPropertyType.Bool, "false") } },
                new() { ClassName = "teleport_destination", Category = "Logic", Color = "#30e0e0", Size = new[] { 0.6f, 1.8f, 0.6f }, OriginAtFeet = true, ShowDirection = true,
                        Description = "Where a teleporter sends you (facing = rotation).",
                        Properties = { P("targetname", EntityPropertyType.String, "") } },
                new() { ClassName = "func_door", Category = "Logic", Color = "#50a0ff", IsBrushEntity = true,
                        Description = "Brush entity that moves when triggered.",
                        Properties = { P("move", EntityPropertyType.Vector3, "0 3 0", "Offset when open (m)"), P("speed", EntityPropertyType.Float, "2"), P("locked", EntityPropertyType.Bool, "false") } },
                new() { ClassName = "func_platform", Category = "Logic", Color = "#50ffa0", IsBrushEntity = true,
                        Properties = { P("move", EntityPropertyType.Vector3, "0 4 0"), P("speed", EntityPropertyType.Float, "1.5"), P("wait", EntityPropertyType.Float, "2") } },
            },
        };
    }
}
