using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

/// <summary>Vertex tool options (shown in the Tool tab).</summary>
public sealed class VertexToolSettings
{
    [System.ComponentModel.Category("Handles"), System.ComponentModel.DisplayName("Edge handles"),
     System.ComponentModel.Description("Show a handle in the middle of every edge (drag it to move both ends).")]
    public bool ShowEdges { get; set; } = true;

    [System.ComponentModel.Category("Handles"), System.ComponentModel.DisplayName("Face handles"),
     System.ComponentModel.Description("Show a handle in the middle of every face (drag it to move the whole face).")]
    public bool ShowFaces { get; set; } = true;
}

/// <summary>
/// Vertex editing of the selected brushes. Corners, edge midpoints and face centres get handles; dragging moves
/// the corners they stand for and the brush is rebuilt as a convex hull (see <see cref="VertexEdit"/>).
/// <list type="bullet">
///   <item>Click a handle to select it, Shift+click to add/remove, drag empty space to box-select corners.</item>
///   <item>2D views move in the view plane. The 3D view moves horizontally; hold Alt (before or during the
///   drag) to move vertically. Switching mid-drag keeps the movement made so far on the other axes.</item>
///   <item>Delete removes the selected corners (cut a corner off a box). Clicking another brush switches to it.</item>
/// </list>
/// Selected corners are remembered as (brush, local position) pairs, so they survive rebuilds and undo as long
/// as the corner still exists.
/// </summary>
public sealed class VertexTool : Tool
{
    public VertexTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Vertex";
    public override string Shortcut => "V";
    public override string Hint => "Drag corners / edge / face handles · Shift+click adds · drag empty space to box-select · hold Alt (3D) to drag up/down · Del removes corners";
    public override Cursor? Cursor => Cursors.Cross;

    // Alt+click on a handle is ours (vertical move); Alt+click anywhere else still orbits the camera.
    public override bool WantsAltClick(ViewportMouse e) => HitHandle(e.Viewport, e.Position) != null;

    public VertexToolSettings Options { get; } = new();
    public override object? Settings => Options;

    private enum HandleKind { Vertex, Edge, Face }

    /// <summary>A handle stands for one or more corners (local positions) of one brush.</summary>
    private sealed record Handle(HandleKind Kind, BrushNode Node, Vector3d[] Corners, Vector3 World);

    private readonly List<(BrushNode Node, Vector3d Local)> _selected = new();
    private Handle? _hover;

    // Drag state
    private enum Drag { None, Pending, Move, Marquee }
    private Drag _drag;
    private EditorDocument.InteractiveEdit? _edit;
    private Vector2 _startMouse, _mouse;
    private ViewportHost? _dragViewport;
    private Vector3 _startWorld;          // world position of the handle that was grabbed
    private Vector3 _lastDelta;
    private bool _grabbedCorner;          // corners snap to grid positions, edges/faces snap their offset
    private readonly Dictionary<BrushNode, (Brush Brush, List<Vector3d> Corners)> _start = new();

    public override bool IsBusy => _drag != Drag.None;

    // ======================================================================= handles

    private readonly Dictionary<BrushNode, (int Revision, Brush Brush, Matrix4x4 World, List<Handle> Handles)> _cache = new();

    private IEnumerable<BrushNode> EditableBrushes() =>
        Doc.Selection.Brushes().Where(b => b.IsEffectivelyVisible && !b.IsEffectivelyLocked);

    private List<Handle> HandlesOf(BrushNode node)
    {
        var world = node.WorldMatrix;
        if (_cache.TryGetValue(node, out var c) && c.Revision == node.Revision && ReferenceEquals(c.Brush, node.Brush) && c.World == world)
            return c.Handles;
        var list = new List<Handle>();
        var brush = node.Brush;
        Vector3 W(Vector3d p) => Vector3.Transform(p.ToVector3(), world);
        foreach (var v in brush.Vertices()) list.Add(new Handle(HandleKind.Vertex, node, new[] { v }, W(v)));
        foreach (var (a, b) in brush.Edges()) list.Add(new Handle(HandleKind.Edge, node, new[] { a, b }, W((a + b) * 0.5)));
        foreach (var poly in brush.Polygons)
            if (poly.Count >= 3) list.Add(new Handle(HandleKind.Face, node, poly.ToArray(), W(Polygon.Center(poly))));
        _cache[node] = (node.Revision, brush, world, list);
        return list;
    }

