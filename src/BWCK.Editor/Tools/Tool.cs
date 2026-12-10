using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

/// <summary>Mouse event in a viewport, already converted to rays and world positions.</summary>
public sealed class ViewportMouse
{
    public required ViewportHost Viewport { get; init; }
    /// <summary>Position in device-independent pixels, origin top-left.</summary>
    public required Vector2 Position { get; init; }
    public required Ray Ray { get; init; }
    public MouseButton Button { get; init; }
    public ModifierKeys Modifiers { get; init; }
    public int ClickCount { get; init; }

    public bool Shift => Modifiers.HasFlag(ModifierKeys.Shift);
    public bool Ctrl => Modifiers.HasFlag(ModifierKeys.Control);
    public bool Alt => Modifiers.HasFlag(ModifierKeys.Alt);
    public Camera Camera => Viewport.Camera;
    public bool Is2D => Viewport.Camera.IsOrtho;
}

/// <summary>
/// Base class of interactive tools. A tool receives viewport input (only when the camera isn't using it)
/// and draws its preview through <see cref="DrawOverlay"/>, which every viewport calls each frame.
/// </summary>
public abstract class Tool
{
    protected EditorContext Ctx { get; }
    protected EditorDocument Doc => Ctx.Doc;

    protected Tool(EditorContext ctx) { Ctx = ctx; }

    public abstract string Name { get; }
    /// <summary>Single key shown in tooltips (the actual binding lives in MainWindow).</summary>
    public abstract string Shortcut { get; }
    /// <summary>Icon id from docs/ICON_SPEC.md (art/icons). Defaults to "tool-" + lower-case name.</summary>
    public virtual string IconId => "tool-" + Name.ToLowerInvariant();
    /// <summary>Status bar help text.</summary>
    public abstract string Hint { get; }

    /// <summary>Object shown in the "Tool options" property grid, or null.</summary>
    public virtual object? Settings => null;

    public virtual void Activate() { }
    public virtual void Deactivate() { }

    /// <summary>Return true to capture the mouse until MouseUp.</summary>
    public virtual bool MouseDown(ViewportMouse e) => false;
    public virtual void MouseMove(ViewportMouse e) { }
    public virtual void MouseUp(ViewportMouse e) { }
    /// <summary>Return true if the key was handled.</summary>
    public virtual bool KeyDown(Key key, ViewportHost? viewport) => false;
    /// <summary>Called every frame by the focused viewport (continuous actions like sculpting).</summary>
    public virtual void Tick(ViewportHost viewport, float dt) { }
    public virtual void DrawOverlay(ViewportHost viewport, OverlayBatch overlay) { }
    public virtual Cursor? Cursor => null;

    /// <summary>Alt+LMB in the 3D view orbits the camera. Return true to get that click as a normal
    /// <see cref="MouseDown"/> instead (vertex tool: Alt+drag on a handle moves it vertically).</summary>
    public virtual bool WantsAltClick(ViewportMouse e) => false;

    /// <summary>True while a drag is in progress (the camera must not steal input).</summary>
    public virtual bool IsBusy => false;
    /// <summary>Abort whatever is in progress (Esc).</summary>
    public virtual void Cancel() { }
}

/// <summary>Holds every tool and the active one.</summary>
public sealed class ToolBox
{
    private readonly EditorContext _ctx;
    public SelectTool Select { get; }
    public BrushTool Brush { get; }
    public SurfaceTool Surface { get; }
    public ClipTool Clip { get; }
    public EntityTool Entity { get; }
    public LightTool Light { get; }
    public TerrainTool Terrain { get; }
    public PathTool Path { get; }
    public NoteTool Note { get; }
    public VertexTool Vertex { get; }
    public ConnectTool Connect { get; }

    public Tool Active { get; private set; }

    public IReadOnlyList<Tool> All => new Tool[] { Select, Brush, Vertex, Surface, Clip, Entity, Light, Terrain, Path, Note, Connect };

    public ToolBox(EditorContext ctx)
    {
        _ctx = ctx;
        Select = new SelectTool(ctx);
        Brush = new BrushTool(ctx);
        Surface = new SurfaceTool(ctx);
        Clip = new ClipTool(ctx);
        Entity = new EntityTool(ctx);
        Light = new LightTool(ctx);
        Terrain = new TerrainTool(ctx);
        Path = new PathTool(ctx);
        Note = new NoteTool(ctx);
        Vertex = new VertexTool(ctx);
        Connect = new ConnectTool(ctx);
        Active = Select;
    }

    public void SetActive(Tool tool)
    {
        if (tool == Active) return;
        Active.Cancel();
        Active.Deactivate();
        Active = tool;
        tool.Activate();
        _ctx.RaiseToolChanged();
        _ctx.Status(tool.Hint);
        _ctx.Redraw();
    }
}
