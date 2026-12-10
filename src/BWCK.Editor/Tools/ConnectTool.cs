using System.ComponentModel;
using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Blueprints;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Core.Serialization;
using BWCK.Core.Undo;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;
using BWCK.Rendering;

namespace BWCK.Editor.Tools;

public enum ConnectMode { Corridor, Teleporter }

public sealed class ConnectToolSettings
{
    [Category("Connect"), Description("Corridor: click a wall in each room. Teleporter: click a floor spot, then the destination.")]
    public ConnectMode Mode { get; set; } = ConnectMode.Corridor;

    [Category("Corridor"), DisplayName("Width (m)"), BWCK.Core.Model.Range(1, 20)] public float Width { get; set; } = 3f;
    [Category("Corridor"), DisplayName("Height (m)"), BWCK.Core.Model.Range(2, 20)] public float Height { get; set; } = 3f;
    [Category("Corridor"), DisplayName("Wall thickness (m)"), BWCK.Core.Model.Range(0.1, 4)] public float Wall { get; set; } = 0.5f;
    [Category("Corridor"), Description("Floors at different heights: stairs (on) or a ramp (off).")] public bool Stairs { get; set; } = true;
    [Category("Corridor"), DisplayName("Step height (m)"), BWCK.Core.Model.Range(0.05, 1)] public float StepHeight { get; set; } = 0.25f;
    [Category("Corridor"), DisplayName("Cut doorways"), Description("Cut the openings into the rooms' walls (off: just the corridor).")]
    public bool CutDoors { get; set; } = true;
    [Category("Corridor"), DisplayName("Wall material"), MaterialName] public string WallMaterial { get; set; } = "gen_wall";
    [Category("Corridor"), DisplayName("Floor material"), MaterialName] public string FloorMaterial { get; set; } = "gen_floor";
    [Category("Corridor"), DisplayName("Ceiling material"), MaterialName] public string CeilingMaterial { get; set; } = "gen_ceiling";

    [Category("Teleporter"), DisplayName("Two-way"), Description("Also add a teleporter back from the destination.")]
    public bool TwoWay { get; set; } = false;

    public CorridorSpec Spec() => new()
    {
        Width = Width, Height = Height, Wall = Wall, Stairs = Stairs, StepHeight = StepHeight,
        WallMaterial = WallMaterial, FloorMaterial = FloorMaterial, CeilingMaterial = CeilingMaterial,
    };
}

/// <summary>
/// Joins two parts of a level (two generated levels side by side, say): click a wall in one room and a wall in the
/// other, and get a corridor between them (stairs or a ramp if the floors differ) with the doorways cut. Or, in
/// Teleporter mode, click two floor spots for a linked teleporter / destination pair. Geometry: Core's <see cref="Connect"/>.
/// 3D views only (walls need a height).
/// </summary>
public sealed class ConnectTool : Tool
{
    public ConnectToolSettings Options { get; } = new();
    public override object? Settings => Options;
    public ConnectTool(EditorContext ctx) : base(ctx) { }

    public override string Name => "Connect";
    public override string Shortcut => "J";
    public override string Hint => Options.Mode == ConnectMode.Corridor
        ? (_first == null ? "Corridor: click a wall of the first room (3D view)" : "Click a wall of the second room · Esc to start over")
        : (_firstSpot == null ? "Teleporter: click the floor where it should be" : "Click the floor at the destination (you'll face the way the camera looks) · Esc to start over");
    public override Cursor? Cursor => Cursors.Cross;

    private Doorway? _first, _hover;
    private Vector3? _firstSpot, _hoverSpot;

    public override void Activate() { Cancel(); }

    public override bool MouseDown(ViewportMouse e)
    {
        if (e.Button != MouseButton.Left) return false;
        if (e.Is2D) { Ctx.Status("Connect works in the 3D view: it needs to see the walls"); return false; }
        if (Options.Mode == ConnectMode.Corridor)
        {
            var d = DoorwayAt(e.Ray);
            if (d == null) { Ctx.Status("Click a wall (from inside the room)"); return false; }
            if (_first == null) { _first = d; Ctx.Status("First doorway set: now click a wall in the other room"); }
            else { BuildCorridor(_first.Value, d.Value); _first = null; }
        }
        else
        {
            var spot = FloorAt(e.Ray);
            if (spot == null) { Ctx.Status("Click a floor"); return false; }
            if (_firstSpot == null) { _firstSpot = spot; Ctx.Status("Teleporter set: now click the destination floor"); }
            else { BuildTeleporter(_firstSpot.Value, spot.Value, Placement.FacingYaw(e.Camera)); _firstSpot = null; }
        }
        Ctx.Redraw();
        return false;
    }

