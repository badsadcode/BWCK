using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using OpenTK.Graphics.OpenGL4;

namespace BWCK.Rendering;

/// <summary>What the renderer needs from the host application (asset loading is the host's business).</summary>
public interface IRenderAssets
{
    /// <summary>Loaded mesh for a model node, or null (not found / still loading).</summary>
    MeshData? GetModelMesh(ModelNode node);
    /// <summary>Decodes an image file to RGBA8 (top row first). Null on failure.</summary>
    ImageData? LoadImage(string absolutePath);
    /// <summary>Decodes an in-memory PNG/JPG to RGBA8. Null on failure.</summary>
    ImageData? DecodeImage(byte[] encoded);
    /// <summary>Stored (project relative) path → absolute path.</summary>
    string ResolvePath(string stored);
}

public enum ViewMode { Lit, Unlit, Wireframe }

/// <summary>Per-viewport render options.</summary>
public sealed class RenderSettings
{
    public ViewMode Mode { get; set; } = ViewMode.Lit;
    public bool ShowGrid { get; set; } = true;
    public float GridSize { get; set; } = 0.5f;
    public bool ShowHelpers { get; set; } = true;
    public bool ShowVolumes { get; set; } = true;
    public bool Shadows { get; set; } = true;
    public EntityDefinitions? EntityDefs { get; set; }
    public IReadOnlyCollection<SceneNode> Selection { get; set; } = Array.Empty<SceneNode>();
    public IReadOnlyCollection<(BrushNode Brush, int Face)> SelectedFaces { get; set; } = Array.Empty<(BrushNode, int)>();
    public SceneNode? Hovered { get; set; }
    /// <summary>Play mode hides editor-only helpers and invisible volumes.</summary>
    public bool GameView { get; set; }
}

/// <summary>
/// OpenGL 3.3 forward renderer for the editor viewports. One instance per GL context.
/// It renders the map roughly the way a game would (sun + punctual lights, shadows, sky, fog) — a preview,
/// not a promise of what any specific engine will show.
/// </summary>
public sealed partial class SceneRenderer : IDisposable
{
    private sealed class CachedMesh
    {
        public GpuMesh? Mesh;
        public GpuMesh? EdgeMesh; // line list stored as "triangle" indices pairs (drawn with PrimitiveType.Lines)
        public int Revision = -1;
        public Matrix4x4 World;
        public int LastFrame;
        public object? Source;
    }

    private readonly IRenderAssets _assets;
    private ShaderProgram? _lit, _depth, _color, _flat, _sky;
    private DynamicColorBuffer? _dyn;
    private int _emptyVao;
    private readonly Dictionary<Guid, CachedMesh> _nodeMeshes = new();
    private readonly Dictionary<MeshData, CachedMesh> _modelMeshes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _textures = new();
    private readonly OverlayBatch _helpers = new();
    private int _frame;
    private int _shadowFbo, _shadowTex;
    private const int ShadowSize = 2048;
    private Matrix4x4 _lightVP = Matrix4x4.Identity;
    private bool _initialized;
    private bool _currentIsOrtho;

    public SceneRenderer(IRenderAssets assets) { _assets = assets; }

    /// <summary>Statistics of the last frame (shown in the viewport corner).</summary>
    public int LastDrawCalls { get; private set; }
    public int LastTriangles { get; private set; }

