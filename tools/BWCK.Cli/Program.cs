using BWCK.Core.Blueprints;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using BWCK.Core.Samples;
using BWCK.Core.Serialization;
using BWCK.IO;
using BWCK.Generator.Bwck;

// bwck-cli: tiny command-line front end for the BWCK core.
//   bwck-cli export <map.bwmap> [out.glb]   export like File > Export (uses the map's export settings)
//   bwck-cli demo <out.bwmap>               write the demo map
//   bwck-cli info <map.bwmap>               print a summary
//   bwck-cli describe <map.bwmap> [out.md]  AI-readable brief (notes, layout, entities...)
//   bwck-cli build <blueprint.json> <map.bwmap>  build a blueprint into a map (creates it or replaces the blueprint's group)
//   bwck-cli diff <old.bwmap> <new.bwmap>   what changed between two versions, in plain words
//   bwck-cli generate <preset> <seed> <out.bwmap> [key=value...]  built-in level generator

BlueprintGenerator.Register(); // "generated" blueprint items

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        bwck-cli export <map.bwmap> [out.glb]   Export a map to glTF (+ .entities.json sidecar)
        bwck-cli demo <out.bwmap>               Write the demo map
        bwck-cli info <map.bwmap>               Print a summary of a map
        bwck-cli describe <map.bwmap> [out.md]  Write an AI-readable brief (stdout if no out)
        bwck-cli build <blueprint.json> <map.bwmap>
                                                Build a blueprint into a map: creates the map, or replaces
                                                only the group a previous build made (hand edits elsewhere stay)
        bwck-cli diff <old.bwmap> <new.bwmap>   List what changed between two versions of a map
        bwck-cli generate <preset> <seed> <out.bwmap> [key=value...]
                                                Generate a level (presets: compact classic bunker fortress industrial
                                                compound techbase runekeep outpost grand facility complex dungeon
                                                wizard market arena ctf duel explore station). key=value sets any
                                                GeneratorSettings property (WallThickness=0.5, MapSize=80, Storeys=3,
                                                Combat=0.8...) or any generator setting by name (arch_style=gothic)
        """);
    return 0;
}

try
{
    switch (args[0])
    {
        case "export":
        {
            if (args.Length < 2) throw new ArgumentException("export needs a map path");
            var mapPath = Path.GetFullPath(args[1]);
            var scene = SceneSerializer.Load(mapPath);
            var paths = ProjectPaths.FromMapFile(mapPath);
            var output = args.Length > 2 ? Path.GetFullPath(args[2])
                : !string.IsNullOrWhiteSpace(scene.Export.OutputPath) ? paths.Resolve(scene.Export.OutputPath)
                : Path.ChangeExtension(mapPath, ".glb");
            var cache = new Dictionary<string, MeshData?>(StringComparer.OrdinalIgnoreCase);
            var exporter = new GltfExporter(scene, paths, m =>
            {
                var file = paths.Resolve(m.AssetPath);
                if (!cache.TryGetValue(file, out var mesh))
                {
                    try { mesh = File.Exists(file) ? ModelImporter.Load(file) : null; }
                    catch (Exception ex) { Console.Error.WriteLine($"warning: {m.AssetPath}: {ex.Message}"); mesh = null; }
                    cache[file] = mesh;
                }
                return mesh;
            });
            exporter.Export(output);
            foreach (var w in exporter.Warnings) Console.Error.WriteLine($"warning: {w}");
            Console.WriteLine($"Exported {output}");
            return 0;
        }
        case "demo":
        {
            if (args.Length < 2) throw new ArgumentException("demo needs an output path");
            SceneSerializer.Save(SampleMaps.CreateDemo(), Path.GetFullPath(args[1]));
            Console.WriteLine($"Wrote {args[1]}");
            return 0;
        }
        case "info":
        {
            if (args.Length < 2) throw new ArgumentException("info needs a map path");
            var scene = SceneSerializer.Load(Path.GetFullPath(args[1]));
            Console.WriteLine($"{scene.Name}: {scene.AllNodes().Count()} nodes, {scene.Materials.Count} materials");
            foreach (var g in scene.AllNodes().GroupBy(n => n.GetType().Name).OrderBy(g => g.Key))
                Console.WriteLine($"  {g.Key,-12} {g.Count()}");
            return 0;
        }
        case "diff":
        {
            if (args.Length < 3) throw new ArgumentException("diff needs two map paths: old and new");
            var changes = MapDiff.Compare(SceneSerializer.Load(Path.GetFullPath(args[1])), SceneSerializer.Load(Path.GetFullPath(args[2])));
            Console.WriteLine(MapDiff.Format(changes));
            return 0;
        }
        case "generate":
        {
            if (args.Length < 4) throw new ArgumentException("generate needs <preset> <seed> <out.bwmap>");
            if (!Enum.TryParse<GenPreset>(args[1], true, out var preset)) throw new ArgumentException($"unknown preset '{args[1]}'");
            var settings = new GeneratorSettings { Preset = preset, Seed = int.Parse(args[2]) };
            foreach (var kv in args.Skip(4))
            {
                var eq = kv.IndexOf('=');
                if (eq <= 0) throw new ArgumentException($"expected key=value, got '{kv}'");
                string key = kv[..eq], value = kv[(eq + 1)..];
                var prop = typeof(GeneratorSettings).GetProperty(key, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                if (prop != null && prop.CanWrite)
                    prop.SetValue(settings, prop.PropertyType.IsEnum ? Enum.Parse(prop.PropertyType, value, true)
                        : Convert.ChangeType(value, prop.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
                else settings.Extra[key] = double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d
                    : bool.TryParse(value, out var b) ? b : value;
            }
            var outPath = Path.GetFullPath(args[3]);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var scene = new Scene { Name = Path.GetFileNameWithoutExtension(outPath) };
            var group = LevelGenerator.GenerateGroup(settings, scene);
            scene.Root.AddChild(group);
            SceneSerializer.Save(scene, outPath);
            if (scene.Export.WriteBrief) File.WriteAllText(Path.ChangeExtension(outPath, ".brief.md"), MapDescriber.Describe(scene, outPath));
            var all = group.SelfAndDescendants().ToList();
            Console.WriteLine($"Generated {settings.PresetName} #{settings.Seed} in {sw.ElapsedMilliseconds} ms: {group.Children.Count} groups, " +
                $"{all.OfType<BrushNode>().Count()} brushes, {all.OfType<EntityNode>().Count()} entities, {all.OfType<LightNode>().Count()} lights -> {outPath}");
            return 0;
        }
        case "describe":
        {
            if (args.Length < 2) throw new ArgumentException("describe needs a map path");
            var mapPath = Path.GetFullPath(args[1]);
            var md = MapDescriber.Describe(SceneSerializer.Load(mapPath), mapPath);
            if (args.Length > 2) { File.WriteAllText(args[2], md); Console.WriteLine($"Wrote {args[2]}"); }
            else Console.Write(md);
            return 0;
        }
        case "build":
        {
            if (args.Length < 3) throw new ArgumentException("build needs a blueprint and a map path");
            var mapPath = Path.GetFullPath(args[2]);
            var scene = File.Exists(mapPath) ? SceneSerializer.Load(mapPath) : NewMap();
            var (group, warnings) = BlueprintBuilder.Apply(scene, File.ReadAllText(args[1]));
            foreach (var w in warnings) Console.Error.WriteLine($"warning: {w}");
            SceneSerializer.Save(scene, mapPath);
            File.WriteAllText(Path.ChangeExtension(mapPath, ".brief.md"), MapDescriber.Describe(scene, mapPath));
            Console.WriteLine($"Built '{group.Name}' ({group.SelfAndDescendants().Count() - 1} objects) into {mapPath}");
            return 0;
        }
        default:
            throw new ArgumentException($"unknown command '{args[0]}'");
    }
}
catch (Exception ex)
{
    // (BlueprintException messages already say which item is wrong.)
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static Scene NewMap()
{
    var s = new Scene { Name = "Untitled" };
    return s;
}
