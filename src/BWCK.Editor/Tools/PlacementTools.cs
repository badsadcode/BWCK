using System.ComponentModel;
using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

/// <summary>Shared helpers for tools that place things where you click.</summary>
public static class Placement
{
    /// <summary>
    /// Where a click lands: surface hit in 3D (or ground plane), view-plane point in 2D (depth from the selection or 0).
    /// </summary>
    public static (Vector3 Point, Vector3 Normal)? Resolve(EditorContext ctx, ViewportMouse e, Func<SceneNode, bool>? filter = null)
    {
        if (e.Is2D)
        {
            var p = e.Ray.Origin;
            int depth = e.Camera.DepthAxis;
            var arr = new[] { p.X, p.Y, p.Z };
            var sel = ctx.Doc.Selection.WorldBounds();
            arr[depth] = sel.IsEmpty ? 0 : new[] { sel.Center.X, sel.Center.Y, sel.Center.Z }[depth];
            return (ctx.Snap(new Vector3(arr[0], arr[1], arr[2])), -e.Camera.Forward);
        }
        var hit = Picking.Raycast(ctx.Doc, e.Ray, filter, includeHelpers: false);
        if (hit != null) return (ctx.Snap(hit.Value.Point), hit.Value.Normal);
        var g = Picking.GroundPoint(e.Ray);
        return g == null ? null : (ctx.Snap(g.Value), Vector3.UnitY);
    }

    /// <summary>Yaw (degrees) facing away from the camera, snapped to 45°.</summary>
    public static float FacingYaw(Camera cam)
    {
        var f = cam.Forward;
        float yaw = MathF.Atan2(-f.X, -f.Z) * MathUtil.Rad2Deg;
        return MathF.Round(yaw / 45f) * 45f;
    }
}

public sealed class EntityToolSettings
{
    [Category("Entity"), DisplayName("Class"), EntityClass, Description("Entity class to place (from the project's entity definitions).")]
    public string ClassName { get; set; } = "player_start";

    [Category("Entity"), DisplayName("Face away from camera"), Description("Rotate new entities to look where the camera looks (snapped to 45°).")]
    public bool AlignToView { get; set; } = true;
}

/// <summary>Click to place an entity. Brush entities wrap the selected brushes (or a new 2 m trigger box).</summary>
public sealed class EntityTool : Tool
{
    public EntityToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public EntityTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Entity";
    public override string Shortcut => "N";
    public override string Hint => "Click to place the selected entity class · brush entities (doors, triggers) wrap the selected brushes";
    public override Cursor? Cursor => Cursors.Cross;

    public override bool MouseDown(ViewportMouse e)
    {
        var def = Doc.EntityDefs.Find(Options.ClassName);
        if (def?.IsBrushEntity == true && Doc.Selection.Brushes().Count > 0)
        {
            Ctx.Status(Ctx.Actions.TieToEntity(Options.ClassName));
            return false;
        }
        var spot = Placement.Resolve(Ctx, e);
        if (spot == null) return false;
        Place(Options.ClassName, spot.Value.Point, spot.Value.Normal, Options.AlignToView ? Placement.FacingYaw(e.Camera) : 0);
        return false;
    }

    public EntityNode Place(string className, Vector3 point, Vector3 normal, float yaw)
    {
        var def = Doc.EntityDefs.Find(className);
        var e = new EntityNode { Name = def != null ? Pretty(className) : className, ClassName = className, Rotation = new Vector3(0, yaw, 0) };
        if (def != null)
        {
            foreach (var p in def.Properties) e.Properties[p.Name] = p.Default;
            var b = def.GetBounds();
            // Sit on the surface: lift by the part of the box below the origin.
            if (normal.Y > 0.7f && !def.OriginAtFeet && !def.IsBrushEntity) point.Y += -b.Min.Y;
        }
        e.Position = point;
        var node = Ctx.Actions.AddNode(e, $"Place {className}");
        if (def?.IsBrushEntity == true)
        {
            // Give it a starter volume so it's visible and useful.
            var box = BrushPrimitives.Box(new Vector3d(-1, 0, -1), new Vector3d(1, 2, 1), className.StartsWith("trigger") ? "trigger" : MaterialDef.DefaultName);
            box.Translate(Vector3d.From(point));
            Doc.Execute("Add volume", tx =>
            {
                var b = EditorActions.CreateBrushNodeFromWorld(tx, box, node, "Volume", null);
                if (className.StartsWith("trigger")) b.Role = BrushRole.Trigger;
            }, ChangeKind.Structure);
            Doc.Selection.Set(node);
        }
        Ctx.Status($"Placed {className}");
        return node;
    }