    public override void MouseMove(ViewportMouse e)
    {
        if (e.Is2D) return;
        if (Options.Mode == ConnectMode.Corridor) _hover = DoorwayAt(e.Ray);
        else _hoverSpot = FloorAt(e.Ray);
        Ctx.Redraw();
    }

    public override void Cancel() { _first = _hover = null; _firstSpot = _hoverSpot = null; }

    // ------------------------------------------------------------------ picking

    private static bool IsWorldBrush(SceneNode n) => n is BrushNode { Role: BrushRole.Solid or BrushRole.VisualOnly } && n.Parent is not EntityNode;

    /// <summary>The doorway for a click on a wall: on the wall's face, at the floor below, snapped along the wall.</summary>
    private Doorway? DoorwayAt(Ray ray)
    {
        var hit = Picking.Raycast(Doc, ray, IsWorldBrush, includeHelpers: false);
        if (hit is not { } h || MathF.Abs(h.Normal.Y) > 0.5f) return null;
        var outward = Connect.SnapAxis(-h.Normal);
        var p = h.Point;
        // Snap along the wall only (the face itself stays where it is).
        if (outward.X != 0) p.Z = Ctx.Snap(p.Z); else p.X = Ctx.Snap(p.X);
        // Floor: straight down from just inside the room.
        var inside = p - outward * 0.3f;
        var down = Picking.Raycast(Doc, new Ray(inside, -Vector3.UnitY), IsWorldBrush, includeHelpers: false);
        p.Y = down is { } f && f.Normal.Y > 0.5f ? f.Point.Y : p.Y - 1f;
        // Wall thickness: come back towards the door from 10 m outside, at mid-door height.
        const float far = 10f;
        var probe = Picking.Raycast(Doc, new Ray(p + outward * far + Vector3.UnitY * 1.2f, -outward), IsWorldBrush, includeHelpers: false);
        float thick = probe is { } t ? far - t.Distance : Options.Wall;
        if (thick < 0.05f || thick > 4f) thick = Options.Wall;
        return new Doorway(p, outward, MathF.Round(thick * 1000) / 1000);
    }

    private Vector3? FloorAt(Ray ray)
    {
        var hit = Picking.Raycast(Doc, ray, IsWorldBrush, includeHelpers: false);
        if (hit is not { } h || h.Normal.Y < 0.5f) return null;
        var p = h.Point;
        return new Vector3(Ctx.Snap(p.X), p.Y, Ctx.Snap(p.Z));
    }

    // ------------------------------------------------------------------ building

    private void BuildCorridor(Doorway a, Doorway b)
    {
        if (Vector3.Distance(a.Point, b.Point) < Options.Width) { Ctx.Status("Those doorways are too close together"); return; }
        var spec = Options.Spec();
        var corridor = Connect.Corridor(a, b, spec, out var warning);
        int cut = 0;
        Doc.Execute("Connect with corridor", tx =>
        {
            if (Options.CutDoors)
            {
                cut += CutOpening(tx, Connect.DoorBox(a, spec));
                cut += CutOpening(tx, Connect.DoorBox(b, spec));
            }
            corridor.Name = Doc.Scene.UniqueName("Corridor");
            tx.Add(corridor, Doc.Scene.Root, -1);
        }, ChangeKind.Nodes | ChangeKind.Structure);
        Doc.Selection.Set(corridor);
        Ctx.Status($"{corridor.Name}: {corridor.Children.Count} brushes" + (Options.CutDoors ? $", {cut} wall brush(es) cut" : "") + (warning != null ? " · " + warning : ""));
    }

