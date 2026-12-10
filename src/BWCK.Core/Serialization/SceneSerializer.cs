using System.Text.Json;
using System.Text.Json.Serialization;
using BWCK.Core.Model;

namespace BWCK.Core.Serialization;

/// <summary>
/// Reads/writes the native map format (.bwmap): human-readable, diff-friendly JSON.
/// See docs/FORMAT.md for the schema.
/// </summary>
public static class SceneSerializer
{
    public const string Extension = ".bwmap";

    public static readonly JsonSerializerOptions Options = CreateOptions(indented: true);
    private static readonly JsonSerializerOptions CompactOptions = CreateOptions(indented: false);

    private static JsonSerializerOptions CreateOptions(bool indented)
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = indented,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        o.Converters.Add(new Vector3Converter());
        o.Converters.Add(new Vector3dConverter());
        o.Converters.Add(new Plane3dConverter());
        o.Converters.Add(new ColorRgbConverter());
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }

    public static string Serialize(Scene scene) => JsonSerializer.Serialize(scene, Options);

    public static Scene Deserialize(string json)
    {
        var scene = JsonSerializer.Deserialize<Scene>(json, Options) ?? throw new InvalidDataException("Empty map file");
        if (scene.FormatVersion > Scene.CurrentFormatVersion)
            throw new InvalidDataException($"Map was saved by a newer editor (format {scene.FormatVersion}).");
        scene.Root ??= new GroupNode { Name = "World" };
        scene.Root.FixupParents();
        scene.Materials ??= MaterialDef.CreateDefaults();
        return scene;
    }

    public static void Save(Scene scene, string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(scene));
        File.Move(tmp, path, overwrite: true); // atomic-ish: never leave a half-written map behind
    }

    public static Scene Load(string path) => Deserialize(File.ReadAllText(path));

    // ---- node snapshots (undo, clipboard, duplicate) ----

    /// <summary>Serializes a node including its whole subtree.</summary>
    public static string SerializeNode(SceneNode node) => JsonSerializer.Serialize(node, CompactOptions);

    /// <summary>Serializes a node WITHOUT its children (for property-only undo snapshots).</summary>
    public static string SerializeNodeShallow(SceneNode node)
    {
        var children = node.Children;
        node.Children = new List<SceneNode>();
        try { return JsonSerializer.Serialize(node, CompactOptions); }
        finally { node.Children = children; }
    }

    public static SceneNode DeserializeNode(string json)
    {
        var node = JsonSerializer.Deserialize<SceneNode>(json, CompactOptions) ?? throw new InvalidDataException("Bad node data");
        node.FixupParents();
        return node;
    }

    /// <summary>Deep copy with fresh ids (for duplicate/paste).</summary>
    public static SceneNode CloneWithNewIds(SceneNode node)
    {
        var copy = DeserializeNode(SerializeNode(node));
        foreach (var n in copy.SelfAndDescendants()) n.Id = Guid.NewGuid();
        return copy;
    }

    public static string SerializeObject<T>(T value) => JsonSerializer.Serialize(value, CompactOptions);
    public static T DeserializeObject<T>(string json) => JsonSerializer.Deserialize<T>(json, CompactOptions)!;
}