    private static string Pretty(string className) =>
        string.Join(' ', className.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
}

public sealed class LightToolSettings
{
    [Category("Light")] public LightType Type { get; set; } = LightType.Point;
    [Category("Light")] public ColorRgb Color { get; set; } = ColorRgb.Parse("#fff1d6");
    [Category("Light"), BWCK.Core.Model.Range(0, 100)] public float Intensity { get; set; } = 1.5f;
    [Category("Light"), BWCK.Core.Model.Range(0.1, 500)] public float Range { get; set; } = 10f;
    [Category("Light"), DisplayName("Offset from surface (m)"), BWCK.Core.Model.Range(0, 10)] public float SurfaceOffset { get; set; } = 0.5f;
}

/// <summary>Click a surface to place a light slightly in front of it. Spots point back at the surface.</summary>
public sealed class LightTool : Tool
{
    public LightToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public LightTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Light";
    public override string Shortcut => "L";
    public override string Hint => "Click a surface to place a light (offset along the surface normal) · spot lights aim at the clicked surface";
    public override Cursor? Cursor => Cursors.Cross;

    public override bool MouseDown(ViewportMouse e)
    {
        var spot = Placement.Resolve(Ctx, e);
        if (spot == null) return false;
        var (p, n) = spot.Value;
        var l = new LightNode
        {
            Name = Options.Type + " light", Type = Options.Type, Color = Options.Color, Intensity = Options.Intensity, Range = Options.Range,
            Position = e.Is2D ? p : p + n * Options.SurfaceOffset,
        };
        if (Options.Type != LightType.Point)
        {
            // Aim along -normal (toward the surface): find yaw/pitch so local -Z == -n.
            var dir = Options.Type == LightType.Directional ? Vector3.Normalize(new Vector3(-0.4f, -1f, -0.3f)) : -n;
            float pitch = MathF.Asin(Math.Clamp(dir.Y, -1, 1)) * MathUtil.Rad2Deg;
            float yaw = MathF.Atan2(-dir.X, -dir.Z) * MathUtil.Rad2Deg;
            l.Rotation = new Vector3(pitch, yaw, 0);
        }
        Ctx.Actions.AddNode(l, "Place light");
        return false;
    }
}

public sealed class TerrainToolSettings
{
    [Category("Sculpt")] public TerrainBrushMode Mode { get; set; } = TerrainBrushMode.Raise;
    [Category("Sculpt"), BWCK.Core.Model.Range(0.5, 200)] public float Radius { get; set; } = 6f;
    [Category("Sculpt"), Description("Meters per second (raise/lower) or blend rate (smooth/flatten)."), BWCK.Core.Model.Range(0.01, 50)]
    public float Strength { get; set; } = 2f;
    [Category("Sculpt"), DisplayName("Flatten height"), Description("Ctrl+click on the terrain to pick it.")]
    public float FlattenHeight { get; set; }
}

/// <summary>Sculpt the selected (or first) terrain. Shift inverts raise/lower. Ctrl+click samples flatten height.</summary>
public sealed class TerrainTool : Tool
{
    public TerrainToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public TerrainTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Terrain";
    public override string Shortcut => "T";
    public override string Hint => "Drag on terrain to sculpt · Shift inverts · Ctrl+click picks flatten height · [ ] change radius · no terrain yet? Create ▸ Terrain";
    public override Cursor? Cursor => Cursors.Pen;

    private EditorDocument.InteractiveEdit? _edit;
    private TerrainNode? _terrain;
    private Vector3? _brushPoint;
    private bool _invert;
    private int _seed;

