using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using BWCK.IO;
using BWCK.Rendering;

namespace BWCK.Editor.Editor;

/// <summary>
/// Loads and caches model meshes and images for the current project. Implements the renderer's asset interface.
/// Failed loads are remembered (and reported once) so a missing file doesn't stall every frame.
/// </summary>
public sealed class AssetCache : IRenderAssets
{
    private readonly EditorDocument _doc;
    private readonly Dictionary<string, MeshData?> _meshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _meshTimes = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? LoadFailed;

    public AssetCache(EditorDocument doc) { _doc = doc; }

    public void Clear()
    {
        _meshes.Clear();
        _meshTimes.Clear();
    }

    public string ResolvePath(string stored) => _doc.Paths.Resolve(stored);

    public MeshData? GetModelMesh(ModelNode node)
    {
        if (string.IsNullOrWhiteSpace(node.AssetPath)) return null;
        var abs = ResolvePath(node.AssetPath);
        if (!_meshes.TryGetValue(abs, out var mesh))
        {
            mesh = null;
            try
            {
                if (File.Exists(abs))
                {
                    mesh = ModelImporter.Load(abs);
                    _meshTimes[abs] = File.GetLastWriteTimeUtc(abs);
                }
                else LoadFailed?.Invoke($"Model not found: {node.AssetPath}");
            }
            catch (Exception ex)
            {
                LoadFailed?.Invoke($"Could not load {node.AssetPath}: {ex.Message}");
            }
            _meshes[abs] = mesh;
        }
        if (mesh != null && node.CachedModelBounds == null) node.CachedModelBounds = mesh.ComputeBounds();
        return mesh;
    }

    /// <summary>Reloads models whose files changed on disk (hot reload when you re-export from Blender).</summary>
    public bool RefreshChanged()
    {
        bool any = false;
        foreach (var (path, time) in _meshTimes.ToList())
        {
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) != time)
            {
                _meshes.Remove(path);
                _meshTimes.Remove(path);
                any = true;
            }
        }
        if (any)
            foreach (var m in _doc.Scene.AllNodes().OfType<ModelNode>()) m.CachedModelBounds = null;
        return any;
    }

    public ImageData? LoadImage(string absolutePath)
    {
        if (!File.Exists(absolutePath)) return null;
        using var fs = File.OpenRead(absolutePath);
        return Decode(fs);
    }

    public ImageData? DecodeImage(byte[] encoded)
    {
        using var ms = new MemoryStream(encoded);
        return Decode(ms);
    }

    private static ImageData? Decode(Stream s)
    {
        try
        {
            var decoder = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            if (frame.Format != PixelFormats.Bgra32) frame = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = frame.PixelWidth, h = frame.PixelHeight;
            var px = new byte[w * h * 4];
            frame.CopyPixels(px, w * 4, 0);
            for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]); // BGRA → RGBA
            return new ImageData { Width = w, Height = h, Rgba = px };
        }
        catch
        {
            return null;
        }
    }
}
