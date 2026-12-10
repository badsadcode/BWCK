using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

/// <summary>
/// Selection + transform tool. Modes: Select (Q), Move (W), Rotate (E), Scale (R).
///  * Click to select, Ctrl+click toggle, Shift+click add, drag empty space for a marquee.
///  * Drag a selected object to move it (3D: on the ground plane, hold Shift for vertical).
///  * Every viewport shows a gizmo for the current mode (2D: only the axes in the view plane);
///    2D viewports also show resize handles on the selection outline.
///  * 2D views pick like wireframe: smallest object under the cursor wins, click again to cycle (Pick2D).
/// </summary>
public sealed class SelectTool : Tool
{
    public SelectTool(EditorContext ctx) : base(ctx) { }

    public override string Name => Mode switch { GizmoMode.Translate => "Move", GizmoMode.Rotate => "Rotate", GizmoMode.Scale => "Scale", _ => "Select" };
    public override string Shortcut => "Q / W / E / R";
    public override string IconId => "tool-select"; // Name follows the gizmo mode, the toolbar icon doesn't
    public override string Hint => "Click select · Ctrl toggle · Shift add · drag to move (Shift = vertical in 3D) · W/E/R gizmo · 2D: click again to pick the object behind, handles resize";

    /// <summary>Gizmo mode (None = plain select).</summary>
    public GizmoMode Mode { get; set; } = GizmoMode.Translate;

    private enum Drag { None, Pending, Move, Gizmo, Resize, Marquee }
    private Drag _drag;
    private EditorDocument.InteractiveEdit? _edit;
    private readonly Dictionary<SceneNode, (Matrix4x4 World, Brush? Brush)> _initial = new();
    private List<SceneNode> _nodes = new();
    private Vector3 _startWorld, _pivot;
    private Vector2 _startMouse, _mouse;
    private ViewportHost? _dragViewport;
    private GizmoPart _part, _hotPart;
    private Bounds _startBounds;
    private int _hx, _hy; // resize handle (-1, 0, 1 along view right/up)
    private float _startAngle;
    private Vector3 _planeNormal;
    private bool _pickOnRelease;      // 2D: pressed inside the selection; drag = move it, click = re-pick
    private Vector2? _lastPickPos;    // 2D: where the last pick click was (clicking there again cycles)

    public override bool IsBusy => _drag != Drag.None;

    // ======================================================================= input

    public override bool MouseDown(ViewportMouse e)
    {
        _pickOnRelease = false;
        _startMouse = _mouse = e.Position;
        _dragViewport = e.Viewport;
        var sel = Doc.Selection;

        // 1) gizmo
        if (sel.Count > 0 && GizmoVisible(e.Viewport))
        {
            var pivot = CurrentPivot();
            var part = HitGizmo(e.Viewport, pivot, e.Position);
            if (part != GizmoPart.None) { BeginGizmo(e, part, pivot); return true; }
        }
        // 2) resize handles (2D)
        if (sel.Count > 0 && e.Is2D && Mode != GizmoMode.Rotate)
        {
            var h = HitHandle(e.Viewport, e.Position);
            if (h != null) { BeginResize(e, h.Value.X, h.Value.Y); return true; }
        }
        // 3) pick
        if (e.Is2D)
        {
            // 2D views are wireframe, so a wall in front of an object must not hide it (see Pick2D).
            // Pressing inside the selection's outline drags the selection; a click there (no drag) re-picks.
            _startWorld = e.Ray.Origin;
            if (!e.Ctrl && !e.Shift && e.ClickCount == 1 && InsideSelection(e))
            {
                _drag = Drag.Pending;
                _pickOnRelease = true;
                return true;
            }
            var node2D = Pick2D(e, click: true);
            if (node2D != null)
            {
                if (SelectPicked(e, node2D)) return false;
                _drag = Drag.Pending;
                return true;
            }
        }
        else if (Picking.Raycast(Doc, e.Ray) is { } hh)
        {
            if (SelectPicked(e, hh.Node)) return false;
            _drag = Drag.Pending;
            _startWorld = hh.Point;
            return true;
        }
        // 4) marquee
        if (!e.Ctrl && !e.Shift) sel.Clear();
        _drag = Drag.Marquee;
        return true;
    }

