using System.IO.Compression;
using System.Numerics;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using BWCK.Core.Samples;
using BWCK.Rendering;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.Desktop;

// Headless render check: builds the sample map, renders every view kind to PNG.
var outDir = args.Length > 0 ? args[0] : "render-out";
Directory.CreateDirectory(outDir);
const int W = 960, H = 600;

var nws = new NativeWindowSettings { ClientSize = new OpenTK.Mathematics.Vector2i(64, 64), StartVisible = false, APIVersion = new Version(3, 3), Profile = OpenTK.Windowing.Common.ContextProfile.Core, Flags = OpenTK.Windowing.Common.ContextFlags.ForwardCompatible };
using var window = new NativeWindow(nws);
window.MakeCurrent();
Console.WriteLine($"GL: {GL.GetString(StringName.Renderer)} / {GL.GetString(StringName.Version)}");

// Offscreen target
int fbo = GL.GenFramebuffer(), color = GL.GenRenderbuffer(), depth = GL.GenRenderbuffer();
GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, W, H);
GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, W, H);
GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, color);
GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depth);
if (GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferErrorCode.FramebufferComplete) throw new Exception("FBO incomplete");

var scene = SampleMaps.CreateDemo();
var renderer = new SceneRenderer(new NoAssets());
var defs = EntityDefinitions.CreateDefaults();
foreach (var e in scene.AllNodes().OfType<EntityNode>())
    if (defs.Find(e.ClassName) is { } d) { var b = d.GetBounds(); e.DefinitionBounds = new BWCK.Core.Geometry.Bounds(b.Min, b.Max); }

var selection = scene.AllNodes().Where(n => n.Name == "Crate").ToList();
var views = new (string Name, Camera Cam, ViewMode Mode)[]
{
    ("persp_lit", new Camera { Position = new Vector3(14, 7, 16), Yaw = 40, Pitch = -18 }, ViewMode.Lit),
    ("persp_unlit", new Camera { Position = new Vector3(14, 7, 16), Yaw = 40, Pitch = -18 }, ViewMode.Unlit),
    ("persp_wire", new Camera { Position = new Vector3(14, 7, 16), Yaw = 40, Pitch = -18 }, ViewMode.Wireframe),
    ("shadows", new Camera { Position = new Vector3(-16, 9, -22), Yaw = -143, Pitch = -20 }, ViewMode.Lit),
    ("inside", new Camera { Position = new Vector3(0, 1.7f, 3.5f), Yaw = 0, Pitch = -5 }, ViewMode.Lit),
    ("top", new Camera { Kind = ViewKind.Top, Position = new Vector3(0, 0, 0), OrthoHalfHeight = 18 }, ViewMode.Wireframe),
    ("front", new Camera { Kind = ViewKind.Front, Position = new Vector3(0, 3, 0), OrthoHalfHeight = 10 }, ViewMode.Wireframe),
    ("side", new Camera { Kind = ViewKind.Side, Position = new Vector3(0, 3, 0), OrthoHalfHeight = 10 }, ViewMode.Wireframe),
};
foreach (var (name, cam, mode) in views)
{
    var settings = new RenderSettings { Mode = mode, EntityDefs = defs, Selection = selection, GridSize = 0.5f };
    var overlay = new OverlayBatch();
    if (name == "persp_lit")
    {
        var c = selection[0].WorldPosition;
        overlay.Arrow(c, c + Vector3.UnitX * 1.5f, 0.05f, new Vector4(1, 0.2f, 0.2f, 1), onTop: true);
        overlay.Arrow(c, c + Vector3.UnitY * 1.5f, 0.05f, new Vector4(0.2f, 1, 0.2f, 1), onTop: true);
        overlay.Arrow(c, c + Vector3.UnitZ * 1.5f, 0.05f, new Vector4(0.3f, 0.4f, 1, 1), onTop: true);
    }
    GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    renderer.Render(scene, cam, W, H, settings, overlay);
    GL.Finish();
    var err = GL.GetError();
    var px = new byte[W * H * 4];
    GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
    GL.ReadPixels(0, 0, W, H, PixelFormat.Rgba, PixelType.UnsignedByte, px);
    Png.Write(Path.Combine(outDir, name + ".png"), W, H, px, flipY: true);
    Console.WriteLine($"{name}: {sw.ElapsedMilliseconds} ms, {renderer.LastDrawCalls} draws, {renderer.LastTriangles} tris, glError={err}");
}
renderer.Dispose();

sealed class NoAssets : IRenderAssets
{
    public MeshData? GetModelMesh(ModelNode node) => null;
    public ImageData? LoadImage(string absolutePath) => null;
    public ImageData? DecodeImage(byte[] encoded) => null;
    public string ResolvePath(string stored) => stored;
}

static class Png
{
    public static void Write(string path, int w, int h, byte[] rgba, bool flipY)
    {
        using var fs = File.Create(path);
        fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        BE(ihdr, 0, w); BE(ihdr, 4, h); ihdr[8] = 8; ihdr[9] = 6;
        Chunk(fs, "IHDR", ihdr);
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true))
            for (int y = 0; y < h; y++)
            {
                z.WriteByte(0);
                int row = flipY ? h - 1 - y : y;
                z.Write(rgba, row * w * 4, w * 4);
            }
        Chunk(fs, "IDAT", ms.ToArray());
        Chunk(fs, "IEND", Array.Empty<byte>());
    }
    static void BE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, data.Length); s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type); s.Write(t); s.Write(data);
        uint crc = Crc(t, 0xFFFFFFFF); crc = Crc(data, crc) ^ 0xFFFFFFFF;
        var c = new byte[4]; BE(c, 0, (int)crc); s.Write(c);
    }
    static uint Crc(byte[] d, uint c)
    {
        foreach (var b in d) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
        return c;
    }
}