    private IEnumerable<Handle> AllHandles()
    {
        foreach (var b in EditableBrushes())
            foreach (var h in HandlesOf(b))
                if (h.Kind == HandleKind.Vertex || (h.Kind == HandleKind.Edge && Options.ShowEdges) || (h.Kind == HandleKind.Face && Options.ShowFaces))
                    yield return h;
    }

    private bool IsSelected(BrushNode node, Vector3d corner) => _selected.Any(s => s.Node == node && s.Local.ApproxEquals(corner, VertexEdit.Epsilon));
    private bool IsSelected(Handle h) => h.Corners.All(c => IsSelected(h.Node, c));

    /// <summary>Closest handle under the mouse (within 8 px). Corners win over edges, edges over faces.</summary>
    private Handle? HitHandle(ViewportHost vp, Vector2 mouse)
    {
        Handle? best = null;
        float bestScore = float.MaxValue;
        foreach (var h in AllHandles())
        {
            var sp = vp.WorldToScreen(h.World);
            if (sp == null) continue;
            float d = Vector2.Distance(sp.Value, mouse);
            float radius = h.Kind == HandleKind.Vertex ? 8 : 6;
            if (d > radius) continue;
            // Kind first, then screen distance, then (3D) closeness to the camera.
            float score = (int)h.Kind * 1000 + d * 10 + (vp.Camera.IsOrtho ? 0 : Vector3.Distance(vp.Camera.Position, h.World) * 0.01f);
            if (score < bestScore) { bestScore = score; best = h; }
        }
        return best;
    }

    /// <summary>Drop selected corners that no longer exist (undo, other edits, brush deselected).</summary>
    private void PruneSelection()
    {
        var brushes = EditableBrushes().ToHashSet();
        _selected.RemoveAll(s => !brushes.Contains(s.Node) || !HandlesOf(s.Node).Any(h => h.Kind == HandleKind.Vertex && h.Corners[0].ApproxEquals(s.Local, VertexEdit.Epsilon)));
    }

    // ======================================================================= input

    public override void Activate()
    {
        // Face selection indices would go stale once brushes are rebuilt; vertex editing works on whole brushes.
        if (Doc.Selection.Faces.Count > 0) Doc.Selection.SetFaces(Array.Empty<(BrushNode, int)>());
        if (!EditableBrushes().Any()) Ctx.Status("Vertex tool: select one or more brushes first (or click one)");
    }

    public override void Deactivate() { _selected.Clear(); _cache.Clear(); }

    public override bool MouseDown(ViewportMouse e)
    {
        PruneSelection();
        _startMouse = _mouse = e.Position;
        _dragViewport = e.Viewport;

        var h = HitHandle(e.Viewport, e.Position);
        if (h != null)
        {
            if (e.Shift)
            {
                // Toggle: if the whole handle is selected, deselect its corners, otherwise add them.
                if (IsSelected(h)) _selected.RemoveAll(s => s.Node == h.Node && h.Corners.Any(c => c.ApproxEquals(s.Local, VertexEdit.Epsilon)));
                else foreach (var c in h.Corners) if (!IsSelected(h.Node, c)) _selected.Add((h.Node, c));
                Ctx.Redraw();
                if (!IsSelected(h)) return false;
            }
            else if (!IsSelected(h))
            {
                _selected.Clear();
                foreach (var c in h.Corners) _selected.Add((h.Node, c));
            }
            _startWorld = h.World;
            _grabbedCorner = h.Kind == HandleKind.Vertex;
            _drag = Drag.Pending;
            return true;
        }

        // Clicked a brush that isn't being edited: switch to it.
        var hit = Picking.Raycast(Doc, e.Ray, n => n is BrushNode, includeHelpers: false);
        if (hit is { Node: BrushNode b } && !EditableBrushes().Contains(b))
        {
            if (e.Shift) Doc.Selection.Add(new SceneNode[] { b }); else { Doc.Selection.Set(b); _selected.Clear(); }
            return false;
        }

        _drag = Drag.Marquee;
        return true;
    }

    public override void MouseMove(ViewportMouse e)
    {
        _mouse = e.Position;
        switch (_drag)
        {
            case Drag.None:
                var hov = HitHandle(e.Viewport, e.Position);
                if (hov != _hover) { _hover = hov; Ctx.Redraw(); }
                return;
            case Drag.Marquee:
                Ctx.Redraw();
                return;
            case Drag.Pending:
                if (Vector2.Distance(e.Position, _startMouse) < 4) return;
                BeginMove();
                break;
        }
        if (_drag == Drag.Move) UpdateMove(e);
    }