    /// <summary>Applies a click on a node to the selection. True if the click is fully handled (no drag).</summary>
    private bool SelectPicked(ViewportMouse e, SceneNode node)
    {
        var sel = Doc.Selection;
        if (e.Ctrl) { sel.Toggle(node); Ctx.Redraw(); return true; }
        if (e.Shift && !sel.Contains(node)) sel.Add(new[] { node });
        else if (!sel.Contains(node)) sel.Set(node);
        if (e.ClickCount == 2 && node.Parent is GroupNode or EntityNode && node.Parent != Doc.Scene.Root)
        {
            sel.Set(node.Parent); // double-click selects the owning group/entity
            return true;
        }
        return false;
    }

    private bool InsideSelection(ViewportMouse e)
    {
        if (Doc.Selection.Count == 0) return false;
        var r = ScreenRect(e.Viewport, Doc.Selection.WorldBounds());
        return r is { } rr && e.Position.X >= rr.Min.X && e.Position.X <= rr.Max.X && e.Position.Y >= rr.Min.Y && e.Position.Y <= rr.Max.Y;
    }

    /// <summary>
    /// Picking for the wireframe 2D views: of everything under the cursor (through the whole depth), the object
    /// with the smallest on-screen outline wins, so a crate inside a room beats the room's walls and the ground.
    /// Clicking again at the same spot cycles to the next object (bigger / behind). Double-click keeps the
    /// current pick so it can climb to the owning group.
    /// </summary>
    private SceneNode? Pick2D(ViewportMouse e, bool click)
    {
        var hits = new List<(SceneNode Node, float Area)>();
        foreach (var node in Doc.Scene.AllNodes())
        {
            if (!node.IsEffectivelyVisible || node.IsEffectivelyLocked) continue;
            if (Picking.RaycastNode(Doc, node, e.Ray) == null) continue;
            var r = ScreenRect(e.Viewport, node.HierarchyBounds());
            hits.Add((node, r is { } rr ? (rr.Max.X - rr.Min.X) * (rr.Max.Y - rr.Min.Y) : float.MaxValue));
        }
        if (hits.Count == 0) { if (click) _lastPickPos = null; return null; }
        var order = hits.OrderBy(h => h.Area).Select(h => h.Node).ToList();
        if (!click) return order[0];

        bool samePlace = _lastPickPos is { } lp && Vector2.Distance(lp, e.Position) < 4;
        _lastPickPos = e.Position;
        int current = Doc.Selection.Primary is { } p ? order.IndexOf(p) : -1;
        int k = current >= 0 && e.ClickCount >= 2 ? current
              : current >= 0 && samePlace ? (current + 1) % order.Count
              : 0;
        if (order.Count > 1) Ctx.Status($"{order[k].Name} · {k + 1} of {order.Count} here, click again for the next");
        return order[k];
    }

    public override void MouseMove(ViewportMouse e)
    {
        _mouse = e.Position;
        switch (_drag)
        {
            case Drag.None:
                UpdateHover(e);
                return;
            case Drag.Pending:
                if (Vector2.Distance(e.Position, _startMouse) > 4) BeginMove(e);
                return;
            case Drag.Move: UpdateMove(e); return;
            case Drag.Gizmo: UpdateGizmo(e); return;
            case Drag.Resize: UpdateResize(e); return;
            case Drag.Marquee: Ctx.Redraw(); return;
        }
    }

    public override void MouseUp(ViewportMouse e)
    {
        switch (_drag)
        {
            case Drag.Move or Drag.Gizmo or Drag.Resize:
                _edit?.Commit();
                Ctx.Status($"{_edit?.Transaction.Name} {_nodes.Count} object(s)");
                break;
            case Drag.Marquee:
                FinishMarquee(e);
                break;
            case Drag.Pending when _pickOnRelease:
                // A click (not a drag) inside the selection: pick what's under the cursor instead.
                if (Pick2D(e, click: true) is { } node) Doc.Selection.Set(node); else Doc.Selection.Clear();
                Ctx.Redraw();
                break;
        }
        _edit = null;
        _drag = Drag.None;
        _pickOnRelease = false;
        _initial.Clear();
    }