    private void Init()
    {
        _lit = new ShaderProgram(Shaders.LitVertex, Shaders.LitFragment);
        _depth = new ShaderProgram(Shaders.DepthVertex, Shaders.DepthFragment);
        _color = new ShaderProgram(Shaders.ColorVertex, Shaders.ColorFragment);
        _flat = new ShaderProgram(Shaders.FlatVertex, Shaders.FlatFragment);
        _sky = new ShaderProgram(Shaders.SkyVertex, Shaders.SkyFragment);
        _dyn = new DynamicColorBuffer();
        _emptyVao = GL.GenVertexArray();

        _shadowTex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _shadowTex);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent24, ShadowSize, ShadowSize, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureCompareMode, (int)TextureCompareMode.CompareRefToTexture);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureCompareFunc, (int)DepthFunction.Lequal);
        _shadowFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _shadowTex, 0);
        GL.DrawBuffer(DrawBufferMode.None);
        GL.ReadBuffer(ReadBufferMode.None);
        _initialized = true;
    }

    // =====================================================================================
    // Frame
    // =====================================================================================

    public void Render(Scene scene, Camera cam, int width, int height, RenderSettings settings, OverlayBatch? overlay = null)
    {
        if (width <= 0 || height <= 0) return;
        GL.GetInteger(GetPName.FramebufferBinding, out int targetFbo);
        if (!_initialized) Init();
        _frame++;
        LastDrawCalls = 0; LastTriangles = 0;

        var env = scene.Environment;
        float aspect = width / (float)height;
        var view = cam.View;
        var proj = cam.Projection(aspect);
        bool wire = cam.IsOrtho || settings.Mode == ViewMode.Wireframe;
        _currentIsOrtho = cam.IsOrtho;
        bool lit = !wire && settings.Mode == ViewMode.Lit;
        var visible = CollectVisible(scene, settings);
        var selectedSet = settings.Selection as ISet<SceneNode> ?? new HashSet<SceneNode>(settings.Selection);
        var meshNodes = PrepareBatches(visible, selectedSet); // visible minus the brushes drawn through batches

        // ---- shadow pass
        bool shadows = lit && env.SunEnabled && env.SunShadows && settings.Shadows;
        if (shadows) RenderShadowMap(scene, cam, meshNodes);

        // ---- main pass
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        GL.Viewport(0, 0, width, height);
        GL.DepthMask(true);
        GL.ColorMask(true, true, true, true);
        if (cam.IsOrtho) GL.ClearColor(0.13f, 0.135f, 0.15f, 1f);
        else if (wire) GL.ClearColor(0.10f, 0.105f, 0.12f, 1f);
        else GL.ClearColor(0.2f, 0.2f, 0.22f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);
        GL.Disable(EnableCap.CullFace);
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

        if (!wire) DrawSky(scene, cam, view, proj);

        _helpers.Clear();
        if (cam.IsOrtho && settings.ShowGrid && !settings.GameView) Build2DGrid(cam, width, height, settings.GridSize);

        if (cam.IsOrtho)
        {
            // Grid behind everything.
            DrawColorBatch(_helpers.Lines, PrimitiveType.Lines, view, proj, depthTest: false);
            _helpers.Clear();
        }

        if (wire) DrawWireframe(scene, meshNodes, view, proj, settings, cam);
        else DrawShaded(scene, meshNodes, cam, view, proj, settings, lit, shadows);

        if (!cam.IsOrtho && settings.ShowGrid && !settings.GameView) Build3DGrid(cam, settings.GridSize);
        if (!settings.GameView) BuildHelpers(scene, visible, settings, cam, width, height);

        DrawColorBatch(_helpers.Triangles, PrimitiveType.Triangles, view, proj, depthTest: true);
        DrawColorBatch(_helpers.Lines, PrimitiveType.Lines, view, proj, depthTest: true);
        if (overlay != null)
        {
            DrawColorBatch(overlay.Triangles, PrimitiveType.Triangles, view, proj, depthTest: true);
            DrawColorBatch(overlay.Lines, PrimitiveType.Lines, view, proj, depthTest: true);
        }
        DrawColorBatch(_helpers.OnTopTriangles, PrimitiveType.Triangles, view, proj, depthTest: false);
        DrawColorBatch(_helpers.OnTopLines, PrimitiveType.Lines, view, proj, depthTest: false);
        if (overlay != null)
        {
            GL.Clear(ClearBufferMask.DepthBufferBit); // gizmos: self-occluding but above the scene
            DrawColorBatch(overlay.OnTopTriangles, PrimitiveType.Triangles, view, proj, depthTest: true);
            DrawColorBatch(overlay.OnTopLines, PrimitiveType.Lines, view, proj, depthTest: false);
        }

        GL.BindVertexArray(0);
        GL.UseProgram(0);
        GL.DepthMask(true);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        EvictUnused();
    }

    private static List<SceneNode> CollectVisible(Scene scene, RenderSettings settings)
    {
        // One walk that skips hidden subtrees (IsEffectivelyVisible per node re-walks the parent chain).
        var list = new List<SceneNode>();
        bool hideVolumes = settings.GameView || !settings.ShowVolumes;
        void Visit(SceneNode n)
        {
            if (!n.Visible) return;
            if (!(hideVolumes && n is BrushNode { Role: BrushRole.Trigger or BrushRole.CollisionOnly })) list.Add(n);
            foreach (var c in n.Children) Visit(c);
        }
        foreach (var c in scene.Root.Children) Visit(c);
        return list;
    }

    // =====================================================================================
    // Shaded (Lit / Unlit) pass
    // =====================================================================================

    private readonly struct DrawItem
    {
        public readonly GpuMesh Mesh;
        public readonly GpuMesh.Range Range;
        public readonly Matrix4x4 World;
        public readonly Vector4 Color;
        public readonly int Texture;
        public readonly bool DevGrid;
        public readonly Vector3 Emissive;
        public readonly float Tint;
        public readonly float Distance;
        public readonly MeshAlphaMode Alpha;
        public readonly float Cutoff;
        public DrawItem(GpuMesh mesh, GpuMesh.Range range, Matrix4x4 world, in SurfaceInfo s, float tint, float distance)
        {
            Mesh = mesh; Range = range; World = world; Color = s.Color; Texture = s.Texture; DevGrid = s.DevGrid; Emissive = s.Emissive;
            Alpha = s.Alpha; Cutoff = s.Cutoff; Tint = tint; Distance = distance;
        }
        public bool IsTransparent => Alpha == MeshAlphaMode.Blend;
    }

    /// <summary>How a mesh range is shaded: resolved from a model material or the map's material library.</summary>
    private readonly record struct SurfaceInfo(Vector4 Color, int Texture, bool DevGrid, Vector3 Emissive, MeshAlphaMode Alpha, float Cutoff)
    {
        /// <summary>Scene materials: blended when not fully opaque, otherwise opaque (texture alpha ignored).</summary>
        public static SurfaceInfo Scene(Vector4 color, int texture, bool devGrid, Vector3 emissive) =>
            new(color, texture, devGrid, emissive, color.W < 0.999f ? MeshAlphaMode.Blend : MeshAlphaMode.Opaque, 0);
    }

    private void DrawShaded(Scene scene, List<SceneNode> visible, Camera cam, Matrix4x4 view, Matrix4x4 proj, RenderSettings settings, bool lit, bool shadows)
    {
        var env = scene.Environment;
        var opaque = new List<DrawItem>();
        var transparent = new List<DrawItem>();
        var selected = settings.Selection as ISet<SceneNode> ?? new HashSet<SceneNode>(settings.Selection);

        foreach (var node in visible)
        {
            var (mesh, world) = GetNodeMesh(node);
            if (mesh == null) continue;
            float tint = IsSelectedOrChildOfSelected(node, selected) ? 0.22f : 0f;
            float dist = Vector3.Distance(cam.Position, world.Translation);
            foreach (var r in mesh.Ranges)
            {
                var item = new DrawItem(mesh, r, world, ResolveMaterial(scene, r.Source, node), tint, dist);
                (item.IsTransparent ? transparent : opaque).Add(item);
            }
        }
        foreach (var b in _frameBatches)
        {
            float dist = Vector3.Distance(cam.Position, b.Bounds.Center);
            foreach (var r in b.Mesh!.Ranges)
            {
                var item = new DrawItem(b.Mesh, r, Matrix4x4.Identity, ResolveMaterial(scene, r.Source, b.First), b.Selected ? 0.22f : 0f, dist);
                (item.IsTransparent ? transparent : opaque).Add(item);
            }
        }

        var p = _lit!;
        p.Use();
        p.Set("uView", view);
        p.Set("uProj", proj);
        p.Set("uLightVP", _lightVP);
        p.Set("uCamPos", cam.Position);
        p.Set("uUnlit", !lit);
        p.Set("uExposure", lit ? env.Exposure : 1f);
        p.Set("uSunEnabled", lit && env.SunEnabled);
        p.Set("uSunDir", env.SunDirection);
        p.Set("uSunColor", env.SunColor.ToLinear() * env.SunIntensity);
        var amb = env.AmbientColor.ToLinear() * env.AmbientIntensity;
        p.Set("uSkyAmbient", amb);
        p.Set("uGroundAmbient", Vector3.Lerp(amb, env.GroundColor.ToLinear() * env.AmbientIntensity, 0.6f) * 0.7f);
        p.Set("uFogMode", lit ? (int)env.FogMode : 0);
        p.Set("uFogColor", env.FogColor.ToLinear());
        p.Set("uFogParams", new Vector3(env.FogStart, env.FogEnd, env.FogDensity));
        p.Set("uTint", new Vector3(1f, 0.45f, 0.1f));
        p.Set("uShadows", shadows);
        p.Set("uShadowTexel", 1f / ShadowSize);
        p.Set("uTex", 0);
        p.Set("uShadowMap", 1);
        GL.ActiveTexture(TextureUnit.Texture1);
        GL.BindTexture(TextureTarget.Texture2D, shadows ? _shadowTex : 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        UploadLights(p, visible, cam, lit);

        GL.DepthMask(true);
        foreach (var it in opaque) DrawItemLit(p, it);

        // Transparent: back to front, no depth writes.
        GL.DepthMask(false);
        foreach (var it in transparent.OrderByDescending(t => t.Distance)) DrawItemLit(p, it);
        GL.DepthMask(true);

        // Selected brush outlines.
        DrawSelectionEdges(selected, view, proj);
    }

    private static bool IsSelectedOrChildOfSelected(SceneNode node, ISet<SceneNode> selected)
    {
        for (var n = node; n != null; n = n.Parent) if (selected.Contains(n)) return true;
        return false;
    }

    private void DrawItemLit(ShaderProgram p, in DrawItem it)
    {
        p.Set("uModel", it.World);
        Matrix4x4.Invert(it.World, out var inv);
        p.Set("uNormalMatrix", Matrix4x4.Transpose(inv));
        p.Set("uBaseColor", it.Color);
        p.Set("uUseTex", it.Texture != 0);
        p.Set("uDevGrid", it.DevGrid);
        p.Set("uEmissive", it.Emissive);
        p.Set("uTintAmount", it.Tint);
        p.Set("uAlphaMode", (int)it.Alpha);
        p.Set("uAlphaCutoff", it.Cutoff);
        GL.BindTexture(TextureTarget.Texture2D, it.Texture);
        GL.BindVertexArray(it.Mesh.Vao);
        it.Mesh.DrawRange(it.Range);
        LastDrawCalls++;
        LastTriangles += it.Range.Count / 3;
    }

    private SurfaceInfo ResolveMaterial(Scene scene, SubMesh sub, SceneNode node)
    {
        if (sub.Material != null)
        {
            var m = sub.Material;
            int tex = 0;
            if (m.TextureKey != null) tex = GetTexture(m.TextureKey, () => m.TextureBytes != null ? _assets.DecodeImage(m.TextureBytes) : _assets.LoadImage(m.TexturePath!));
            var c = m.BaseColor;
            if (node is ModelNode mn && !mn.Tint.Equals(ColorRgb.White)) c *= new Vector4(mn.Tint.ToLinear(), 1);
            // glTF: OPAQUE ignores alpha, MASK cuts out at the cutoff, BLEND is transparency.
            return new SurfaceInfo(c, tex, false, m.Emissive, m.AlphaMode, m.AlphaMode == MeshAlphaMode.Mask ? m.AlphaCutoff : 0);
        }

        if (node is BrushNode b)
        {
            switch (b.Role)
            {
                case BrushRole.Trigger: return SurfaceInfo.Scene(new Vector4(ColorRgb.Parse("#c050ff").ToLinear(), 0.16f), 0, true, Vector3.Zero);
                case BrushRole.CollisionOnly: return SurfaceInfo.Scene(new Vector4(ColorRgb.Parse("#ff5050").ToLinear(), 0.2f), 0, true, Vector3.Zero);
            }
        }
        var def = scene.MaterialOrDefault(sub.MaterialName);
        int t = 0;
        if (!string.IsNullOrEmpty(def.TexturePath))
        {
            var abs = _assets.ResolvePath(def.TexturePath);
            t = GetTexture(abs, () => _assets.LoadImage(abs));
        }
        float alpha = def.Opacity;
        if (node is BrushNode { Role: BrushRole.Liquid }) alpha = MathF.Min(alpha, 0.65f);
        var lin = def.Color.ToLinear();
        return SurfaceInfo.Scene(new Vector4(lin, alpha), t, def.DevGrid && t == 0, lin * def.Emission * 0.5f);
    }

    private void UploadLights(ShaderProgram p, List<SceneNode> visible, Camera cam, bool lit)
    {
        var lights = lit
            ? visible.OfType<LightNode>().OrderBy(l => l.Type == LightType.Directional ? 0 : Vector3.DistanceSquared(l.WorldPosition, cam.Position)).Take(Shaders.MaxLights).ToList()
            : new List<LightNode>();
        p.Set("uLightCount", lights.Count);
        for (int i = 0; i < lights.Count; i++)
        {
            var l = lights[i];
            var pos = l.WorldPosition;
            var dir = l.WorldDirection;
            float type = l.Type switch { LightType.Spot => 1, LightType.Directional => 2, _ => 0 };
            float half = l.SpotAngle * 0.5f * MathUtil.Deg2Rad;
            GL.Uniform4(p.Loc($"uLightPosRange[{i}]"), pos.X, pos.Y, pos.Z, MathF.Max(0.01f, l.Range));
            var c = l.Color.ToLinear() * l.Intensity * (l.Type == LightType.Directional ? 1f : 4f);
            GL.Uniform4(p.Loc($"uLightColor[{i}]"), c.X, c.Y, c.Z, type);
            GL.Uniform4(p.Loc($"uLightDir[{i}]"), dir.X, dir.Y, dir.Z, MathF.Cos(half));
            GL.Uniform1(p.Loc($"uLightCosInner[{i}]"), MathF.Cos(half * (1 - Math.Clamp(l.SpotSoftness, 0.01f, 1f))));
        }
    }

    // =====================================================================================
    // Shadows
    // =====================================================================================

    private void RenderShadowMap(Scene scene, Camera cam, List<SceneNode> visible)
    {
        var env = scene.Environment;
        // Fit an orthographic box around the area in front of the camera (or the whole scene if small).
        var sceneBounds = Bounds.Empty;
        foreach (var n in visible) if (n is BrushNode or ModelNode or TerrainNode) sceneBounds.Encapsulate(n.WorldBounds());
        foreach (var b in _frameBatches) sceneBounds.Encapsulate(b.Bounds);
        if (sceneBounds.IsEmpty) { _lightVP = Matrix4x4.Identity; return; }
        float radius = MathF.Min(sceneBounds.Size.Length() * 0.5f, 90f);
        var center = sceneBounds.Size.Length() * 0.5f <= 90f ? sceneBounds.Center : cam.Position + cam.Forward * radius * 0.6f;

        var dir = env.SunDirection;
        var up = MathF.Abs(dir.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var lightView = Matrix4x4.CreateLookAt(center - dir * radius * 2, center, up);
        // Snap to texels to stop shimmering when the camera moves.
        float texel = radius * 2 / ShadowSize;
        var cLS = Vector3.Transform(center, lightView);
        var snap = new Vector3(MathF.Round(cLS.X / texel) * texel - cLS.X, MathF.Round(cLS.Y / texel) * texel - cLS.Y, 0);
        lightView *= Matrix4x4.CreateTranslation(snap);
        var lightProj = GlMath.OrthographicGL(radius * 2, radius * 2, 0.1f, radius * 4 + sceneBounds.Size.Length());
        _lightVP = lightView * lightProj;

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        GL.Viewport(0, 0, ShadowSize, ShadowSize);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.PolygonOffsetFill);
        GL.PolygonOffset(1.5f, 2f);
        var p = _depth!;
        p.Use();
        p.Set("uLightVP", _lightVP);
        p.Set("uTex", 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        foreach (var node in visible)
        {
            if (node is BrushNode { Role: not (BrushRole.Solid or BrushRole.VisualOnly) }) continue;
            if (node is ModelNode { CastShadows: false }) continue;
            if (node is LightNode or EntityNode) continue;
            var (mesh, world) = GetNodeMesh(node);
            if (mesh == null) continue;
            p.Set("uModel", world);
            if (node is not ModelNode) { p.Set("uAlphaCutoff", 0f); mesh.DrawAll(); continue; }
            // Models: masked materials (foliage) cast cut-out shadows, so draw per range.
            GL.BindVertexArray(mesh.Vao);
            foreach (var r in mesh.Ranges)
            {
                var s = r.Source.Material is { AlphaMode: MeshAlphaMode.Mask } ? ResolveMaterial(scene, r.Source, node) : default;
                bool cut = s.Alpha == MeshAlphaMode.Mask && s.Texture != 0;
                p.Set("uAlphaCutoff", cut ? s.Cutoff : 0f);
                GL.BindTexture(TextureTarget.Texture2D, cut ? s.Texture : 0);
                mesh.DrawRange(r);
            }
        }
        p.Set("uAlphaCutoff", 0f);
        p.Set("uModel", Matrix4x4.Identity);
        foreach (var b in _frameBatches) b.Mesh!.DrawAll();
        GL.Disable(EnableCap.PolygonOffsetFill);
    }

    // =====================================================================================
    // Sky
    // =====================================================================================

    private void DrawSky(Scene scene, Camera cam, Matrix4x4 view, Matrix4x4 proj)
    {
        var env = scene.Environment;
        var p = _sky!;
        p.Use();
        // Sky uses a rotation-only view so the far plane math is stable.
        Matrix4x4.Invert(view * proj, out var inv);
        p.Set("uInvViewProj", inv);
        p.Set("uCamPos", cam.Eye);
        p.Set("uTop", env.SkyTopColor.ToLinear());
        p.Set("uHorizon", env.SkyHorizonColor.ToLinear());
        p.Set("uGround", env.GroundColor.ToLinear());
        p.Set("uSunDir", env.SunDirection);
        p.Set("uSunColor", env.SunColor.ToLinear() * MathF.Min(env.SunIntensity, 2f));
        p.Set("uSunEnabled", env.SunEnabled);
        p.Set("uMode", (int)env.SkyMode);
        p.Set("uExposure", env.Exposure);
        int pano = 0;
        if (env.SkyMode == SkyMode.Panorama && !string.IsNullOrEmpty(env.SkyTexturePath))
        {
            var abs = _assets.ResolvePath(env.SkyTexturePath);
            pano = GetTexture(abs, () => _assets.LoadImage(abs));
        }
        p.Set("uHasPanorama", pano != 0);
        p.Set("uPanorama", 0);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2D, pano);
        GL.DepthMask(false);
        GL.BindVertexArray(_emptyVao);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        GL.DepthMask(true);
    }

    // =====================================================================================
    // Wireframe / 2D views
    // =====================================================================================

    private void DrawWireframe(Scene scene, List<SceneNode> visible, Matrix4x4 view, Matrix4x4 proj, RenderSettings settings, Camera cam)
    {
        var selected = settings.Selection as ISet<SceneNode> ?? new HashSet<SceneNode>(settings.Selection);
        var p = _flat!;
        p.Use();
        p.Set("uView", view);
        p.Set("uProj", proj);
        // In 2D views depth doesn't matter: everything is visible, selection drawn last on top.
        GL.Disable(EnableCap.DepthTest);
        var plain = WireColor(new BrushNode());
        foreach (var b in _frameBatches) if (!b.Selected) DrawBatchEdges(p, b, plain);
        foreach (var node in visible)
        {
            if (IsSelectedOrChildOfSelected(node, selected)) continue;
            DrawNodeWire(p, node, WireColor(node));
        }
        var sel = new Vector4(1f, 0.42f, 0.16f, 1f);
        foreach (var b in _frameBatches) if (b.Selected) DrawBatchEdges(p, b, sel);
        foreach (var node in visible)
            if (IsSelectedOrChildOfSelected(node, selected)) DrawNodeWire(p, node, sel);
        GL.Enable(EnableCap.DepthTest);
    }

    private static Vector4 WireColor(SceneNode node) => node switch
    {
        BrushNode { Role: BrushRole.Trigger } => new Vector4(0.75f, 0.35f, 1f, 0.9f),
        BrushNode { Role: BrushRole.CollisionOnly } => new Vector4(1f, 0.35f, 0.35f, 0.9f),
        BrushNode { Role: BrushRole.Liquid } => new Vector4(0.3f, 0.6f, 1f, 0.9f),
        BrushNode b when b.Parent is EntityNode => new Vector4(0.45f, 0.75f, 1f, 0.9f),
        BrushNode => new Vector4(0.82f, 0.84f, 0.86f, 0.85f),
        ModelNode => new Vector4(0.35f, 0.85f, 0.75f, 0.35f),
        TerrainNode => new Vector4(0.45f, 0.7f, 0.35f, 0.25f),
        PathNode => new Vector4(0.9f, 0.85f, 0.4f, 0.5f),
        _ => new Vector4(0.7f, 0.7f, 0.7f, 0.6f),
    };

    private void DrawNodeWire(ShaderProgram p, SceneNode node, Vector4 color)
    {
        if (node is BrushNode b)
        {
            var edges = GetBrushEdges(b);
            if (edges == null) return;
            p.Set("uModel", b.WorldMatrix);
            p.Set("uColor", color);
            GL.BindVertexArray(edges.Vao);
            GL.DrawElements(PrimitiveType.Lines, edges.IndexCount, DrawElementsType.UnsignedInt, 0);
            LastDrawCalls++;
            return;
        }
        if (node is PathNode) return; // the path polyline is drawn as a helper
        if (node is TerrainNode t && _currentIsOrtho)
        {
            // A heightfield in wireframe is just noise in 2D; show its footprint instead.
            var tb = t.LocalBounds();
            _helpers.Box(tb.Min, tb.Max, t.WorldMatrix, color);
            return;
        }
        var (mesh, world) = GetNodeMesh(node);
        if (mesh == null) return;
        p.Set("uModel", world);
        p.Set("uColor", color);
        GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);
        mesh.DrawAll();
        GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
        LastDrawCalls++;
    }

    private void DrawSelectionEdges(ISet<SceneNode> selected, Matrix4x4 view, Matrix4x4 proj)
    {
        if (selected.Count == 0) return;
        var p = _flat!;
        p.Use();
        p.Set("uView", view);
        p.Set("uProj", proj);
        var drawnBatches = new HashSet<Batch>();
        foreach (var node in selected.SelectMany(s => s.SelfAndDescendants()).OfType<BrushNode>())
        {
            if (!node.IsEffectivelyVisible) continue;
            if (node.Parent != null && _batchByParent.TryGetValue(node.Parent, out var batch) && !selected.Contains(node))
            {
                // Inside a selected group that is drawn as a batch: one draw for the whole batch.
                if (!drawnBatches.Add(batch) || batch.Edges == null) continue;
                p.Set("uModel", Matrix4x4.Identity);
                GL.BindVertexArray(batch.Edges.Vao);
                p.Set("uColor", new Vector4(1f, 0.5f, 0.15f, 1f));
                GL.DrawElements(PrimitiveType.Lines, batch.Edges.IndexCount, DrawElementsType.UnsignedInt, 0);
                continue;
            }
            var edges = GetBrushEdges(node);
            if (edges == null) continue;
            p.Set("uModel", node.WorldMatrix);
            GL.BindVertexArray(edges.Vao);
            // Visible edges solid, hidden edges faint.
            p.Set("uColor", new Vector4(1f, 0.5f, 0.15f, 1f));
            GL.DrawElements(PrimitiveType.Lines, edges.IndexCount, DrawElementsType.UnsignedInt, 0);
            GL.Disable(EnableCap.DepthTest);
            p.Set("uColor", new Vector4(1f, 0.5f, 0.15f, 0.22f));
            GL.DrawElements(PrimitiveType.Lines, edges.IndexCount, DrawElementsType.UnsignedInt, 0);
            GL.Enable(EnableCap.DepthTest);
        }
    }

    // =====================================================================================
    // Helpers: entities, lights, paths, grid
    // =====================================================================================

    private void BuildHelpers(Scene scene, List<SceneNode> visible, RenderSettings settings, Camera cam, int width, int height)
    {
        var selected = settings.Selection as ISet<SceneNode> ?? new HashSet<SceneNode>(settings.Selection);
        var selColor = new Vector4(1f, 0.5f, 0.15f, 1f);

        // Selected faces (face mode)
        foreach (var (b, f) in settings.SelectedFaces)
        {
            if (f < 0 || f >= b.Brush.Polygons.Count) continue;
            var poly = b.Brush.Polygons[f];
            if (poly.Count < 3) continue;
            var m = b.WorldMatrix;
            var n = Vector3.Normalize(Vector3.TransformNormal(b.Brush.Faces[f].Plane.Normal.ToVector3(), m)) * 0.004f;
            var pts = poly.Select(v => Vector3.Transform(v.ToVector3(), m) + n).ToList();
            for (int i = 1; i + 1 < pts.Count; i++) _helpers.Triangle(pts[0], pts[i], pts[i + 1], new Vector4(1f, 0.2f, 0.1f, 0.35f));
            for (int i = 0; i < pts.Count; i++) _helpers.Line(pts[i], pts[(i + 1) % pts.Count], new Vector4(1f, 0.25f, 0.1f, 1f), onTop: true);
        }

        if (!settings.ShowHelpers) return;
        foreach (var node in visible)
        {
            if (node is GroupNode || node is BrushNode && node != settings.Hovered) continue; // nothing to draw (cheap skip for big levels)
            bool sel = IsSelectedOrChildOfSelected(node, selected);
            bool hover = node == settings.Hovered && !sel;
            var m = node.WorldMatrix;
            var pos = m.Translation;
            float px = cam.WorldPerPixel(pos, height);
            switch (node)
            {
                case EntityNode e:
                {
                    var def = settings.EntityDefs?.Find(e.ClassName);
                    var col = new Vector4((def?.EditorColor ?? ColorRgb.Parse("#c0c0c0")).ToVector3(), 1f);
                    if (def?.IsBrushEntity == true)
                    {
                        // Origin marker; the brushes themselves are children.
                        float s = MathF.Max(0.15f, px * 8);
                        _helpers.Line(pos - Vector3.UnitX * s, pos + Vector3.UnitX * s, col, true);
                        _helpers.Line(pos - Vector3.UnitY * s, pos + Vector3.UnitY * s, col, true);
                        _helpers.Line(pos - Vector3.UnitZ * s, pos + Vector3.UnitZ * s, col, true);
                        if (sel) _helpers.Box(e.HierarchyBounds().Min, e.HierarchyBounds().Max, selColor with { W = 0.6f }, true);
                        break;
                    }
                    var bb = e.LocalBounds();
                    if (!cam.IsOrtho) _helpers.SolidBox(bb.Min, bb.Max, m, col with { W = sel ? 0.45f : 0.25f });
                    _helpers.Box(bb.Min, bb.Max, m, sel ? selColor : hover ? Vector4.One : col, cam.IsOrtho || sel);
                    if (def?.ShowDirection == true)
                    {
                        var fwd = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, m));
                        var c = Vector3.Transform((bb.Min + bb.Max) * 0.5f, m);
                        float len = MathF.Max(bb.Size.X, bb.Size.Z) * 0.9f + 0.3f;
                        _helpers.Arrow(c, c + fwd * len, MathF.Max(0.03f, px * 2), sel ? selColor : col, cam.IsOrtho);
                    }
                    break;
                }
                case LightNode l:
                {
                    var col = new Vector4(l.Color.ToVector3(), 1f);
                    var lc = sel ? selColor : hover ? Vector4.One : col;
                    float r = MathF.Max(0.12f, px * 7);
                    _helpers.WireSphere(pos, r, lc, true);
                    _helpers.SolidBox(new Vector3(-r * 0.4f), new Vector3(r * 0.4f), Matrix4x4.CreateTranslation(pos), col, true);
                    var dir = l.WorldDirection;
                    if (l.Type == LightType.Spot)
                    {
                        float len = MathF.Min(l.Range, sel ? l.Range : 2f);
                        float rad = MathF.Tan(l.SpotAngle * 0.5f * MathUtil.Deg2Rad) * len;
                        var side = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                        var side2 = Vector3.Cross(dir, side);
                        var end = pos + dir * len;
                        _helpers.Circle(end, side, side2, rad, lc with { W = 0.7f }, 24);
                        for (int i = 0; i < 4; i++)
                        {
                            float a = MathF.PI * 0.5f * i;
                            _helpers.Line(pos, end + (side * MathF.Cos(a) + side2 * MathF.Sin(a)) * rad, lc with { W = 0.7f });
                        }
                    }
                    else if (l.Type == LightType.Directional)
                        _helpers.Arrow(pos, pos + dir * MathF.Max(1f, px * 60), MathF.Max(0.03f, px * 2), lc, true);
                    if (sel && l.Type == LightType.Point) _helpers.WireSphere(pos, l.Range, lc with { W = 0.35f });
                    break;
                }
                case NoteNode note:
                {
                    var c = note.KindColor.ToVector3();
                    float alpha = note.Done ? 0.35f : 1f;
                    var col = sel ? selColor : hover ? Vector4.One : new Vector4(c, alpha);
                    if (note.IsArea)
                    {
                        var half = note.Size * 0.5f;
                        if (!cam.IsOrtho) _helpers.SolidBox(-half, half, m, new Vector4(c, note.Done ? 0.04f : 0.09f));
                        _helpers.Box(-half, half, m, col with { W = col.W * 0.8f }, sel);
                    }
                    var pin = note.PinBounds();
                    var foot = Vector3.Transform(new Vector3(0, pin.Min.Y, 0), m);
                    var head = Vector3.Transform(new Vector3(0, pin.Max.Y, 0), m);
                    _helpers.Line(foot, head, col, true);
                    float hs = MathF.Max(0.1f, px * 6);
                    _helpers.SolidBox(new Vector3(-hs), new Vector3(hs), Matrix4x4.CreateTranslation(head), col, true);
                    if (note.Kind == NoteKind.Placeholder)
                    {
                        // Facing arrow on the ground: placeholders say which way the thing should look.
                        var fwd = Vector3.TransformNormal(-Vector3.UnitZ, m);
                        if (fwd.LengthSquared() > 1e-6f) fwd = Vector3.Normalize(fwd);
                        float len = note.IsArea ? MathF.Max(0.8f, MathF.Max(note.Size.X, note.Size.Z) * 0.5f) : 1f;
                        var basePos = note.IsArea ? Vector3.Transform(new Vector3(0, -note.Size.Y * 0.5f + 0.02f, 0), m) : foot + Vector3.UnitY * 0.02f;
                        _helpers.Arrow(basePos, basePos + fwd * len, MathF.Max(0.04f, px * 2), col, true);
                    }
                    break;
                }
                case PathNode path:
                {
                    var col = sel ? selColor : new Vector4(1f, 0.85f, 0.3f, 1f);
                    var pts = path.Points.Select(pt => Vector3.Transform(pt, m)).ToList();
                    for (int i = 0; i + 1 < pts.Count; i++) _helpers.Line(pts[i], pts[i + 1], col, true);
                    if (path.Closed && pts.Count > 2) _helpers.Line(pts[^1], pts[0], col, true);
                    float s = MathF.Max(0.08f, px * 4);
                    foreach (var pt in pts) _helpers.SolidBox(new Vector3(-s), new Vector3(s), Matrix4x4.CreateTranslation(pt), col, true);
                    break;
                }
                case ModelNode mn:
                {
                    if (_assets.GetModelMesh(mn) == null)
                    {
                        var bb = mn.LocalBounds();
                        _helpers.Box(bb.Min, bb.Max, m, new Vector4(1f, 0.2f, 0.9f, 1f));
                    }
                    if (sel)
                    {
                        var bb = mn.LocalBounds();
                        _helpers.Box(bb.Min, bb.Max, m, selColor, true);
                    }
                    else if (hover)
                    {
                        var bb = mn.LocalBounds();
                        _helpers.Box(bb.Min, bb.Max, m, new Vector4(1, 1, 1, 0.6f));
                    }
                    break;
                }
                case TerrainNode t when sel:
                {
                    var bb = t.LocalBounds();
                    _helpers.Box(bb.Min, bb.Max, m, selColor with { W = 0.6f }, true);
                    break;
                }
                case BrushNode b when hover && !cam.IsOrtho:
                {
                    var bb = b.LocalBounds();
                    _helpers.Box(bb.Min, bb.Max, m, new Vector4(1, 1, 1, 0.35f));
                    break;
                }
            }
        }
    }

    private void Build3DGrid(Camera cam, float gridSize)
    {
        float height = MathF.Abs(cam.Position.Y);
        float extent = Math.Clamp(height * 25f, 30f, 3000f);
        float step = MathF.Max(gridSize, 0.0625f);
        while (extent * 2 / step > 160) step *= 2;
        var c = new Vector3(MathF.Round(cam.Position.X / step) * step, 0, MathF.Round(cam.Position.Z / step) * step);
        int n = (int)(extent / step);
        for (int i = -n; i <= n; i++)
        {
            float x = c.X + i * step, z = c.Z + i * step;
            bool majorX = MathF.Abs(MathF.IEEERemainder(x, step * 8)) < step * 0.01f;
            bool majorZ = MathF.Abs(MathF.IEEERemainder(z, step * 8)) < step * 0.01f;
            var colX = MathF.Abs(x) < step * 0.01f ? new Vector4(0.25f, 0.45f, 1f, 0.7f) : new Vector4(0.6f, 0.62f, 0.66f, majorX ? 0.35f : 0.14f);
            var colZ = MathF.Abs(z) < step * 0.01f ? new Vector4(1f, 0.3f, 0.3f, 0.7f) : new Vector4(0.6f, 0.62f, 0.66f, majorZ ? 0.35f : 0.14f);
            // Split each line into segments so we can fade alpha toward the edge.
            const int seg = 8;
            for (int s = 0; s < seg; s++)
            {
                float a0 = -extent + extent * 2 * s / seg, a1 = -extent + extent * 2 * (s + 1) / seg;
                float f0 = 1 - MathF.Abs(a0) / extent, f1 = 1 - MathF.Abs(a1) / extent;
                float fl = 1 - MathF.Abs(i * step) / extent;
                _helpers.Lines.Add(new ColorVertex(new Vector3(x, 0, c.Z + a0), colX with { W = colX.W * f0 * fl }));
                _helpers.Lines.Add(new ColorVertex(new Vector3(x, 0, c.Z + a1), colX with { W = colX.W * f1 * fl }));
                _helpers.Lines.Add(new ColorVertex(new Vector3(c.X + a0, 0, z), colZ with { W = colZ.W * f0 * fl }));
                _helpers.Lines.Add(new ColorVertex(new Vector3(c.X + a1, 0, z), colZ with { W = colZ.W * f1 * fl }));
            }
        }
    }

    private void Build2DGrid(Camera cam, int width, int height, float gridSize)
    {
        float halfH = cam.OrthoHalfHeight, halfW = halfH * width / (float)height;
        float pxPerUnit = height / (halfH * 2);
        float step = MathF.Max(gridSize, 1f / 64f);
        while (step * pxPerUnit < 6) step *= 2;
        var right = cam.Right; var up = cam.Up;
        float cx = Vector3.Dot(cam.Position, right), cy = Vector3.Dot(cam.Position, up);
        var depthAxis = cam.Forward;
        var basePoint = -depthAxis * 0; // grid drawn through the origin plane; depth irrelevant (depth test off)
        float x0 = MathF.Floor((cx - halfW) / step) * step, x1 = cx + halfW;
        float y0 = MathF.Floor((cy - halfH) / step) * step, y1 = cy + halfH;
        var minor = new Vector4(0.5f, 0.52f, 0.56f, 0.13f);
        var major = new Vector4(0.55f, 0.57f, 0.62f, 0.3f);
        for (float x = x0; x <= x1; x += step)
        {
            bool isAxis = MathF.Abs(x) < step * 0.01f;
            bool isMajor = MathF.Abs(MathF.IEEERemainder(x, step * 8)) < step * 0.01f;
            var col = isAxis ? AxisColor(right) : isMajor ? major : minor;
            _helpers.Line(basePoint + right * x + up * (cy - halfH), basePoint + right * x + up * (cy + halfH), col);
        }
        for (float y = y0; y <= y1; y += step)
        {
            bool isAxis = MathF.Abs(y) < step * 0.01f;
            bool isMajor = MathF.Abs(MathF.IEEERemainder(y, step * 8)) < step * 0.01f;
            var col = isAxis ? AxisColor(up) : isMajor ? major : minor;
            _helpers.Line(basePoint + up * y + right * (cx - halfW), basePoint + up * y + right * (cx + halfW), col);
        }
    }

    /// <summary>The axis line drawn along a direction gets the color of the OTHER axis it marks (X red, Y green, Z blue).</summary>
    private static Vector4 AxisColor(Vector3 lineNormalAxis)
    {
        // A line at x == 0 runs along the "up" axis and marks where X is zero.
        var a = new Vector3(MathF.Abs(lineNormalAxis.X), MathF.Abs(lineNormalAxis.Y), MathF.Abs(lineNormalAxis.Z));
        if (a.X > 0.5f) return new Vector4(1f, 0.3f, 0.3f, 0.55f);
        if (a.Y > 0.5f) return new Vector4(0.35f, 1f, 0.35f, 0.55f);
        return new Vector4(0.3f, 0.5f, 1f, 0.55f);
    }

    private void DrawColorBatch(List<ColorVertex> verts, PrimitiveType type, Matrix4x4 view, Matrix4x4 proj, bool depthTest)
    {
        if (verts.Count == 0) return;
        if (depthTest) GL.Enable(EnableCap.DepthTest); else GL.Disable(EnableCap.DepthTest);
        GL.DepthMask(type == PrimitiveType.Triangles && depthTest);
        var p = _color!;
        p.Use();
        p.Set("uModel", Matrix4x4.Identity);
        p.Set("uView", view);
        p.Set("uProj", proj);
        p.Set("uColorMul", Vector4.One);
        _dyn!.Draw(verts, type);
        LastDrawCalls++;
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
    }

    // =====================================================================================
    // Caches
    // =====================================================================================

    /// <summary>GPU mesh + world matrix for a node, rebuilding it if the node changed.</summary>
    private (GpuMesh? Mesh, Matrix4x4 World) GetNodeMesh(SceneNode node)
    {
        var world = node.WorldMatrix;
        switch (node)
        {
            case ModelNode m:
            {
                var data = _assets.GetModelMesh(m);
                if (data == null) return (null, world);
                if (!_modelMeshes.TryGetValue(data, out var cm))
                {
                    cm = new CachedMesh { Mesh = new GpuMesh(data) };
                    _modelMeshes[data] = cm;
                }
                cm.LastFrame = _frame;
                return (cm.Mesh, world);
            }
            case BrushNode or TerrainNode or PathNode:
            {
                if (!_nodeMeshes.TryGetValue(node.Id, out var cm)) _nodeMeshes[node.Id] = cm = new CachedMesh();
                bool worldDependent = node is BrushNode; // world-aligned UVs
                if (cm.Revision != node.Revision || cm.Source != node || (worldDependent && cm.World != world))
                {
                    cm.Mesh?.Dispose();
                    cm.EdgeMesh?.Dispose();
                    cm.EdgeMesh = null;
                    MeshData data = node switch
                    {
                        BrushNode b => Meshers.BuildBrush(b.Brush, world),
                        TerrainNode t => Meshers.BuildTerrain(t),
                        PathNode p => Meshers.BuildRoad(p),
                        _ => new MeshData(),
                    };
                    cm.Mesh = data.TriangleCount > 0 ? new GpuMesh(data) : null;
                    cm.Revision = node.Revision;
                    cm.World = world;
                    cm.Source = node;
                }
                cm.LastFrame = _frame;
                return (cm.Mesh, world);
            }
        }
        return (null, world);
    }

    private GpuMesh? GetBrushEdges(BrushNode b)
    {
        GetNodeMesh(b);
        var cm = _nodeMeshes[b.Id];
        if (cm.EdgeMesh != null) return cm.EdgeMesh;
        var data = new MeshData();
        var sub = data.GetOrAddSubMesh("edges");
        foreach (var poly in b.Brush.Polygons)
        {
            if (poly.Count < 3) continue;
            int first = data.VertexCount;
            foreach (var v in poly) data.AddVertex(v.ToVector3(), Vector3.UnitY, Vector2.Zero);
            for (int i = 0; i < poly.Count; i++) { sub.Indices.Add(first + i); sub.Indices.Add(first + (i + 1) % poly.Count); }
        }
        if (data.VertexCount == 0) return null;
        cm.EdgeMesh = new GpuMesh(data);
        return cm.EdgeMesh;
    }

    private int GetTexture(string key, Func<ImageData?> load)
    {
        if (_textures.TryGetValue(key, out var tex)) return tex;
        ImageData? img = null;
        try { img = load(); } catch { /* treated as missing */ }
        if (img == null || img.Width == 0) { _textures[key] = 0; return 0; }
        tex = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, tex);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, img.Width, img.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, img.Rgba);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        _textures[key] = tex;
        return tex;
    }

    /// <summary>Forget a texture so it reloads (after the file changed on disk).</summary>
    public void InvalidateTextures()
    {
        foreach (var t in _textures.Values) if (t != 0) GL.DeleteTexture(t);
        _textures.Clear();
    }

    private void EvictUnused()
    {
        if (_frame % 120 != 0) return;
        EvictBatches();
        foreach (var key in _nodeMeshes.Where(kv => _frame - kv.Value.LastFrame > 240).Select(kv => kv.Key).ToList())
        {
            _nodeMeshes[key].Mesh?.Dispose();
            _nodeMeshes[key].EdgeMesh?.Dispose();
            _nodeMeshes.Remove(key);
        }
        foreach (var key in _modelMeshes.Where(kv => _frame - kv.Value.LastFrame > 600).Select(kv => kv.Key).ToList())
        {
            _modelMeshes[key].Mesh?.Dispose();
            _modelMeshes.Remove(key);
        }
    }

    public void Dispose()
    {
        if (!_initialized) return;
        foreach (var c in _nodeMeshes.Values) { c.Mesh?.Dispose(); c.EdgeMesh?.Dispose(); }
        foreach (var c in _modelMeshes.Values) c.Mesh?.Dispose();
        DisposeBatches();
        foreach (var t in _textures.Values) if (t != 0) GL.DeleteTexture(t);
        _lit?.Dispose(); _depth?.Dispose(); _color?.Dispose(); _flat?.Dispose(); _sky?.Dispose();
        _dyn?.Dispose();
        GL.DeleteVertexArray(_emptyVao);
        GL.DeleteFramebuffer(_shadowFbo);
        GL.DeleteTexture(_shadowTex);
        _initialized = false;
    }
}