    /// <summary>Cuts a world box out of every world brush it touches. Returns how many brushes changed.</summary>
    private int CutOpening(ChangeTransaction tx, (Vector3 Min, Vector3 Max) box)
    {
        int changed = 0;
        foreach (var node in Doc.Scene.AllNodes().OfType<BrushNode>().Where(IsWorldBrush).ToList())
        {
            if (node.IsEffectivelyLocked) continue;
            var pieces = Connect.Carve(node, box.Min, box.Max);
            if (pieces == null) continue;
            changed++;
            if (pieces.Count == 0) { tx.Remove(node); continue; }
            tx.Modify(node);
            node.Brush = pieces[0];
            var parent = node.Parent ?? Doc.Scene.Root;
            int index = parent.Children.IndexOf(node);
            for (int i = 1; i < pieces.Count; i++)
            {
                var copy = (BrushNode)SceneSerializer.CloneWithNewIds(node);
                copy.Brush = pieces[i];
                tx.Add(copy, parent, ++index);
            }
        }
        return changed;
    }

    private void BuildTeleporter(Vector3 from, Vector3 to, float yaw)
    {
        int n = 1;
        var used = Doc.Scene.AllNodes().OfType<EntityNode>().Select(x => x.Properties.TryGetValue("targetname", out var v) ? v : null).ToHashSet();
        while (used.Contains($"tp_{n}")) n++;
        var nodes = new List<SceneNode>();
        var (tp, dest) = Connect.TeleporterPair(from, to, yaw, $"tp_{n}");
        nodes.Add(tp); nodes.Add(dest);
        if (Options.TwoWay)
        {
            int m = n + 1;
            while (used.Contains($"tp_{m}")) m++;
            // Back: a teleporter next to the destination (1.5 m behind it), arriving 1.5 m from the first one
            // (so you don't land straight back in it).
            var back = Vector3.Transform(new Vector3(0, 0, 1.5f), Matrix4x4.CreateRotationY(yaw * MathF.PI / 180));
            var (tp2, dest2) = Connect.TeleporterPair(to + back, from - back, yaw + 180, $"tp_{m}");
            nodes.Add(tp2); nodes.Add(dest2);
        }
        Doc.Execute("Add teleporter", tx => { foreach (var node in nodes) tx.Add(node, Doc.Scene.Root, -1); }, ChangeKind.Nodes | ChangeKind.Structure);
        Doc.Selection.Set(nodes);
        Ctx.Status($"Teleporter {tp.Properties["target"]} added" + (Options.TwoWay ? " (two-way)" : "") + ": the game moves the player to the matching teleport_destination");
    }

    // ------------------------------------------------------------------ preview

    public override void DrawOverlay(ViewportHost viewport, OverlayBatch overlay)
    {
        var cyan = new Vector4(0.2f, 0.9f, 0.9f, 1f);
        var spec = Options.Spec();
        if (Options.Mode == ConnectMode.Corridor)
        {
            if (_first is { } a) DoorPreview(overlay, a, spec, cyan);
            if (_hover is { } h)
            {
                DoorPreview(overlay, h, spec, new Vector4(1f, 0.85f, 0.2f, 1f));
                if (_first is { } f && Vector3.Distance(f.Point, h.Point) > 0.5f)
                {
                    var pts = Connect.Route(f, h, spec.Width, out _);
                    for (int i = 0; i + 1 < pts.Count; i++)
                        overlay.Line(pts[i] + Vector3.UnitY * 0.05f, pts[i + 1] + Vector3.UnitY * 0.05f, cyan, true);
                }
            }
        }
        else
        {
            if (_firstSpot is { } s) overlay.Box(s - new Vector3(0.75f, 0, 0.75f), s + new Vector3(0.75f, 2, 0.75f), cyan, true);
            if (_hoverSpot is { } hs)
            {
                overlay.Box(hs - new Vector3(0.3f, 0, 0.3f), hs + new Vector3(0.3f, 1.8f, 0.3f), new Vector4(1f, 0.85f, 0.2f, 1f), true);
                if (_firstSpot is { } f) overlay.Line(f + Vector3.UnitY, hs + Vector3.UnitY, cyan, true);
            }
        }
    }

    private static void DoorPreview(OverlayBatch overlay, Doorway d, CorridorSpec spec, Vector4 color)
    {
        var (min, max) = Connect.DoorBox(d, spec);
        overlay.Box(min, max, color, true);
        overlay.Line(d.Point + Vector3.UnitY * 0.05f, d.Point + d.Outward * 1.5f + Vector3.UnitY * 0.05f, color, true);
    }
}