    public override void Cancel()
    {
        if (_edit != null && !_edit.IsFinished) _edit.Cancel();
        _edit = null;
        _drag = Drag.None;
        _pickOnRelease = false;
        _initial.Clear();
    }

    public override bool KeyDown(Key key, ViewportHost? vp)
    {
        if (key == Key.Escape && _drag != Drag.None) { Cancel(); return true; }
        // Arrow-key nudge in the active 2D view (PageUp/PageDown move along the view depth).
        if (vp != null && Doc.Selection.Count > 0 && _drag == Drag.None)
        {
            Vector3 dir = key switch
            {
                Key.Left => -vp.Camera.Right, Key.Right => vp.Camera.Right,
                Key.Up => vp.Camera.IsOrtho ? vp.Camera.Up : Flatten(vp.Camera.Forward),
                Key.Down => vp.Camera.IsOrtho ? -vp.Camera.Up : -Flatten(vp.Camera.Forward),
                Key.PageUp => vp.Camera.IsOrtho ? -vp.Camera.Forward : Vector3.UnitY,
                Key.PageDown => vp.Camera.IsOrtho ? vp.Camera.Forward : -Vector3.UnitY,
                _ => Vector3.Zero,
            };
            if (dir != Vector3.Zero)
            {
                dir = AxisSnap(dir) * Ctx.GridSize;
                var nodes = Doc.Selection.TopLevel();
                Doc.Execute("Nudge", tx => EditorActions.TransformNodes(tx, nodes, Matrix4x4.CreateTranslation(dir), false));
                return true;
            }
        }
        return false;
    }

    private static Vector3 Flatten(Vector3 v) { v.Y = 0; return v.LengthSquared() > 0 ? Vector3.Normalize(v) : Vector3.UnitZ; }

    private static Vector3 AxisSnap(Vector3 v)
    {
        var a = Vector3.Abs(v);
        return a.X >= a.Y && a.X >= a.Z ? new Vector3(MathF.Sign(v.X), 0, 0) : a.Y >= a.Z ? new Vector3(0, MathF.Sign(v.Y), 0) : new Vector3(0, 0, MathF.Sign(v.Z));
    }

    private void UpdateHover(ViewportMouse e)
    {
        var old = Ctx.Hovered;
        var oldPart = _hotPart;
        _hotPart = Doc.Selection.Count > 0 && GizmoVisible(e.Viewport)
            ? HitGizmo(e.Viewport, CurrentPivot(), e.Position) : GizmoPart.None;
        Ctx.Hovered = _hotPart != GizmoPart.None ? null : e.Is2D ? Pick2D(e, click: false) : Picking.Raycast(Doc, e.Ray)?.Node;
        if (old != Ctx.Hovered || oldPart != _hotPart) Ctx.Redraw();
    }

    // ======================================================================= drags

    private void Capture(string name)
    {
        _nodes = Doc.Selection.TopLevel().Where(n => !n.IsEffectivelyLocked).ToList();
        _edit = Doc.BeginInteractive(name);
        _initial.Clear();
        foreach (var n in _nodes)
        {
            _edit.Transaction.Modify(n);
            _initial[n] = (n.WorldMatrix, n is BrushNode b ? b.Brush.Clone() : null);
        }
    }

    /// <summary>Applies a world-space delta to every captured node starting from its initial state.</summary>
    private void Apply(Matrix4x4 delta, bool scaling)
    {
        foreach (var n in _nodes)
        {
            var (world, brush) = _initial[n];
            if (brush != null) ((BrushNode)n).Brush = brush.Clone();
            n.SetWorldMatrix(world);
            if (scaling && n is BrushNode b)
            {
                Matrix4x4.Invert(world, out var inv);
                b.Brush.Transform(world * delta * inv);
                EditorActions.RecenterBrush(b);
            }
            else if (scaling && n is LightNode or EntityNode or PathNode)
            {
                // Markers don't scale; they just move with the selection.
                var p = Vector3.Transform(world.Translation, delta);
                n.SetWorldMatrix(world * Matrix4x4.CreateTranslation(p - world.Translation));
            }
            else n.SetWorldMatrix(world * delta);
        }
        _edit?.Update();
    }

