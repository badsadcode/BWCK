using System.ComponentModel;
using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

public sealed class BrushToolSettings
{
    [Category("Brush"), Description("Shape of the new brush.")]
    public BrushShape Shape { get; set; } = BrushShape.Box;

    [Category("Brush"), MaterialName]
    public string Material { get; set; } = MaterialDef.DefaultName;

    [Category("Brush"), Description("What the brush is for in the game.")]
    public BrushRole Role { get; set; } = BrushRole.Solid;

    [Category("Brush"), DisplayName("Height (3D)"), Description("Extrusion height when drawing in the 3D view."), BWCK.Core.Model.Range(0.0625, 100)]
    public float Height { get; set; } = 2f;

    [Category("Shape"), Description("Sides for cylinders, cones, spheres and arches."), BWCK.Core.Model.Range(3, 64)]
    public int Sides { get; set; } = 12;

    [Category("Shape"), DisplayName("Step height"), BWCK.Core.Model.Range(0.05, 2)]
    public float StepHeight { get; set; } = 0.25f;

    [Category("Shape"), DisplayName("Arch thickness"), BWCK.Core.Model.Range(0.05, 10)]
    public float ArchThickness { get; set; } = 0.5f;
}

/// <summary>
/// Draws new brushes. 2D views: drag a rectangle (depth comes from the selection or the last brush).
/// 3D view: drag a footprint on any surface; it is extruded along the surface normal by Height.
/// </summary>
public sealed class BrushTool : Tool
{
    public BrushToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public override string Name => "Brush";
    public override string Shortcut => "B";
    public override string Hint => "Drag to draw a brush (2D: rectangle, 3D: footprint on a surface, extruded by Height) · Esc cancels";

    private bool _dragging;
    private ViewportHost? _vp;
    private Vector3 _a, _b;          // footprint corners (world, snapped)
    private Vector3 _normal;         // 3D: extrusion direction (axis aligned)
    private float _baseOffset;       // 3D: plane position along normal
    private readonly float[] _lastMin = { -1, 0, -1 };
    private readonly float[] _lastMax = { 1, 2, 1 };

    public BrushTool(EditorContext ctx) : base(ctx) { }

    public override bool IsBusy => _dragging;
    public override Cursor? Cursor => Cursors.Cross;

    public override void Activate() => Options.Material = Ctx.CurrentMaterial;

    public override bool MouseDown(ViewportMouse e)
    {
        _vp = e.Viewport;
        if (e.Is2D)
        {
            _a = _b = Ctx.Snap(e.Ray.Origin);
        }
        else
        {
            var hit = Picking.Raycast(Doc, e.Ray, includeHelpers: false);
            Vector3 point, n;
            if (hit != null) { point = hit.Value.Point; n = hit.Value.Normal; }
            else
            {
                var g = Picking.GroundPoint(e.Ray);
                if (g == null) return false;
                point = g.Value; n = Vector3.UnitY;
            }
            _normal = DominantAxis(n);
            int ax = AxisOf(_normal);
            _baseOffset = Ctx.Snap(point.ToArray()[ax]);
            _a = _b = FlattenTo(Ctx.Snap(point), ax, _baseOffset);
        }
        _dragging = true;
        return true;
    }

    public override void MouseMove(ViewportMouse e)
    {
        if (!_dragging || e.Viewport != _vp) return;
        if (e.Is2D) _b = Ctx.Snap(e.Ray.Origin);
        else
        {
            int ax = AxisOf(_normal);
            var plane = _normal * _baseOffset * MathF.Sign(_normal.ToArray()[ax]);
            var p = Gizmo.PlanePoint(e.Ray, AxisPoint(ax, _baseOffset), Vector3.Abs(_normal));
            if (p == null) return;
            _ = plane;
            _b = FlattenTo(Ctx.Snap(p.Value), ax, _baseOffset);
        }
        Ctx.Redraw();
    }

    public override void MouseUp(ViewportMouse e)
    {
        if (!_dragging) return;
        _dragging = false;
        var box = CurrentBox();
        if (box == null) { Ctx.Status("Brush too small — drag a bigger rectangle"); return; }
        var (min, max) = box.Value;
        for (int i = 0; i < 3; i++) { _lastMin[i] = min.ToArray()[i]; _lastMax[i] = max.ToArray()[i]; }
        var brushes = BrushPrimitives.Create(Options.Shape, Vector3d.From(min), Vector3d.From(max), Options.Material,
            Options.Sides, Options.StepHeight, Options.ArchThickness);
        string name = Options.Shape.ToString();
        var created = Ctx.Actions.AddBrushes(brushes, name);
        if (Options.Role != BrushRole.Solid)
            Doc.Execute("Set role", tx => { foreach (var b in created) { tx.Modify(b); b.Role = Options.Role; } });
        if (created.Count > 1)
        {
            // Multi-brush shapes (stairs, arch) come grouped.
            Doc.Selection.Set(created);
            Ctx.Actions.Group();
        }
        var size = max - min;
        Ctx.Status($"Created {name} {size.X:0.##} × {size.Y:0.##} × {size.Z:0.##} m");
    }

