using System.ComponentModel;
using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

public sealed class NoteToolSettings
{
    [Category("Note")] public NoteKind Kind { get; set; } = NoteKind.Note;
    [Category("Note"), DisplayName("Wants here"), Description("For placeholders: what should go here (\"enemy: sniper\", \"ladder\"...).")]
    public string Wants { get; set; } = "";
    [Category("Note"), Description("Your name, stored on every note you place.")]
    public string Author { get; set; } = "Tom";
    [Category("Note"), DisplayName("Area height (m)"), BWCK.Core.Model.Range(0.1, 100)]
    public float AreaHeight { get; set; } = 3f;
    [Category("Note"), DisplayName("Face away from camera"), Description("Placeholders get a facing (arrow). Off = face -Z.")]
    public bool AlignToView { get; set; } = true;
}

/// <summary>
/// Click to drop a note / placeholder, drag to mark an area. Notes are how a human and an AI leave each other
/// instructions inside the level; they're listed first in the map's .brief.md.
/// </summary>
public sealed class NoteTool : Tool
{
    public NoteToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public NoteTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Note";
    public override string Shortcut => "O";
    public override string Hint => "Click to place a note · drag to mark an area · Kind = Placeholder for \"put an enemy / ladder / ... here\" (rotation = facing)";
    public override Cursor? Cursor => Cursors.Cross;
    public override bool IsBusy => _dragging;

    private bool _dragging;
    private Vector3 _a, _b, _normal;
    private ViewportHost? _vp;
    private float _yaw;

    public override bool MouseDown(ViewportMouse e)
    {
        var spot = Placement.Resolve(Ctx, e);
        if (spot == null) return false;
        _vp = e.Viewport;
        _a = _b = spot.Value.Point;
        _normal = spot.Value.Normal;
        _yaw = Options.AlignToView ? Placement.FacingYaw(e.Camera) : 0;
        _dragging = true;
        return true;
    }

    public override void MouseMove(ViewportMouse e)
    {
        if (!_dragging || e.Viewport != _vp) return;
        if (e.Is2D)
        {
            var spot = Placement.Resolve(Ctx, e);
            if (spot != null) _b = spot.Value.Point;
        }
        else
        {
            // Drag across the horizontal plane at the click height.
            var g = Picking.GroundPoint(e.Ray, _a.Y);
            if (g != null) _b = Ctx.Snap(g.Value);
        }
    }

    public override void MouseUp(ViewportMouse e)
    {
        if (!_dragging) return;
        _dragging = false;
        var (min, max, area) = Footprint(e.Is2D ? e.Camera.DepthAxis : -1);
        var note = new NoteNode
        {
            Name = Options.Kind == NoteKind.Placeholder && Options.Wants.Length > 0 ? Options.Wants : Options.Kind.ToString(),
            Kind = Options.Kind,
            Wants = Options.Kind == NoteKind.Placeholder ? Options.Wants : "",
            Author = Options.Author,
            Rotation = new Vector3(0, _yaw, 0),
        };
        if (area)
        {
            note.Size = max - min;
            note.Position = (min + max) * 0.5f;
            // Areas: the facing rotation would rotate the box too; keep areas axis-aligned.
            note.Rotation = Vector3.Zero;
        }
        else note.Position = _a;
        Ctx.Actions.AddNode(note, $"Add {note.Kind.ToString().ToLowerInvariant()}");
        Ctx.Status("Note placed: type its text in the Inspector (Kind, Wants, Author, Done, custom properties)");
        Ctx.RequestInspectorFocus();
    }

    /// <summary>Box of the drag; area = false for a simple click.</summary>
    private (Vector3 Min, Vector3 Max, bool Area) Footprint(int depthAxis)
    {
        var min = Vector3.Min(_a, _b);
        var max = Vector3.Max(_a, _b);
        var d = max - min;
        if (depthAxis >= 0)
        {
            // 2D view: the drag covers two axes; give the third (depth) the default height/size.
            bool area = Math.Max(Math.Max(d.X, d.Y), d.Z) > 0.3f;
            float h = Options.AreaHeight;
            if (depthAxis == 1) { min.Y = _a.Y; max.Y = _a.Y + h; }
            else if (depthAxis == 0) { min.X -= h * 0.5f; max.X += h * 0.5f; }
            else { min.Z -= h * 0.5f; max.Z += h * 0.5f; }
            return (min, max, area);
        }
        bool isArea = d.X > 0.3f || d.Z > 0.3f;
        max.Y = min.Y + Options.AreaHeight;
        return (min, max, isArea);
    }

    public override void DrawOverlay(ViewportHost viewport, OverlayBatch overlay)
    {
        if (!_dragging) return;
        var (min, max, area) = Footprint(viewport.Camera.IsOrtho ? viewport.Camera.DepthAxis : -1);
        var c = new NoteNode { Kind = Options.Kind }.KindColor.ToVector3();
        if (area)
        {
            overlay.SolidBox(min, max, Matrix4x4.Identity, new Vector4(c, 0.12f));
            overlay.Box(min, max, new Vector4(c, 1f), true);
        }
    }

    public override void Cancel() => _dragging = false;
}