    private void BeginMove(ViewportMouse e)
    {
        Capture("Move");
        _drag = Drag.Move;
        _pickOnRelease = false;
        _planeNormal = Vector3.UnitY;
    }

    private void UpdateMove(ViewportMouse e)
    {
        Vector3 delta;
        if (e.Is2D)
        {
            delta = e.Ray.Origin - _startWorld;
            delta -= e.Camera.Forward * Vector3.Dot(delta, e.Camera.Forward);
        }
        else
        {
            bool vertical = e.Shift;
            var n = vertical ? Flatten(e.Camera.Forward) : Vector3.UnitY;
            var p = Gizmo.PlanePoint(e.Ray, _startWorld, n);
            if (p == null) return;
            delta = p.Value - _startWorld;
            if (vertical) delta = new Vector3(0, delta.Y, 0);
            else delta.Y = 0;
        }
        delta = Ctx.Snap(delta);
        Apply(Matrix4x4.CreateTranslation(delta), false);
    }

    private void BeginGizmo(ViewportMouse e, GizmoPart part, Vector3 pivot)
    {
        Capture(Mode switch { GizmoMode.Rotate => "Rotate", GizmoMode.Scale => "Scale", _ => "Move" });
        _drag = Drag.Gizmo;
        _part = part;
        _pivot = pivot;
        _startBounds = Doc.Selection.WorldBounds();
        int axis = Gizmo.AxisIndex(part);
        if (Mode == GizmoMode.Rotate)
        {
            var n = Gizmo.Axis(axis);
            var p = Gizmo.PlanePoint(e.Ray, pivot, n) ?? pivot;
            _startAngle = AngleAround(p - pivot, axis);
        }
        else if (part is GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ)
        {
            var dir = Gizmo.Axis(axis);
            _startWorld = pivot + dir * Gizmo.ClosestOnLine(pivot, dir, e.Ray);
        }
        else if (part is GizmoPart.PlaneXY or GizmoPart.PlaneXZ or GizmoPart.PlaneYZ)
        {
            _planeNormal = Gizmo.Axis(axis);
            _startWorld = Gizmo.PlanePoint(e.Ray, pivot, _planeNormal) ?? pivot;
        }
        else // center: move in the screen plane / uniform scale
        {
            _planeNormal = -e.Camera.Forward;
            _startWorld = Gizmo.PlanePoint(e.Ray, pivot, _planeNormal) ?? pivot;
        }
    }

    private static float AngleAround(Vector3 v, int axis)
    {
        var (a, b) = Gizmo.PlaneAxes(axis);
        return MathF.Atan2(Vector3.Dot(v, b), Vector3.Dot(v, a));
    }