    public override void Cancel() { _dragging = false; Ctx.Redraw(); }

    public override bool KeyDown(Key key, ViewportHost? viewport)
    {
        if (key == Key.Escape && _dragging) { Cancel(); return true; }
        return false;
    }

    /// <summary>Box of the brush being drawn (world space), or null if degenerate.</summary>
    private (Vector3 Min, Vector3 Max)? CurrentBox()
    {
        var min = Vector3.Min(_a, _b);
        var max = Vector3.Max(_a, _b);
        float minSize = Ctx.SnapActive ? Ctx.GridSize * 0.99f : 0.01f;
        if (_vp!.Camera.IsOrtho)
        {
            int depth = _vp.Camera.DepthAxis;
            var mn = min.ToArray(); var mx = max.ToArray();
            // Depth range: from selection, else the last brush.
            var sel = Doc.Selection.WorldBounds();
            if (!sel.IsEmpty && Doc.Selection.Count > 0)
            {
                mn[depth] = sel.Min.ToArray()[depth]; mx[depth] = sel.Max.ToArray()[depth];
            }
            else { mn[depth] = _lastMin[depth]; mx[depth] = _lastMax[depth]; }
            if (mx[depth] - mn[depth] < minSize) mx[depth] = mn[depth] + Math.Max(Ctx.GridSize, 1f);
            min = new Vector3(mn[0], mn[1], mn[2]); max = new Vector3(mx[0], mx[1], mx[2]);
            int a0 = (depth + 1) % 3, a1 = (depth + 2) % 3;
            if (mx[a0] - mn[a0] < minSize || mx[a1] - mn[a1] < minSize) return null;
            return (min, max);
        }
        else
        {
            int ax = AxisOf(_normal);
            var mn = min.ToArray(); var mx = max.ToArray();
            int a0 = (ax + 1) % 3, a1 = (ax + 2) % 3;
            if (mx[a0] - mn[a0] < minSize || mx[a1] - mn[a1] < minSize) return null;
            float h = Ctx.SnapActive ? MathF.Max(Ctx.GridSize, MathUtil.Snap(Options.Height, Ctx.GridSize)) : Options.Height;
            if (_normal.ToArray()[ax] > 0) mx[ax] = _baseOffset + h; else mn[ax] = _baseOffset - h;
            if (_normal.ToArray()[ax] > 0) mn[ax] = _baseOffset; else mx[ax] = _baseOffset;
            return (new Vector3(mn[0], mn[1], mn[2]), new Vector3(mx[0], mx[1], mx[2]));
        }
    }

    public override void DrawOverlay(ViewportHost vp, OverlayBatch o)
    {
        if (!_dragging) return;
        var box = CurrentBox();
        if (box == null)
        {
            o.Line(_a, _b, new Vector4(1, 0.8f, 0.3f, 1), true);
            return;
        }
        var (min, max) = box.Value;
        var col = new Vector4(1f, 0.75f, 0.25f, 1f);
        if (Options.Shape == BrushShape.Box)
        {
            if (!vp.Camera.IsOrtho) o.SolidBox(min, max, Matrix4x4.Identity, col with { W = 0.25f });
            o.Box(min, max, col, true);
        }
        else
        {
            // Preview the real shape's edges.
            foreach (var b in BrushPrimitives.Create(Options.Shape, Vector3d.From(min), Vector3d.From(max), "", Options.Sides, Options.StepHeight, Options.ArchThickness))
                foreach (var (ea, eb) in b.Edges()) o.Line(ea.ToVector3(), eb.ToVector3(), col, true);
            o.Box(min, max, col with { W = 0.3f }, true);
        }
    }

    // ---- small vector helpers

    internal static Vector3 DominantAxis(Vector3 n)
    {
        var a = Vector3.Abs(n);
        if (a.Y >= a.X && a.Y >= a.Z) return new Vector3(0, MathF.Sign(n.Y) == 0 ? 1 : MathF.Sign(n.Y), 0);
        if (a.X >= a.Z) return new Vector3(MathF.Sign(n.X), 0, 0);
        return new Vector3(0, 0, MathF.Sign(n.Z));
    }

    internal static int AxisOf(Vector3 axis) => MathF.Abs(axis.X) > 0.5f ? 0 : MathF.Abs(axis.Y) > 0.5f ? 1 : 2;
    private static Vector3 AxisPoint(int ax, float v) => ax == 0 ? new Vector3(v, 0, 0) : ax == 1 ? new Vector3(0, v, 0) : new Vector3(0, 0, v);

    private static Vector3 FlattenTo(Vector3 p, int ax, float v) =>
        ax == 0 ? new Vector3(v, p.Y, p.Z) : ax == 1 ? new Vector3(p.X, v, p.Z) : new Vector3(p.X, p.Y, v);
}

internal static class VecExt
{
    public static float[] ToArray(this Vector3 v) => new[] { v.X, v.Y, v.Z };
}
