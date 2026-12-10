using BWCK.Core.Meshing;
using BWCK.Core.Model;
using BWCK.Core.Samples;
using BWCK.Core.Serialization;
using BWCK.IO;

// bwck-cli: tiny command-line front end for the BWCK core.
//   bwck-cli export <map.bwmap> [out.glb]   export like File > Export (uses the map's export settings)
//   bwck-cli demo <out.bwmap>               write the demo map
//   bwck-cli info <map.bwmap>               print a summary

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        bwck-cli export <map.bwmap> [out.glb]   Export a map to glTF (+ .entities.json sidecar)
        bwck-cli demo <out.bwmap>               Write the demo map
        bwck-cli info <map.bwmap>               Print a summary of a map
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
        default:
            throw new ArgumentException($"unknown command '{args[0]}'");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}