    private void UpdateGizmo(ViewportMouse e)
    {
        int axis = Gizmo.AxisIndex(_part);
        switch (Mode)
        {
            case GizmoMode.Rotate:
            {
                var n = Gizmo.Axis(axis);
                var p = Gizmo.PlanePoint(e.Ray, _pivot, n);
                if (p == null) return;
                float angle = (AngleAround(p.Value - _pivot, axis) - _startAngle) * MathUtil.Rad2Deg;
                if (Ctx.SnapActive) angle = MathF.Round(angle / Ctx.RotationSnapDegrees) * Ctx.RotationSnapDegrees;
                var r = Matrix4x4.CreateFromAxisAngle(n, angle * MathUtil.Deg2Rad);
                Apply(Matrix4x4.CreateTranslation(-_pivot) * r * Matrix4x4.CreateTranslation(_pivot), false);
                Ctx.Status($"Rotate {angle:0.#}°");
                return;
            }
            case GizmoMode.Scale:
            {
                Vector3 s;
                if (_part == GizmoPart.Center)
                {
                    float f = MathF.Max(0.01f, 1 + (e.Position.X - _startMouse.X) / 150f);
                    if (Ctx.SnapActive) f = MathF.Max(0.1f, MathF.Round(f * 10) / 10);
                    s = new Vector3(f);
                }
                else
                {
                    var dir = Gizmo.Axis(axis);
                    float t = Gizmo.ClosestOnLine(_pivot, dir, e.Ray);
                    float t0 = Vector3.Dot(_startWorld - _pivot, dir);
                    float size0 = axis == 0 ? _startBounds.Size.X : axis == 1 ? _startBounds.Size.Y : _startBounds.Size.Z;
                    size0 = MathF.Max(size0, 0.01f);
                    // Map the drag to a new size so snapping lands on whole grid units.
                    float newSize = size0 * MathF.Max(0.01f, t / MathF.Max(MathF.Abs(t0), 1e-3f) * MathF.Sign(t0 == 0 ? 1 : t0));
                    if (Ctx.SnapActive) newSize = MathF.Max(Ctx.GridSize, MathUtil.Snap(newSize, Ctx.GridSize));
                    float f = newSize / size0;
                    s = new Vector3(axis == 0 ? f : 1, axis == 1 ? f : 1, axis == 2 ? f : 1);
                }
                Apply(Matrix4x4.CreateTranslation(-_pivot) * Matrix4x4.CreateScale(s) * Matrix4x4.CreateTranslation(_pivot), true);
                Ctx.Status($"Scale {s.X:0.##} × {s.Y:0.##} × {s.Z:0.##}");
                return;
            }
            default:
            {
                Vector3 delta;
                if (_part is GizmoPart.AxisX or GizmoPart.AxisY or GizmoPart.AxisZ)
                {
                    var dir = Gizmo.Axis(axis);
                    var p = _pivot + dir * Gizmo.ClosestOnLine(_pivot, dir, e.Ray);
                    delta = dir * Vector3.Dot(p - _startWorld, dir);
                }
                else
                {
                    var p = Gizmo.PlanePoint(e.Ray, _pivot, _planeNormal);
                    if (p == null) return;
                    delta = p.Value - _startWorld;
                }
                delta = Ctx.Snap(delta);
                Apply(Matrix4x4.CreateTranslation(delta), false);
                Ctx.Status($"Move {delta.X:0.##}, {delta.Y:0.##}, {delta.Z:0.##}");
                return;
            }
        }
    }

    // ---- 2D resize handles

    private (Vector2 Min, Vector2 Max)? ScreenRect(ViewportHost vp, Bounds b)
    {
        if (b.IsEmpty) return null;
        var r = vp.Camera.Right; var u = vp.Camera.Up;
        var corners = new[] { b.Min, b.Max, new Vector3(b.Min.X, b.Max.Y, b.Min.Z), new Vector3(b.Max.X, b.Min.Y, b.Max.Z),
                              new Vector3(b.Min.X, b.Min.Y, b.Max.Z), new Vector3(b.Max.X, b.Max.Y, b.Min.Z), new Vector3(b.Min.X, b.Max.Y, b.Max.Z), new Vector3(b.Max.X, b.Min.Y, b.Min.Z) };
        var pts = corners.Select(vp.WorldToScreen).Where(p => p != null).Select(p => p!.Value).ToList();
        if (pts.Count == 0) return null;
        return (new Vector2(pts.Min(p => p.X), pts.Min(p => p.Y)), new Vector2(pts.Max(p => p.X), pts.Max(p => p.Y)));
    }

    private (int X, int Y)? HitHandle(ViewportHost vp, Vector2 mouse)
    {
        var rect = ScreenRect(vp, Doc.Selection.WorldBounds());
        if (rect == null) return null;
        var (min, max) = rect.Value;
        for (int hx = -1; hx <= 1; hx++)
        for (int hy = -1; hy <= 1; hy++)
        {
            if (hx == 0 && hy == 0) continue;
            var p = HandlePos(min, max, hx, hy);
            if (MathF.Abs(p.X - mouse.X) <= 6 && MathF.Abs(p.Y - mouse.Y) <= 6) return (hx, hy);
        }
        return null;
    }