    public override void MouseUp(ViewportMouse e)
    {
        switch (_drag)
        {
            case Drag.Move:
                _edit?.Commit();
                // Remember the corners at their new positions so they stay selected.
                foreach (var (node, (_, corners)) in _start)
                {
                    var ld = LocalDelta(node, _lastDelta);
                    _selected.RemoveAll(s => s.Node == node);
                    foreach (var c in corners) if (!IsSelected(node, c + ld)) _selected.Add((node, c + ld));
                }
                break;
            case Drag.Marquee:
                FinishMarquee(e);
                break;
        }
        _edit = null;
        _start.Clear();
        _drag = Drag.None;
        Ctx.Redraw();
    }

    private void BeginMove()
    {
        _start.Clear();
        foreach (var g in _selected.GroupBy(s => s.Node))
            _start[g.Key] = (g.Key.Brush.Clone(), g.Select(s => s.Local).ToList());
        if (_start.Count == 0) { _drag = Drag.None; return; }
        _edit = Doc.BeginInteractive(_selected.Count == 1 ? "Move vertex" : "Move vertices");
        foreach (var node in _start.Keys) _edit.Transaction.Modify(node);
        _lastDelta = Vector3.Zero;
        _drag = Drag.Move;
    }

    /// <summary>World-space delta → the node's local space (rotation/scale aware, translation ignored).</summary>
    private static Vector3d LocalDelta(SceneNode node, Vector3 worldDelta)
    {
        Matrix4x4.Invert(node.WorldMatrix, out var inv);
        return Vector3d.From(Vector3.TransformNormal(worldDelta, inv));
    }

    private void UpdateMove(ViewportMouse e)
    {
        var cam = e.Camera;
        Vector3 target;
        if (cam.IsOrtho)
        {
            // In the view plane through the grabbed handle; snap, then keep the depth coordinate.
            var n = cam.Forward;
            var t = e.Ray.IntersectPlane(n, Vector3.Dot(n, _startWorld));
            var p = t.HasValue ? e.Ray.At(t.Value) : e.Ray.Origin;
            target = SnapTarget(p);
            target -= n * Vector3.Dot(target - _startWorld, n);
        }
        else
        {
            // Where the handle is now: Alt can be pressed or released mid-drag, and each mode keeps
            // what the other one did (vertical keeps X/Z, horizontal keeps Y).
            var current = _startWorld + _lastDelta;
            if (e.Alt)
            {
                // Vertical: plane through the handle containing the Y axis, facing the camera.
                var n = cam.Forward with { Y = 0 };
                if (n.LengthSquared() < 1e-6f) n = Vector3.UnitZ;
                n = Vector3.Normalize(n);
                var t = e.Ray.IntersectPlane(n, Vector3.Dot(n, current));
                if (t == null) return;
                target = current with { Y = SnapTarget(e.Ray.At(t.Value)).Y };
            }
            else
            {
                var t = e.Ray.IntersectPlane(Vector3.UnitY, current.Y);
                if (t == null) return;
                target = SnapTarget(e.Ray.At(t.Value)) with { Y = current.Y };
            }
        }

        var delta = target - _startWorld;
        if (delta == _lastDelta) return;

        // Apply to every brush; if any brush refuses, keep the last valid state.
        var results = new List<(BrushNode Node, Brush Brush)>();
        foreach (var (node, (startBrush, corners)) in _start)
        {
            if (delta == Vector3.Zero) { results.Add((node, startBrush.Clone())); continue; }
            var r = VertexEdit.MoveVertices(startBrush, corners, LocalDelta(node, delta), out var error);
            if (r == null) { Ctx.Status($"Can't move there: {error}"); return; }
            results.Add((node, r));
        }
        foreach (var (node, brush) in results) node.Brush = brush;
        _lastDelta = delta;
        _edit!.Update();
        Ctx.Status($"Move {delta.X:0.###}, {delta.Y:0.###}, {delta.Z:0.###}");
    }

    private Vector3 SnapTarget(Vector3 p) => _grabbedCorner ? Ctx.Snap(p) : _startWorld + Ctx.Snap(p - _startWorld);