    public override bool IsBusy => _edit != null;

    private TerrainNode? Target() =>
        Doc.Selection.Nodes.OfType<TerrainNode>().FirstOrDefault() ?? Doc.Scene.AllNodes().OfType<TerrainNode>().FirstOrDefault(t => t.IsEffectivelyVisible);

    private PickHit? HitTerrain(ViewportMouse e, TerrainNode t) => Picking.RaycastNode(Doc, t, e.Ray, false);

    public override bool MouseDown(ViewportMouse e)
    {
        var t = Target();
        if (t == null) { Ctx.Status("No terrain in the map — use Create ▸ Terrain first"); return false; }
        var hit = HitTerrain(e, t);
        if (hit == null) return false;
        if (e.Ctrl)
        {
            Matrix4x4.Invert(t.WorldMatrix, out var inv);
            Options.FlattenHeight = Vector3.Transform(hit.Value.Point, inv).Y;
            Ctx.Status($"Flatten height = {Options.FlattenHeight:0.##} m");
            return false;
        }
        _terrain = t;
        _invert = e.Shift;
        _edit = Doc.BeginInteractive("Sculpt terrain");
        _edit.Transaction.Modify(t);
        _brushPoint = hit.Value.Point;
        return true;
    }

    public override void MouseMove(ViewportMouse e)
    {
        var t = _terrain ?? Target();
        if (t == null || e.Is2D) { _brushPoint = null; return; }
        _brushPoint = HitTerrain(e, t)?.Point;
        Ctx.Redraw();
    }

    public override void Tick(ViewportHost viewport, float dt)
    {
        if (_edit == null || _terrain == null || _brushPoint == null) return;
        Matrix4x4.Invert(_terrain.WorldMatrix, out var inv);
        var local = Vector3.Transform(_brushPoint.Value, inv);
        var mode = Options.Mode;
        if (_invert) mode = mode switch { TerrainBrushMode.Raise => TerrainBrushMode.Lower, TerrainBrushMode.Lower => TerrainBrushMode.Raise, _ => mode };
        float strength = mode is TerrainBrushMode.Raise or TerrainBrushMode.Lower or TerrainBrushMode.Noise ? Options.Strength * dt : Math.Clamp(Options.Strength * dt, 0, 1);
        if (_terrain.Sculpt(local, Options.Radius, strength, mode, Options.FlattenHeight, _seed++)) _edit.Update();
    }

    public override void MouseUp(ViewportMouse e)
    {
        _edit?.Commit();
        _edit = null;
        _terrain = null;
    }

    public override void Cancel()
    {
        _edit?.Cancel();
        _edit = null;
        _terrain = null;
    }

    public override bool KeyDown(Key key, ViewportHost? viewport)
    {
        if (key == Key.OemOpenBrackets) { Options.Radius = MathF.Max(0.5f, Options.Radius / 1.25f); Ctx.Status($"Brush radius {Options.Radius:0.#} m"); return true; }
        if (key == Key.OemCloseBrackets) { Options.Radius = MathF.Min(200, Options.Radius * 1.25f); Ctx.Status($"Brush radius {Options.Radius:0.#} m"); return true; }
        return false;
    }