    /// <summary>Screen position of a handle; hy = +1 means "up" on screen (smaller pixel Y).</summary>
    private static Vector2 HandlePos(Vector2 min, Vector2 max, int hx, int hy) =>
        new(hx < 0 ? min.X : hx > 0 ? max.X : (min.X + max.X) * 0.5f, hy > 0 ? min.Y : hy < 0 ? max.Y : (min.Y + max.Y) * 0.5f);

    private void BeginResize(ViewportMouse e, int hx, int hy)
    {
        Capture("Resize");
        _drag = Drag.Resize;
        _hx = hx; _hy = hy;
        _startBounds = Doc.Selection.WorldBounds();
        _startWorld = e.Ray.Origin;
    }

    private void UpdateResize(ViewportMouse e)
    {
        var cam = e.Camera;
        var right = cam.Right; var up = cam.Up;
        var b = _startBounds;
        float r0 = MathF.Min(Vector3.Dot(b.Min, right), Vector3.Dot(b.Max, right)), r1 = MathF.Max(Vector3.Dot(b.Min, right), Vector3.Dot(b.Max, right));
        float u0 = MathF.Min(Vector3.Dot(b.Min, up), Vector3.Dot(b.Max, up)), u1 = MathF.Max(Vector3.Dot(b.Min, up), Vector3.Dot(b.Max, up));
        float mr = Ctx.Snap(Vector3.Dot(e.Ray.Origin, right)), mu = Ctx.Snap(Vector3.Dot(e.Ray.Origin, up));
        float minSize = Ctx.SnapActive ? Ctx.GridSize : 0.01f;
        float nr0 = r0, nr1 = r1, nu0 = u0, nu1 = u1;
        if (_hx < 0) nr0 = MathF.Min(mr, r1 - minSize); else if (_hx > 0) nr1 = MathF.Max(mr, r0 + minSize);
        if (_hy < 0) nu0 = MathF.Min(mu, u1 - minSize); else if (_hy > 0) nu1 = MathF.Max(mu, u0 + minSize);
        float sr = (nr1 - nr0) / MathF.Max(r1 - r0, 1e-4f), su = (nu1 - nu0) / MathF.Max(u1 - u0, 1e-4f);
        float ar = _hx < 0 ? r1 : r0, au = _hy < 0 ? u1 : u0; // anchors (fixed edges)
        // Build the scale in world axes: right/up are ± unit axes in ortho views.
        var scale = Vector3.One;
        Accumulate(ref scale, right, sr);
        Accumulate(ref scale, up, su);
        var anchor = right * ar + up * au;
        // Translation that keeps the anchor fixed after scaling along the absolute axes.
        var absRight = Vector3.Abs(right); var absUp = Vector3.Abs(up);
        var anchorW = absRight * Vector3.Dot(anchor, right) * Sign(right) + absUp * Vector3.Dot(anchor, up) * Sign(up);
        var m = Matrix4x4.CreateTranslation(-anchorW) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(anchorW);
        Apply(m, true);
        Ctx.Status($"Size {nr1 - nr0:0.###} × {nu1 - nu0:0.###} m");
    }

    private static float Sign(Vector3 axis) => axis.X + axis.Y + axis.Z;

    private static void Accumulate(ref Vector3 scale, Vector3 axis, float s)
    {
        if (MathF.Abs(axis.X) > 0.5f) scale.X = s;
        else if (MathF.Abs(axis.Y) > 0.5f) scale.Y = s;
        else scale.Z = s;
    }

    // ---- marquee

    private void FinishMarquee(ViewportMouse e)
    {
        var a = Vector2.Min(_startMouse, e.Position);
        var b = Vector2.Max(_startMouse, e.Position);
        if (b.X - a.X < 3 && b.Y - a.Y < 3) { Ctx.Redraw(); return; }
        var found = new List<SceneNode>();
        void Visit(SceneNode n)
        {
            if (!n.IsEffectivelyVisible || n.IsEffectivelyLocked) return;
            var bb = n.HierarchyBounds();
            if (!bb.IsEmpty)
            {
                bool inside;
                if (e.Is2D)
                {
                    var r = ScreenRect(e.Viewport, bb);
                    inside = r != null && r.Value.Min.X >= a.X && r.Value.Max.X <= b.X && r.Value.Min.Y >= a.Y && r.Value.Max.Y <= b.Y;
                }
                else
                {
                    var c = e.Viewport.WorldToScreen(bb.Center);
                    inside = c != null && c.Value.X >= a.X && c.Value.X <= b.X && c.Value.Y >= a.Y && c.Value.Y <= b.Y;
                }
                if (inside) { found.Add(n); return; }
            }
            foreach (var c in n.Children) Visit(c);
        }
        foreach (var n in Doc.Scene.Root.Children) Visit(n);
        if (e.Ctrl || e.Shift) Doc.Selection.Add(found); else Doc.Selection.Set(found);
        Ctx.Status($"Selected {Doc.Selection.Count} object(s)");
    }

