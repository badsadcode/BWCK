using System;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using BWCK.Core.Blueprints;
using BWCK.Core.Model;

namespace BWCK.Generator.Bwck;

/// <summary>
/// The blueprint side of the generator: <c>{"type": "generated", "preset": "dungeon", "seed": 7, ...}</c>.
/// Any <see cref="GeneratorSettings"/> property can be given by name in camelCase (<c>mapSize</c>, <c>storeys</c>,
/// <c>combat</c>, <c>wallThickness</c>…); <c>"settings": {"arch_style": "gothic"}</c> sets the generator's own
/// settings by name. Call <see cref="Register"/> once at startup (the CLI and the editor do).
/// </summary>
public static class BlueprintGenerator
{
    public static void Register() => BlueprintBuilder.Generator = Build;

    private static readonly string[] BlueprintKeys = { "type", "name", "pos", "yaw", "tags", "props", "note", "settings" };

    public static GroupNode Build(JsonObject o, Scene scene) => LevelGenerator.GenerateGroup(Settings(o), scene);

    public static GeneratorSettings Settings(JsonObject o)
    {
        var s = new GeneratorSettings();
        foreach (var (key, value) in o)
        {
            if (Array.IndexOf(BlueprintKeys, key) >= 0 || value == null) continue;
            var p = typeof(GeneratorSettings).GetProperty(key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p == null || !p.CanWrite || p.Name == nameof(GeneratorSettings.Extra))
                throw new BlueprintException($"generated: unknown setting '{key}' (put generator settings in \"settings\")");
            var text = value.ToString();
            try
            {
                p.SetValue(s, p.PropertyType.IsEnum ? Enum.Parse(p.PropertyType, text, true)
                    : Convert.ChangeType(text, p.PropertyType, CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidCastException)
            {
                throw new BlueprintException($"generated: bad value '{text}' for '{key}'");
            }
        }
        if (o["settings"] is JsonObject extra)
            foreach (var (k, v) in extra)
                s.Extra[k] = v is JsonValue jv && jv.TryGetValue<double>(out var d) ? d
                    : v is JsonValue jb && jb.TryGetValue<bool>(out var b) ? b
                    : (object)(v?.ToString() ?? "");
        return s;
    }
}