    public override void DrawOverlay(ViewportHost vp, OverlayBatch o)
    {
        var t = _terrain ?? Target();
        if (t == null || _brushPoint == null || vp.Camera.IsOrtho) return;
        // Brush ring conforming to the terrain.
        Matrix4x4.Invert(t.WorldMatrix, out var inv);
        var w = t.WorldMatrix;
        var c = Vector3.Transform(_brushPoint.Value, inv);
        Vector3? prev = null;
        for (int i = 0; i <= 48; i++)
        {
            float a = MathF.PI * 2 * i / 48;
            float x = c.X + MathF.Cos(a) * Options.Radius, z = c.Z + MathF.Sin(a) * Options.Radius;
            var p = Vector3.Transform(new Vector3(x, t.SampleHeight(x, z) + 0.05f, z), w);
            if (prev != null) o.Line(prev.Value, p, new Vector4(1f, 0.85f, 0.3f, 1f), true);
            prev = p;
        }
        o.Line(_brushPoint.Value, _brushPoint.Value + Vector3.UnitY * Options.Radius * 0.3f, new Vector4(1f, 0.85f, 0.3f, 1f), true);
    }
}

public sealed class PathToolSettings
{
    [Category("New path"), Description("What new paths are for (exported as metadata).")]
    public string Purpose { get; set; } = "road";
    [Category("New path"), DisplayName("Road width"), BWCK.Core.Model.Range(0, 50)]
    public float RoadWidth { get; set; } = 7f;
    [Category("New path"), DisplayName("Height above surface"), BWCK.Core.Model.Range(0, 5)]
    public float Lift { get; set; } = 0.02f;
}

/// <summary>Click to add points to the selected path (or start a new one). Drag points to move them. Enter/Esc finishes.</summary>
public sealed class PathTool : Tool
{
    public PathToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public PathTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Path";
    public override string Shortcut => "P";
    public override string Hint => "Click to add points (selected path, or a new one) · drag points to move · Backspace removes the last point · Enter/Esc finishes";
    public override Cursor? Cursor => Cursors.Cross;

    private EditorDocument.InteractiveEdit? _edit;
    private PathNode? _dragPath;
    private int _dragIndex = -1;

    public override bool IsBusy => _edit != null;

    private PathNode? Current => Doc.Selection.Count == 1 ? Doc.Selection.Primary as PathNode : null;

    public override bool MouseDown(ViewportMouse e)
    {
        var path = Current;
        // Grab an existing point?
        if (path != null)
        {
            var w = path.WorldMatrix;
            for (int i = 0; i < path.Points.Count; i++)
            {
                var sp = e.Viewport.WorldToScreen(Vector3.Transform(path.Points[i], w));
                if (sp != null && Vector2.Distance(sp.Value, e.Position) < 8)
                {
                    _dragPath = path; _dragIndex = i;
                    _edit = Doc.BeginInteractive("Move path point");
                    _edit.Transaction.Modify(path);
                    return true;
                }
            }
        }
        var spot = Placement.Resolve(Ctx, e, n => n is not PathNode);
        if (spot == null) return false;
        var p = spot.Value.Point + Vector3.UnitY * (e.Is2D ? 0 : Options.Lift);
        if (path == null)
        {
            var node = new PathNode { Name = "Path", Purpose = Options.Purpose, RoadWidth = Options.RoadWidth, Position = p, Points = { Vector3.Zero } };
            Ctx.Actions.AddNode(node, "New path");
            Ctx.Status("Path started — keep clicking to add points, Enter to finish");
        }
        else
        {
            Matrix4x4.Invert(path.WorldMatrix, out var inv);
            Doc.Execute("Add path point", tx => { tx.Modify(path); path.Points.Add(Vector3.Transform(p, inv)); });
        }
        return false;
    }

    public override void MouseMove(ViewportMouse e)
    {
        if (_edit == null || _dragPath == null) return;
        var spot = Placement.Resolve(Ctx, e, n => n != _dragPath);
        if (spot == null) return;
        Matrix4x4.Invert(_dragPath.WorldMatrix, out var inv);
        _dragPath.Points[_dragIndex] = Vector3.Transform(spot.Value.Point + Vector3.UnitY * (e.Is2D ? 0 : Options.Lift), inv);
        _edit.Update();
    }

    public override void MouseUp(ViewportMouse e)
    {
        _edit?.Commit();
        _edit = null;
        _dragPath = null;
    }

    public override void Cancel()
    {
        _edit?.Cancel();
        _edit = null;
    }

    public override bool KeyDown(Key key, ViewportHost? viewport)
    {
        var path = Current;
        if (key is Key.Enter or Key.Escape && path != null) { Doc.Selection.Clear(); Ctx.Status("Path finished"); return true; }
        if (key == Key.Back && path != null && path.Points.Count > 1)
        {
            Doc.Execute("Remove path point", tx => { tx.Modify(path); path.Points.RemoveAt(path.Points.Count - 1); });
            return true;
        }
        return false;
    }
}