    // ======================================================================= drawing

    private bool GizmoVisible(ViewportHost vp) => Mode != GizmoMode.None;

    /// <summary>Axis filters for the gizmo: 3D shows all; 2D rotate shows only the ring around the view depth
    /// axis, 2D move/scale show everything except the depth axis (it points into the screen).</summary>
    private (int Only, int Skip) GizmoAxes(ViewportHost vp) =>
        !vp.Camera.IsOrtho ? (-1, -1) : Mode == GizmoMode.Rotate ? (vp.Camera.DepthAxis, -1) : (-1, vp.Camera.DepthAxis);

    private GizmoPart HitGizmo(ViewportHost vp, Vector3 pivot, Vector2 mouse)
    {
        var (only, skip) = GizmoAxes(vp);
        return Gizmo.HitTest(vp, Mode, pivot, mouse, only, skip);
    }

    private Vector3 CurrentPivot()
    {
        if (_drag == Drag.Gizmo && Mode == GizmoMode.Rotate) return _pivot;
        var sel = Doc.Selection;
        if (sel.Count == 1 && sel.Primary is { } p && p is not GroupNode) return p.WorldPosition;
        return sel.WorldBounds().Center;
    }

    public override void DrawOverlay(ViewportHost vp, OverlayBatch o)
    {
        var sel = Doc.Selection;
        if (_drag == Drag.Marquee && vp == _dragViewport)
        {
            var c = new Vector4(1f, 0.6f, 0.2f, 1f);
            Vector3 P(Vector2 s) { var r = vp.RayAt(new System.Windows.Point(s.X, s.Y)); return vp.Camera.IsOrtho ? r.Origin + r.Direction * 1 : r.At(0.5f); }
            var p0 = P(_startMouse); var p1 = P(new Vector2(_mouse.X, _startMouse.Y)); var p2 = P(_mouse); var p3 = P(new Vector2(_startMouse.X, _mouse.Y));
            o.Line(p0, p1, c, true); o.Line(p1, p2, c, true); o.Line(p2, p3, c, true); o.Line(p3, p0, c, true);
        }
        if (sel.Count == 0) return;
        if (GizmoVisible(vp))
        {
            var (only, skip) = GizmoAxes(vp);
            Gizmo.Draw(vp, o, Mode, CurrentPivot(), _drag == Drag.Gizmo ? _part : _hotPart, only, skip);
        }
        if (vp.Camera.IsOrtho && Mode != GizmoMode.Rotate)
        {
            var bounds = sel.WorldBounds();
            var rect = ScreenRect(vp, bounds);
            if (rect == null) return;
            var (min, max) = rect.Value;
            float wpp = vp.WorldPerPixel(bounds.Center);
            for (int hx = -1; hx <= 1; hx++)
            for (int hy = -1; hy <= 1; hy++)
            {
                if (hx == 0 && hy == 0) continue;
                var sp = HandlePos(min, max, hx, hy);
                var r = vp.RayAt(new System.Windows.Point(sp.X, sp.Y));
                var wp = r.Origin + r.Direction * 1;
                float s = wpp * 4;
                var axisR = vp.Camera.Right * s; var axisU = vp.Camera.Up * s;
                o.Quad(wp - axisR - axisU, wp + axisR - axisU, wp + axisR + axisU, wp - axisR + axisU, new Vector4(1f, 0.55f, 0.2f, 1f), true);
            }
        }
    }
}
