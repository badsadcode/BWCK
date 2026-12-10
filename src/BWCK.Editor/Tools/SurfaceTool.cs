using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

/// <summary>
/// Face selection and texturing. Click a face to select it (Ctrl toggles, Shift adds), then edit
/// material/UVs in the inspector or double-click a material. Drag a selected face to push/pull it.
/// </summary>
public sealed class SurfaceTool : Tool
{
    public SurfaceTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Surface";
    public override string Shortcut => "U";
    public override string Hint => "Click faces (Ctrl toggle, Shift add) · drag a selected face to push/pull it · double-click a material to apply · Shift+double-click selects all faces of the brush";
    public override Cursor? Cursor => Cursors.Hand;

    private EditorDocument.InteractiveEdit? _edit;
    private BrushNode? _brush;
    private int _face = -1;
    private Plane3d _startPlane;
    private Vector3 _worldNormal, _startPoint;
    private bool _pending;
    private Vector2 _startMouse;

    public override bool IsBusy => _edit != null || _pending;

    public override bool MouseDown(ViewportMouse e)
    {
        var hit = Picking.Raycast(Doc, e.Ray, n => n is BrushNode, includeHelpers: false);
        if (hit is not { Node: BrushNode b, Face: >= 0 } h) { if (!e.Ctrl && !e.Shift) Doc.Selection.Clear(); return false; }
        var sel = Doc.Selection;
        bool already = sel.Faces.Any(f => f.Brush == b && f.Face == h.Face);
        if (e.ClickCount == 2 && e.Shift) { sel.SetFaces(Enumerable.Range(0, b.Brush.Faces.Count).Where(i => b.Brush.Polygons[i].Count >= 3).Select(i => (b, i))); return false; }
        if (e.Ctrl) { sel.ToggleFace(b, h.Face); return false; }
        if (e.Shift && !already) { sel.SetFaces(sel.Faces.Append((b, h.Face))); return false; }
        if (!already) sel.SetFaces(new[] { (b, h.Face) });

        _brush = b; _face = h.Face;
        _startPlane = b.Brush.Faces[h.Face].Plane;
        _worldNormal = h.Normal;
        _startPoint = h.Point;
        _startMouse = e.Position;
        _pending = true;
        return true;
    }

    public override void MouseMove(ViewportMouse e)
    {
        if (_pending && Vector2.Distance(e.Position, _startMouse) > 4)
        {
            _pending = false;
            _edit = Doc.BeginInteractive("Push/pull face");
            _edit.Transaction.Modify(_brush!);
        }
        if (_edit == null || _brush == null) return;
        float t = Gizmo.ClosestOnLine(_startPoint, _worldNormal, e.Ray);
        // Convert world distance to local plane distance (node scale aware).
        var localN = _startPlane.Normal.ToVector3();
        var worldLen = Vector3.TransformNormal(localN, _brush.WorldMatrix).Length();
        float worldDist = Ctx.Snap(t);
        _brush.Brush.Faces[_face].Plane = new Plane3d(_startPlane.Normal, _startPlane.Distance + worldDist / MathF.Max(worldLen, 1e-4f));
        _brush.Brush.Invalidate();
        if (!_brush.Brush.IsValid || _brush.Brush.Polygons[_face].Count < 3)
        {
            _brush.Brush.Faces[_face].Plane = _startPlane;
            _brush.Brush.Invalidate();
        }
        _edit.Update();
        Ctx.Status($"Push/pull {worldDist:+0.###;-0.###;0} m");
    }

    public override void MouseUp(ViewportMouse e)
    {
        _pending = false;
        if (_edit == null) return;
        // Faces that collapsed during the drag would leave an invalid selection; keep the brush tidy.
        _edit.Commit();
        _edit = null;
    }

    public override void Cancel()
    {
        _pending = false;
        _edit?.Cancel();
        _edit = null;
    }

    public override bool KeyDown(Key key, ViewportHost? viewport)
    {
        if (key == Key.Escape && IsBusy) { Cancel(); return true; }
        return false;
    }

    public override void DrawOverlay(ViewportHost vp, OverlayBatch o)
    {
        // Show the push/pull axis while dragging.
        if (_edit != null && _brush != null)
            o.Arrow(_startPoint, _startPoint + _worldNormal * Gizmo.WorldLength(vp, _startPoint) * 0.6f, vp.WorldPerPixel(_startPoint) * 2, new Vector4(1, 0.8f, 0.2f, 1), true);
    }
}