    private void FinishMarquee(ViewportMouse e)
    {
        var a = Vector2.Min(_startMouse, e.Position);
        var b = Vector2.Max(_startMouse, e.Position);
        if (b.X - a.X < 3 && b.Y - a.Y < 3)
        {
            if (!e.Shift) _selected.Clear(); // plain click on empty space
            return;
        }
        if (!e.Shift) _selected.Clear();
        foreach (var h in AllHandles().Where(h => h.Kind == HandleKind.Vertex))
        {
            var sp = e.Viewport.WorldToScreen(h.World);
            if (sp is { } s && s.X >= a.X && s.X <= b.X && s.Y >= a.Y && s.Y <= b.Y && !IsSelected(h.Node, h.Corners[0]))
                _selected.Add((h.Node, h.Corners[0]));
        }
        Ctx.Status($"{_selected.Count} corner(s) selected");
    }

    public override bool KeyDown(Key key, ViewportHost? viewport)
    {
        switch (key)
        {
            case Key.Escape when _drag != Drag.None:
                Cancel();
                return true;
            case Key.Escape when _selected.Count > 0:
                _selected.Clear();
                Ctx.Redraw();
                return true;
            case Key.Delete or Key.Back when _selected.Count > 0 && _drag == Drag.None:
                RemoveSelected();
                return true;
        }
        return false;
    }

    private void RemoveSelected()
    {
        PruneSelection();
        var groups = _selected.GroupBy(s => s.Node).ToList();
        var results = new List<(BrushNode, Brush)>();
        foreach (var g in groups)
        {
            var r = VertexEdit.RemoveVertices(g.Key.Brush, g.Select(s => s.Local).ToList(), out var error);
            if (r == null) { Ctx.Status($"Can't remove: {error}"); return; }
            results.Add((g.Key, r));
        }
        Doc.Execute(_selected.Count == 1 ? "Remove vertex" : "Remove vertices", tx =>
        {
            foreach (var (node, brush) in results) { tx.Modify(node); node.Brush = brush; }
        });
        _selected.Clear();
    }

    public override void Cancel()
    {
        _edit?.Cancel();
        _edit = null;
        _start.Clear();
        _drag = Drag.None;
        Ctx.Redraw();
    }

    // ======================================================================= drawing

    private static readonly Vector4 VertexColor = new(0.95f, 0.95f, 0.95f, 1f);
    private static readonly Vector4 EdgeColor = new(0.35f, 0.8f, 1f, 1f);
    private static readonly Vector4 FaceColor = new(0.78f, 0.49f, 1f, 1f);
    private static readonly Vector4 SelectedColor = new(1f, 0.55f, 0.15f, 1f);
    private static readonly Vector4 HoverColor = new(1f, 0.95f, 0.3f, 1f);

    public override void DrawOverlay(ViewportHost vp, OverlayBatch o)
    {
        var cam = vp.Camera;
        foreach (var h in AllHandles())
        {
            bool sel = IsSelected(h);
            bool hover = _hover != null && h.Node == _hover.Node && h.Kind == _hover.Kind && h.World == _hover.World;
            float px = h.Kind == HandleKind.Vertex ? 4f : 3f;
            if (hover || sel) px += 1f;
            var color = hover ? HoverColor : sel ? SelectedColor : h.Kind switch { HandleKind.Edge => EdgeColor, HandleKind.Face => FaceColor, _ => VertexColor };
            float s = vp.WorldPerPixel(h.World) * px;
            var r = cam.Right * s; var u = cam.Up * s;
            if (h.Kind == HandleKind.Face)
            {
                // Diamond for faces, so the three kinds can be told apart without colour.
                o.Quad(h.World - u, h.World + r, h.World + u, h.World - r, color, true);
            }
            else o.Quad(h.World - r - u, h.World + r - u, h.World + r + u, h.World - r + u, color, true);
        }

        if (_drag == Drag.Marquee && vp == _dragViewport)
        {
            var c = new Vector4(1f, 0.6f, 0.2f, 1f);
            Vector3 P(Vector2 sp) { var ray = vp.RayAt(new System.Windows.Point(sp.X, sp.Y)); return cam.IsOrtho ? ray.Origin + ray.Direction * 1 : ray.At(0.5f); }
            var p0 = P(_startMouse); var p1 = P(new Vector2(_mouse.X, _startMouse.Y)); var p2 = P(_mouse); var p3 = P(new Vector2(_startMouse.X, _mouse.Y));
            o.Line(p0, p1, c, true); o.Line(p1, p2, c, true); o.Line(p2, p3, c, true); o.Line(p3, p0, c, true);
        }

        if (_drag == Drag.Move && _lastDelta != Vector3.Zero)
            o.Line(_startWorld, _startWorld + _lastDelta, SelectedColor with { W = 0.7f }, true);
    }
}
