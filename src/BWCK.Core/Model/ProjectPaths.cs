namespace BWCK.Core.Model;

/// <summary>
/// Resolves asset paths. Maps store paths RELATIVE to the project root so a project folder can be moved
/// or shared. The project root is the nearest folder (walking up from the map) containing
/// <c>project.godot</c> (so paths line up with Godot's res://) or <c>bwck.project.json</c>; otherwise the map's folder.
/// </summary>
public sealed class ProjectPaths
{
    public static readonly string[] RootMarkers = { "project.godot", "bwck.project.json" };

    public string Root { get; }

    /// <summary>True when the root contains project.godot (res:// paths are meaningful).</summary>
    public bool IsGodotProject => File.Exists(Path.Combine(Root, "project.godot"));

    public ProjectPaths(string root) { Root = Path.GetFullPath(root); }

    public static ProjectPaths FromMapFile(string? mapPath)
    {
        if (string.IsNullOrEmpty(mapPath)) return new ProjectPaths(Environment.CurrentDirectory);
        var dir = Path.GetDirectoryName(Path.GetFullPath(mapPath))!;
        for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            if (RootMarkers.Any(m => File.Exists(Path.Combine(d.FullName, m))))
                return new ProjectPaths(d.FullName);
        return new ProjectPaths(dir);
    }

    /// <summary>Absolute path for a stored (relative or absolute) path.</summary>
    public string Resolve(string stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return "";
        if (stored.StartsWith("res://", StringComparison.OrdinalIgnoreCase)) stored = stored[6..];
        return Path.IsPathRooted(stored) ? stored : Path.GetFullPath(Path.Combine(Root, stored.Replace('/', Path.DirectorySeparatorChar)));
    }

    /// <summary>Converts an absolute path into the stored form (forward slashes, relative when inside the root).</summary>
    public string MakeRelative(string absolute)
    {
        var full = Path.GetFullPath(absolute);
        var rel = Path.GetRelativePath(Root, full);
        if (rel.StartsWith("..") || Path.IsPathRooted(rel)) return full.Replace('\\', '/');
        return rel.Replace('\\', '/');
    }

    /// <summary>Godot resource path for a stored path ("res://models/tree.glb").</summary>
    public string ToResPath(string stored)
    {
        if (stored.StartsWith("res://")) return stored;
        var rel = MakeRelative(Resolve(stored));
        return Path.IsPathRooted(rel) ? rel : "res://" + rel;
    }
}