/// <summary>
/// Clip tool (2D views): click two points to define a cutting line; Tab cycles which side to keep;
/// Enter applies to the selected brushes; Esc clears.
/// </summary>
public sealed class ClipTool : Tool
{
    public ClipTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Clip";
    public override string Shortcut => "C";
    public override string Hint => "2D views: click two points to define a cut · Tab = keep both / front / back · Enter applies to selected brushes · Esc clears";
    public override Cursor? Cursor => Cursors.Cross;

    private readonly List<Vector3> _points = new();
    private Vector3 _depthAxis;
    private int _keep; // 0 both, 1 front, -1 back
    private Vector3 _hover;

    public override bool MouseDown(ViewportMouse e)
    {
        if (!e.Is2D) { Ctx.Status("Clip points are placed in the 2D views"); return false; }
        if (_points.Count >= 2) _points.Clear();
        _depthAxis = e.Camera.Forward;
        _points.Add(Ctx.Snap(e.Ray.Origin - e.Camera.Forward * Vector3.Dot(e.Ray.Origin, e.Camera.Forward)));
        Ctx.Redraw();
        return false;
    }

    public override void MouseMove(ViewportMouse e)
    {
        if (!e.Is2D) return;
        _hover = Ctx.Snap(e.Ray.Origin - e.Camera.Forward * Vector3.Dot(e.Ray.Origin, e.Camera.Forward));
        if (_points.Count == 1) Ctx.Redraw();
    }

    private Plane3d? CurrentPlane()
    {
        if (_points.Count < 2) return null;
        var dir = _points[1] - _points[0];
        if (dir.LengthSquared() < 1e-8f) return null;
        var n = Vector3.Normalize(Vector3.Cross(dir, _depthAxis));
        return Plane3d.FromPointNormal(Vector3d.From(_points[0]), Vector3d.From(n));
    }

    public override bool KeyDown(Key key, ViewportHost? viewport)
    {
        switch (key)
        {
            case Key.Tab:
                _keep = _keep == 0 ? 1 : _keep == 1 ? -1 : 0;
                Ctx.Status(_keep == 0 ? "Keep both halves" : _keep == 1 ? "Keep the side the arrow points to" : "Keep the side opposite the arrow");
                Ctx.Redraw();
                return true;
            case Key.Enter:
                if (CurrentPlane() is { } plane)
                {
                    try { Ctx.Status(Ctx.Actions.Clip(plane, _keep)); }
                    catch (UserMessageException ex) { Ctx.Status(ex.Message); }
                    _points.Clear();
                }
                return true;
            case Key.Escape when _points.Count > 0:
                _points.Clear();
                Ctx.Redraw();
                return true;
        }
        return false;
    }

    public override void Cancel() => _points.Clear();

    public override void DrawOverlay(ViewportHost vp, OverlayBatch o)
    {
        if (!vp.Camera.IsOrtho || _points.Count == 0) return;
        if (Vector3.Distance(vp.Camera.Forward, _depthAxis) > 0.01f && _points.Count > 0) return; // other view orientation
        var a = _points[0];
        var b = _points.Count > 1 ? _points[1] : _hover;
        var col = new Vector4(1f, 0.3f, 0.3f, 1f);
        var dir = b - a;
        if (dir.LengthSquared() > 1e-6f)
        {
            var d = Vector3.Normalize(dir) * 10000;
            o.Line(a - d, b + d, col with { W = 0.5f }, true);
            o.Line(a, b, col, true);
            var n = Vector3.Normalize(Vector3.Cross(dir, _depthAxis));
            var mid = (a + b) * 0.5f;
            float len = vp.WorldPerPixel(mid) * 40;
            if (_keep >= 0) o.Arrow(mid, mid + n * len, vp.WorldPerPixel(mid) * 2, new Vector4(0.3f, 1f, 0.4f, 1), true);
            if (_keep <= 0) o.Arrow(mid, mid - n * len, vp.WorldPerPixel(mid) * 2, new Vector4(0.3f, 0.7f, 1f, 1), true);
        }
        float s = vp.WorldPerPixel(a) * 4;
        foreach (var p in _points) o.SolidBox(new Vector3(-s), new Vector3(s), Matrix4x4.CreateTranslation(p), col, true);
    }
}
