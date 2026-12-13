using System.ComponentModel;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BWCK.Core.Blueprints;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Core.Physics;
using BWCK.Core.Samples;
using BWCK.Editor.Controls;
using BWCK.Editor.Editor;
using BWCK.Editor.Panels;
using BWCK.Editor.Tools;
using BWCK.Editor.Viewport;
using BWCK.IO;
using BWCK.Rendering;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;
using Ray = BWCK.Core.Geometry.Ray;

namespace BWCK.Editor;

/// <summary>
/// The editor shell: menus, toolbar, four viewports, side panels, status bar, keyboard shortcuts and
/// file/drag-and-drop handling. Everything else lives in EditorContext / EditorDocument / tools / panels.
/// </summary>
public partial class MainWindow : Window
{
    private readonly EditorDocument _doc = new();
    private readonly EditorContext _ctx;
    private readonly ViewportHost[] _viewports;
    private readonly Grid _viewGrid = new();
    private ViewportHost? _maximized;
    private ViewportHost? _playMaximized;

    private readonly TextBlock _statusText = new();
    private readonly TextBlock _statusSel = new();
    private readonly TextBlock _statusGrid = new();
    private readonly ComboBox _gridCombo = new() { Width = 70, Focusable = false };
    private readonly ToggleButton _snapToggle = new() { Content = "Snap", Focusable = false, ToolTip = "Snap to grid (hold Ctrl to invert while dragging)" };
    private readonly Dictionary<Tool, ToggleButton> _toolButtons = new();
    private readonly Dictionary<GizmoMode, ToggleButton> _gizmoButtons = new();
    private readonly List<(string Gesture, string Description)> _shortcutHelp = new();
    // Plain records, not WPF KeyBinding/KeyGesture: those reject single-key shortcuts like "H" or "B".
    private readonly List<(Key Key, ModifierKeys Modifiers, Action Action)> _bindings = new();
    private MenuItem _recentMenu = new() { Header = "Open _recent" };
    private readonly MenuItem _watchBlueprints = new() { Header = "_Watch linked blueprints (rebuild on change)", IsCheckable = true, IsChecked = true };
    /// <summary>Linked blueprint files (absolute) → last write time we built from.</summary>
    private readonly Dictionary<string, DateTime> _blueprintStamps = new(StringComparer.OrdinalIgnoreCase);
    private const string LinkedBlueprintsKey = "bwck.blueprints";

    private InspectorPanel _inspector = null!;
    private MaterialsPanel _materials = null!;
    private AssetBrowserPanel _assets = null!;
    private ToolOptionsPanel _toolOptions = null!;
    private TabControl _rightTop = null!;

    public MainWindow(string? openPath = null)
    {
        InitializeComponent();
        _ctx = new EditorContext(_doc);
        _viewports = new[]
        {
            new ViewportHost(_ctx, ViewKind.Perspective),
            new ViewportHost(_ctx, ViewKind.Top),
            new ViewportHost(_ctx, ViewKind.Front),
            new ViewportHost(_ctx, ViewKind.Side),
        };
        foreach (var vp in _viewports)
        {
            vp.MaximizeRequested += ToggleMaximize;
            vp.DropReceived += OnViewportDrop;
            vp.PlayStopped += OnPlayStopped;
        }

        BuildLayout();
        WireEvents();

        AllowDrop = true;
        Drop += OnWindowDrop;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += (_, e) =>
        {
            // Alt released after an Alt+click in a viewport: it was a drag modifier, not "go to the menu bar".
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k is Key.LeftAlt or Key.RightAlt && ViewportHost.AltUsedWithMouse) { ViewportHost.AltUsedWithMouse = false; e.Handled = true; }
        };
        Closing += OnClosing;

        // Hot-reload of models/textures edited outside (Blender export, Krita save...).
        var reload = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        reload.Tick += (_, _) =>
        {
            if (_doc.Assets.RefreshChanged()) _ctx.Status("Reloaded changed assets");
            if (_watchBlueprints.IsChecked) CheckBlueprints();
        };
        reload.Start();

        if (openPath != null && File.Exists(openPath)) OpenFile(openPath);
        else _doc.New(SampleMaps.CreateDemo());
        Loaded += (_, _) => { _viewports[0].Focus(); _ctx.Status("Welcome! RMB + WASD to fly, F1 for shortcuts. This is the demo map: File ▸ New for a blank one."); };
    }

    // =====================================================================================
    // Layout
    // =====================================================================================

    private void BuildLayout()
    {
        var menu = BuildMenu();
        DockPanel.SetDock(menu, Dock.Top);
        Root.Children.Add(menu);

        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        Root.Children.Add(toolbar);

        var status = new StatusBar();
        status.Items.Add(new StatusBarItem { Content = _statusText });
        status.Items.Add(new Separator());
        status.Items.Add(new StatusBarItem { Content = _statusSel, HorizontalAlignment = HorizontalAlignment.Right });
        status.Items.Add(new Separator());
        status.Items.Add(new StatusBarItem { Content = _statusGrid });
        DockPanel.SetDock(status, Dock.Bottom);
        Root.Children.Add(status);

        // Main area: [left panels] | [viewports] | [right panels]
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260), MinWidth = 120 });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330), MinWidth = 160 });

        Func<string, string?> browse = BrowseAsset;
        _assets = new AssetBrowserPanel(_ctx);
        _assets.OpenMapRequested += p => { if (ConfirmDiscard()) OpenFile(p); };
        _assets.CreateMaterialRequested += p => _materials.Create(p);
        _assets.PlaceModelRequested += p => PlaceModels(new[] { p }, ViewCenterPoint());
        var left = new TabControl();
        left.Items.Add(new TabItem { Header = Icons.Labeled("panel-outliner", "Outliner"), Content = new OutlinerPanel(_ctx) });
        left.Items.Add(new TabItem { Header = Icons.Labeled("panel-assets", "Assets"), Content = _assets });
        left.Items.Add(new TabItem { Header = Icons.Labeled("panel-entities", "Entities"), Content = new EntityPalettePanel(_ctx) });
        left.Items.Add(new TabItem { Header = Icons.Labeled("panel-notes", "Notes"), Content = new NotesPanel(_ctx) });
        main.Children.Add(left);

        main.Children.Add(Splitter(1));

        BuildViewGrid();
        Grid.SetColumn(_viewGrid, 2);
        main.Children.Add(_viewGrid);

        main.Children.Add(Splitter(3));

        _inspector = new InspectorPanel(_ctx, browse);
        _toolOptions = new ToolOptionsPanel(_ctx);
        _materials = new MaterialsPanel(_ctx, browse);
        _rightTop = new TabControl();
        _rightTop.Items.Add(new TabItem { Header = Icons.Labeled("panel-inspector", "Inspector"), Content = _inspector });
        _rightTop.Items.Add(new TabItem { Header = Icons.Labeled("panel-tool", "Tool"), Content = _toolOptions });
        var rightBottom = new TabControl();
        rightBottom.Items.Add(new TabItem { Header = Icons.Labeled("panel-materials", "Materials"), Content = _materials });
        rightBottom.Items.Add(new TabItem { Header = Icons.Labeled("panel-world", "World"), Content = new WorldPanel(_ctx, browse) });
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.2, GridUnitType.Star), MinHeight = 100 });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 100 });
        right.Children.Add(_rightTop);
        var rs = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, ToolTip = "Drag to resize" };
        Grid.SetRow(rs, 1); right.Children.Add(rs);
        Grid.SetRow(rightBottom, 2); right.Children.Add(rightBottom);
        Grid.SetColumn(right, 4);
        main.Children.Add(right);

        Root.Children.Add(main);
    }

    private static GridSplitter Splitter(int column)
    {
        var s = new GridSplitter { Width = 5, VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Center, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(s, column);
        return s;
    }

    private readonly List<GridSplitter> _viewSplitters = new();

    /// <summary>
    /// Builds the 2x2 viewport grid once. Maximizing never removes a viewport from the visual tree
    /// (that would unload its GL context); it collapses the others and spans the chosen one instead.
    /// </summary>
    private void BuildViewGrid()
    {
        if (_viewGrid.Children.Count == 0)
        {
            _viewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _viewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _viewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _viewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _viewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _viewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var vp in _viewports) _viewGrid.Children.Add(vp);
            var v = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns };
            Grid.SetColumn(v, 1); Grid.SetRowSpan(v, 3);
            var h = new GridSplitter { Height = 4, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, ResizeDirection = GridResizeDirection.Rows };
            Grid.SetRow(h, 1); Grid.SetColumnSpan(h, 3);
            _viewSplitters.Add(v); _viewSplitters.Add(h);
            _viewGrid.Children.Add(v);
            _viewGrid.Children.Add(h);
        }
        for (int i = 0; i < 4; i++)
        {
            var vp = _viewports[i];
            bool max = _maximized == vp;
            vp.Visibility = _maximized == null || max ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(vp, max ? 0 : i / 2 * 2);
            Grid.SetColumn(vp, max ? 0 : i % 2 * 2);
            Grid.SetRowSpan(vp, max ? 3 : 1);
            Grid.SetColumnSpan(vp, max ? 3 : 1);
        }
        foreach (var s in _viewSplitters) s.Visibility = _maximized == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleMaximize(ViewportHost vp)
    {
        _maximized = _maximized == vp ? null : vp;
        BuildViewGrid();
        vp.Focus();
    }

    // =====================================================================================
    // Menu & toolbar
    // =====================================================================================

    /// <summary>Creates a menu item, registers its keyboard shortcut and adds it to the F1 help list.</summary>
    private MenuItem Item(string header, Action action, string? gesture = null, Func<bool>? enabled = null)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => Run(action);
        if (enabled != null) mi.Loaded += (_, _) => mi.IsEnabled = enabled();
        if (gesture != null) RegisterShortcut(gesture, header.Replace("_", ""), action);
        return mi;
    }

    private void RegisterShortcut(string gesture, string description, Action action)
    {
        _shortcutHelp.Add((gesture, description));
        foreach (var g in gesture.Split(" / "))
        {
            if (!TryParseGesture(g.Trim(), out var key, out var mods)) continue;
            _bindings.Add((key, mods, () => Run(action)));
        }
    }

    private static bool TryParseGesture(string text, out Key key, out ModifierKeys mods)
    {
        mods = ModifierKeys.None;
        key = Key.None;
        var parts = text.Split('+');
        foreach (var p in parts[..^1])
            mods |= p switch { "Ctrl" => ModifierKeys.Control, "Shift" => ModifierKeys.Shift, "Alt" => ModifierKeys.Alt, _ => ModifierKeys.None };
        var k = parts[^1] switch { "Del" => "Delete", "[" => "OemOpenBrackets", "]" => "OemCloseBrackets", "Esc" => "Escape", "PgUp" => "PageUp", "PgDn" => "PageDown", "0" => "D0", "1" => "D1", "2" => "D2", "3" => "D3", "4" => "D4", var s => s };
        return Enum.TryParse(k, true, out key);
    }

    private Menu BuildMenu()
    {
        var menu = new Menu();
        var a = _ctx.Actions;

        var file = new MenuItem { Header = "_File" };
        file.Items.Add(Item("_New map", () => { if (ConfirmDiscard()) _doc.New(); }, "Ctrl+N"));
        file.Items.Add(Item("New _demo map", () => { if (ConfirmDiscard()) _doc.New(SampleMaps.CreateDemo()); }));
        file.Items.Add(Item("_Open…", OpenDialog, "Ctrl+O"));
        file.Items.Add(_recentMenu);
        _recentMenu.SubmenuOpened += (_, _) => FillRecent();
        _recentMenu.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
        file.Items.Add(new Separator());
        file.Items.Add(Item("_Save", () => Save(false), "Ctrl+S"));
        file.Items.Add(Item("Save _as…", () => Save(true), "Ctrl+Shift+S"));
        file.Items.Add(new Separator());
        file.Items.Add(Item("_Export glTF (.glb)", () => Export(false), "Ctrl+E"));
        file.Items.Add(Item("Export _to…", () => Export(true), "Ctrl+Shift+E"));
        file.Items.Add(new Separator());
        file.Items.Add(Item("Import _model…", ImportModelDialog));
        file.Items.Add(new Separator());
        file.Items.Add(Item("_Generate level…", GenerateLevelDialog, "Ctrl+Shift+G"));
        file.Items.Add(Item("_Build from blueprint…", BuildBlueprintDialog));
        file.Items.Add(Item("Rebuild linked blueprints", RebuildLinkedBlueprints, "Ctrl+B"));
        file.Items.Add(_watchBlueprints);
        file.Items.Add(Item("Unlink blueprints", UnlinkBlueprints));
        file.Items.Add(Item("Copy AI _brief to clipboard", () => { Clipboard.SetText(MapDescriber.Describe(_doc.Scene, _doc.FilePath)); _ctx.Status("Map brief copied: paste it to your AI collaborator"); }));
        file.Items.Add(new Separator());
        file.Items.Add(Item("Create project _entity definitions file", WriteEntityDefsFile));
        file.Items.Add(Item("Reload _project (entities, assets)", () => { _doc.ReloadProject(); _doc.Assets.Clear(); _doc.RaiseChanged(ChangeKind.All); _ctx.Status($"Project root: {_doc.Paths.Root}"); }));
        file.Items.Add(new Separator());
        file.Items.Add(Item("E_xit", Close, "Alt+F4"));
        menu.Items.Add(file);

        var edit = new MenuItem { Header = "_Edit" };
        edit.Items.Add(Item("_Undo", () => { if (!_ctx.Tools.Active.IsBusy) _doc.UndoStep(); }, "Ctrl+Z"));
        edit.Items.Add(Item("_Redo", () => { if (!_ctx.Tools.Active.IsBusy) _doc.RedoStep(); }, "Ctrl+Y / Ctrl+Shift+Z"));
        edit.Items.Add(new Separator());
        edit.Items.Add(Item("Cu_t", () => { Copy(); _ctx.Status(a.Delete()); }, "Ctrl+X"));
        edit.Items.Add(Item("_Copy", Copy, "Ctrl+C"));
        edit.Items.Add(Item("_Paste", Paste, "Ctrl+V"));
        edit.Items.Add(Item("_Duplicate", () => _ctx.Status(a.Duplicate(new Vector3(_ctx.GridSize, 0, _ctx.GridSize))), "Ctrl+D"));
        edit.Items.Add(Item("De_lete", () => _ctx.Status(a.Delete()), "Del"));
        edit.Items.Add(new Separator());
        edit.Items.Add(Item("Select _all", () => _doc.Selection.Set(_doc.Scene.Root.Children.Where(n => n.Visible && !n.Locked)), "Ctrl+A"));
        edit.Items.Add(Item("Select _none", () => _doc.Selection.Clear(), "Ctrl+Shift+A"));
        edit.Items.Add(Item("Select same _material", () => _ctx.Status(a.SelectSameMaterial()), "Ctrl+M"));
        edit.Items.Add(new Separator());
        edit.Items.Add(Item("_Group", () => _ctx.Status(a.Group()), "Ctrl+G"));
        edit.Items.Add(Item("U_ngroup", () => _ctx.Status(a.Ungroup()), "Ctrl+Shift+G"));
        edit.Items.Add(Item("Tie to _entity…", TieToEntityPrompt, "Ctrl+T"));
        edit.Items.Add(new Separator());
        edit.Items.Add(Item("_Hide selected", () => _ctx.Status(a.HideSelected()), "H"));
        edit.Items.Add(Item("Unh_ide all", () => _ctx.Status(a.UnhideAll()), "Alt+H"));
        edit.Items.Add(Item("Toggle loc_k", () => _ctx.Status(a.ToggleLock()), "Ctrl+L"));
        menu.Items.Add(edit);

        var create = new MenuItem { Header = "_Create" };
        foreach (var shape in Enum.GetValues<BrushShape>())
            create.Items.Add(Item($"Brush: {shape}", () => { _ctx.Tools.Brush.Options.Shape = shape; _ctx.Tools.SetActive(_ctx.Tools.Brush); _toolOptions.RefreshValues(); _ctx.Status($"Drag in a viewport to draw a {shape.ToString().ToLowerInvariant()}"); }));
        create.Items.Add(new Separator());
        create.Items.Add(Item("_Terrain", CreateTerrain));
        create.Items.Add(Item("_Light", () => _ctx.Tools.SetActive(_ctx.Tools.Light)));
        create.Items.Add(Item("_Entity", () => _ctx.Tools.SetActive(_ctx.Tools.Entity)));
        create.Items.Add(Item("_Path / road", () => _ctx.Tools.SetActive(_ctx.Tools.Path)));
        create.Items.Add(Item("_Note", () => { _ctx.Tools.Note.Options.Kind = NoteKind.Note; _ctx.Tools.SetActive(_ctx.Tools.Note); }));
        create.Items.Add(Item("Place_holder (\"put X here\")", () => { _ctx.Tools.Note.Options.Kind = NoteKind.Placeholder; _ctx.Tools.SetActive(_ctx.Tools.Note); }));
        create.Items.Add(Item("Empty _group", () => a.AddNode(new GroupNode { Name = "Group", Position = ViewCenterPoint() }, "Add group")));
        menu.Items.Add(create);

        var csg = new MenuItem { Header = "CS_G" };
        csg.Items.Add(Item("_Carve (subtract selection from touching brushes)", () => _ctx.Status(a.CsgCarve()), "Ctrl+K"));
        csg.Items.Add(Item("_Hollow (walls = grid size)", () => _ctx.Status(a.CsgHollow(Math.Max(0.0625f, _ctx.GridSize))), "Ctrl+Shift+H"));
        csg.Items.Add(Item("_Merge (convex hull)", () => _ctx.Status(a.CsgMerge()), "Ctrl+J"));
        csg.Items.Add(Item("_Intersect", () => _ctx.Status(a.CsgIntersect()), "Ctrl+Shift+I"));
        csg.Items.Add(new MenuItem { Header = "C_lip tool", InputGestureText = "C", Command = new RelayCommand(() => _ctx.Tools.SetActive(_ctx.Tools.Clip)) });
        menu.Items.Add(csg);

        var tr = new MenuItem { Header = "_Transform" };
        tr.Items.Add(Item("Rotate 90° around _Y", () => _ctx.Status(a.Rotate90(1)), "Ctrl+R"));
        tr.Items.Add(Item("Rotate 90° around _X", () => _ctx.Status(a.Rotate90(0))));
        tr.Items.Add(Item("Rotate 90° around _Z", () => _ctx.Status(a.Rotate90(2))));
        tr.Items.Add(new Separator());
        tr.Items.Add(Item("Flip X", () => _ctx.Status(a.Flip(0))));
        tr.Items.Add(Item("Flip Y", () => _ctx.Status(a.Flip(1))));
        tr.Items.Add(Item("Flip Z", () => _ctx.Status(a.Flip(2))));
        tr.Items.Add(new Separator());
        tr.Items.Add(Item("_Snap to grid", () => _ctx.Status(a.SnapToGrid()), "Ctrl+Shift+F"));
        tr.Items.Add(Item("_Drop to floor", () => _ctx.Status(a.DropToFloor()), "End"));
        menu.Items.Add(tr);

        var view = new MenuItem { Header = "_View" };
        view.Items.Add(Item("_Frame selection", () => (ViewportHost.Active ?? _viewports[0]).FrameSelection(), "F"));
        view.Items.Add(Item("Frame selection in _all views", () => { foreach (var vp in _viewports) vp.FrameSelection(); }, "Shift+F"));
        view.Items.Add(Item("_Maximize / restore viewport", () => ToggleMaximize(ViewportHost.Active ?? _viewports[0]), "Space"));
        view.Items.Add(Item("_Reset cameras", () => { foreach (var vp in _viewports) vp.ResetCamera(); }));
        view.Items.Add(new Separator());
        view.Items.Add(Toggle("Show _grid", true, v => ForViews(s => s.ShowGrid = v)));
        view.Items.Add(Toggle("Show _helpers (entities, lights, paths)", true, v => ForViews(s => s.ShowHelpers = v)));
        view.Items.Add(Toggle("Show _volumes (triggers, clip)", true, v => ForViews(s => s.ShowVolumes = v)));
        view.Items.Add(Toggle("_Shadows", true, v => ForViews(s => s.Shadows = v)));
        view.Items.Add(new Separator());
        view.Items.Add(Item("Grid _smaller", () => _ctx.GridSmaller(), "["));
        view.Items.Add(Item("Grid _bigger", () => _ctx.GridBigger(), "]"));
        menu.Items.Add(view);

        var tools = new MenuItem { Header = "T_ools" };
        foreach (var t in _ctx.Tools.All)
        {
            var tool = t;
            tools.Items.Add(Item(t.Name, () => _ctx.Tools.SetActive(tool), tool == _ctx.Tools.Select ? "Q" : t.Shortcut));
        }
        tools.Items.Add(new Separator());
        tools.Items.Add(Item("Gizmo: _move", () => SetGizmo(GizmoMode.Translate), "W"));
        tools.Items.Add(Item("Gizmo: _rotate", () => SetGizmo(GizmoMode.Rotate), "E"));
        tools.Items.Add(Item("Gizmo: _scale", () => SetGizmo(GizmoMode.Scale), "R"));
        menu.Items.Add(tools);

        var play = new MenuItem { Header = "_Play" };
        play.Items.Add(Item("_Walk (FPS)", () => Play(PreviewMode.Walk), "F5"));
        play.Items.Add(Item("_Fly", () => Play(PreviewMode.Fly), "F6"));
        play.Items.Add(Item("_Drive", () => Play(PreviewMode.Drive), "F7"));
        play.Items.Add(new Separator());
        play.Items.Add(new MenuItem { Header = "Starts at player_start / vehicle_spawn, or the camera. Esc to stop.", IsEnabled = false });
        menu.Items.Add(play);

        var help = new MenuItem { Header = "_Help" };
        help.Items.Add(Item("_Keyboard & mouse", ShowShortcuts, "F1"));
        help.Items.Add(Item("_About", () => MessageBox.Show(this, "Bad Worlds Creation Kit 0.1\nA universal level editor by Bad Ideas Works.\n\nWhere bad ideas receive suspiciously serious engineering.", "About BWCK")));
        menu.Items.Add(help);

        // Pseudo-shortcuts that only exist in the help list (handled by tools / viewports).
        _shortcutHelp.Add(("RMB drag + WASD/QE", "Fly the 3D camera (wheel while flying = speed, Shift = fast)"));
        _shortcutHelp.Add(("MMB drag", "Pan"));
        _shortcutHelp.Add(("Alt + LMB drag", "Orbit around the selection"));
        _shortcutHelp.Add(("Wheel", "Dolly / zoom to cursor"));
        _shortcutHelp.Add(("Ctrl+click / Shift+click", "Toggle / add to selection"));
        _shortcutHelp.Add(("Double-click", "Select the parent group"));
        _shortcutHelp.Add(("Shift + drag (3D)", "Move vertically"));
        _shortcutHelp.Add(("Ctrl while dragging", "Invert grid snapping"));
        _shortcutHelp.Add(("Arrows / PgUp / PgDn", "Nudge selection by one grid step"));
        _shortcutHelp.Add(("Esc", "Cancel / deselect / stop play"));
        ApplyMenuIcons(menu);
        return menu;
    }

    private static MenuItem Toggle(string header, bool initial, Action<bool> set)
    {
        var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = initial };
        mi.Click += (_, _) => set(mi.IsChecked);
        return mi;
    }

    private void ForViews(Action<RenderSettings> a)
    {
        foreach (var vp in _viewports) a(vp.Settings);
    }

    /// <summary>Menu header (without access-key underscores) → icon id from docs/ICON_SPEC.md.</summary>
    private static readonly Dictionary<string, string> MenuIcons = new()
    {
        ["New map"] = "file-new", ["Open…"] = "file-open", ["Save"] = "file-save", ["Export glTF (.glb)"] = "file-export",
        ["Import model…"] = "file-import-model", ["Build from blueprint…"] = "bp-build", ["Generate level…"] = "gen-level", ["Rebuild linked blueprints"] = "bp-rebuild",
        ["Copy AI brief to clipboard"] = "ai-brief", ["Reload project (entities, assets)"] = "file-reload",
        ["Undo"] = "edit-undo", ["Redo"] = "edit-redo", ["Duplicate"] = "edit-duplicate", ["Delete"] = "edit-delete",
        ["Select same material"] = "edit-select-same-material", ["Group"] = "edit-group", ["Ungroup"] = "edit-ungroup",
        ["Tie to entity…"] = "edit-tie-entity", ["Hide selected"] = "edit-hide", ["Unhide all"] = "edit-show", ["Toggle lock"] = "edit-lock",
        ["Terrain"] = "tool-terrain", ["Light"] = "tool-light", ["Entity"] = "tool-entity", ["Path / road"] = "tool-path",
        ["Note"] = "note-note", ["Placeholder (\"put X here\")"] = "note-placeholder", ["Empty group"] = "edit-group",
        ["Carve (subtract selection from touching brushes)"] = "csg-carve", ["Hollow (walls = grid size)"] = "csg-hollow",
        ["Merge (convex hull)"] = "csg-merge", ["Intersect"] = "csg-intersect",
        ["Rotate 90° around Y"] = "xf-rotate-90", ["Rotate 90° around X"] = "xf-rotate-90", ["Rotate 90° around Z"] = "xf-rotate-90",
        ["Flip X"] = "xf-flip", ["Flip Y"] = "xf-flip", ["Flip Z"] = "xf-flip", ["Snap to grid"] = "xf-snap", ["Drop to floor"] = "xf-drop",
        ["Frame selection"] = "view-frame", ["Frame selection in all views"] = "view-frame", ["Maximize / restore viewport"] = "view-maximize",
        ["Reset cameras"] = "view-reset-camera", ["Grid smaller"] = "view-grid-smaller", ["Grid bigger"] = "view-grid-bigger",
        ["Gizmo: move"] = "tool-move", ["Gizmo: rotate"] = "tool-rotate", ["Gizmo: scale"] = "tool-scale",
        ["Walk (FPS)"] = "play-walk", ["Fly"] = "play-fly", ["Drive"] = "play-drive",
    };

    /// <summary>Gives menu items their 16 px icon. Checkable items keep their check mark instead.</summary>
    private void ApplyMenuIcons(ItemsControl parent)
    {
        foreach (var item in parent.Items.OfType<MenuItem>())
        {
            if (item.Header is string h && !item.IsCheckable)
            {
                var key = h.Replace("_", "");
                var tool = _ctx.Tools.All.FirstOrDefault(t => t.Name == key && parent is MenuItem { Header: "T_ools" });
                var id = tool?.IconId ?? (MenuIcons.TryGetValue(key, out var v) ? v : null);
                if (id != null && Icons.Image(id, 16) is { } img) item.Icon = img;
            }
            ApplyMenuIcons(item);
        }
    }

    private ToolBar BuildToolbar()
    {
        var tb = new ToolBar { Margin = new Thickness(0), Padding = new Thickness(2) };
        ToolBarTray.SetIsLocked(tb, true);

        Button Btn(string icon, string text, string tip, Action a)
        {
            var content = Icons.IconOr(icon, text);
            var b = new Button { Content = content, ToolTip = tip, Focusable = false, Padding = content is string ? new Thickness(7, 2, 7, 2) : new Thickness(4, 3, 4, 3) };
            b.Click += (_, _) => Run(a);
            tb.Items.Add(b);
            return b;
        }

        Btn("file-new", "New", "New map (Ctrl+N)", () => { if (ConfirmDiscard()) _doc.New(); });
        Btn("file-open", "Open", "Open map (Ctrl+O)", OpenDialog);
        Btn("file-save", "Save", "Save (Ctrl+S)", () => Save(false));
        Btn("file-export", "⤓ Export", "Export glTF for the engine (Ctrl+E)", () => Export(false));
        tb.Items.Add(new Separator());
        Btn("edit-undo", "↶", "Undo (Ctrl+Z)", () => _doc.UndoStep());
        Btn("edit-redo", "↷", "Redo (Ctrl+Y)", () => _doc.RedoStep());
        tb.Items.Add(new Separator());

        foreach (var t in _ctx.Tools.All)
        {
            var tool = t;
            var content = Icons.IconOr(t.IconId, t.Name);
            var b = new ToggleButton { Content = content, ToolTip = $"{t.Name} ({t.Shortcut})\n{t.Hint}", Focusable = false, Padding = content is string ? new Thickness(7, 2, 7, 2) : new Thickness(4, 3, 4, 3) };
            b.Click += (_, _) => { _ctx.Tools.SetActive(tool); UpdateToolButtons(); };
            _toolButtons[t] = b;
            tb.Items.Add(b);
        }
        tb.Items.Add(new Separator());
        foreach (var (mode, label, key) in new[] { (GizmoMode.Translate, "Move", "W"), (GizmoMode.Rotate, "Rotate", "E"), (GizmoMode.Scale, "Scale", "R") })
        {
            var content = Icons.IconOr("tool-" + label.ToLowerInvariant(), label);
            var b = new ToggleButton { Content = content, ToolTip = $"{label} gizmo ({key})", Focusable = false, Padding = content is string ? new Thickness(7, 2, 7, 2) : new Thickness(4, 3, 4, 3) };
            b.Click += (_, _) => SetGizmo(mode);
            _gizmoButtons[mode] = b;
            tb.Items.Add(b);
        }
        tb.Items.Add(new Separator());
        tb.Items.Add(new TextBlock { Text = "Grid ", VerticalAlignment = VerticalAlignment.Center });
        foreach (var g in EditorContext.GridSizes) _gridCombo.Items.Add(g.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _gridCombo.SelectionChanged += (_, _) => { if (_gridCombo.SelectedIndex >= 0) _ctx.GridSize = EditorContext.GridSizes[_gridCombo.SelectedIndex]; };
        tb.Items.Add(_gridCombo);
        _snapToggle.Content = Icons.Labeled("xf-snap", "Snap");
        _snapToggle.Click += (_, _) => _ctx.SnapEnabled = _snapToggle.IsChecked == true;
        tb.Items.Add(_snapToggle);
        tb.Items.Add(new Separator());
        Btn("csg-carve", "Carve", "Subtract the selected brushes from everything they touch (Ctrl+K)", () => _ctx.Status(_ctx.Actions.CsgCarve()));
        Btn("csg-hollow", "Hollow", "Turn the selected brushes into rooms (Ctrl+Shift+H)", () => _ctx.Status(_ctx.Actions.CsgHollow(Math.Max(0.0625f, _ctx.GridSize))));
        Btn("csg-merge", "Merge", "Convex hull of the selected brushes (Ctrl+J)", () => _ctx.Status(_ctx.Actions.CsgMerge()));
        tb.Items.Add(new Separator());
        Btn("play-walk", "▶ Walk", "Walk the level (F5)", () => Play(PreviewMode.Walk));
        Btn("play-fly", "✈ Fly", "Fly through the level (F6)", () => Play(PreviewMode.Fly));
        Btn("play-drive", "🚗 Drive", "Drive a car around (F7)", () => Play(PreviewMode.Drive));
        tb.Items.Add(new Separator());
        Btn("view-maximize", "▦ Layout", "Toggle single / four viewports (Space)", () => ToggleMaximize(ViewportHost.Active ?? _viewports[0]));
        return tb;
    }

    private void UpdateToolButtons()
    {
        foreach (var (tool, b) in _toolButtons) b.IsChecked = _ctx.Tools.Active == tool;
        foreach (var (mode, b) in _gizmoButtons) b.IsChecked = _ctx.Tools.Select.Mode == mode;
    }

    private void SetGizmo(GizmoMode mode)
    {
        _ctx.Tools.Select.Mode = mode;
        if (_ctx.Tools.Active != _ctx.Tools.Select) _ctx.Tools.SetActive(_ctx.Tools.Select);
        UpdateToolButtons();
    }

    // =====================================================================================
    // Events & status
    // =====================================================================================

    private void WireEvents()
    {
        _ctx.StatusMessage += m => _statusText.Text = m;
        _ctx.ToolChanged += () =>
        {
            UpdateToolButtons();
            if (_ctx.Tools.Active.Settings != null && _ctx.Tools.Active != _ctx.Tools.Select) _rightTop.SelectedIndex = 1;
            _ctx.Status(_ctx.Tools.Active.Hint);
        };
        _ctx.SettingsChanged += UpdateGridStatus;
        _ctx.InspectorFocusRequested += () => _rightTop.SelectedIndex = 0;
        _doc.DirtyChanged += UpdateTitle;
        _doc.Changed += k =>
        {
            if (k.HasFlag(ChangeKind.Document)) { UpdateTitle(); LoadBlueprintLinks(); }
            UpdateSelectionStatus();
        };
        _doc.Selection.Changed += () =>
        {
            UpdateSelectionStatus();
            if (!_doc.Selection.IsEmpty && _ctx.Tools.Active == _ctx.Tools.Select) _rightTop.SelectedIndex = 0;
        };
        _doc.Assets.LoadFailed += m => _ctx.Status(m);
        UpdateToolButtons();
        UpdateGridStatus();
        UpdateTitle();
    }

    private void UpdateTitle() => Title = $"{_doc.DisplayName} — Bad Worlds Creation Kit";

    private void UpdateGridStatus()
    {
        int idx = Array.IndexOf(EditorContext.GridSizes, _ctx.GridSize);
        if (_gridCombo.SelectedIndex != idx) _gridCombo.SelectedIndex = idx;
        _snapToggle.IsChecked = _ctx.SnapEnabled;
        _statusGrid.Text = $"Grid {_ctx.GridSize:0.####} m{(_ctx.SnapEnabled ? "" : " (snap off)")}";
        ForViews(s => s.GridSize = _ctx.GridSize);
    }

    private void UpdateSelectionStatus()
    {
        var sel = _doc.Selection;
        if (sel.Faces.Count > 0) { _statusSel.Text = $"{sel.Faces.Count} face(s)"; return; }
        if (sel.Count == 0) { _statusSel.Text = $"{_doc.Scene.AllNodes().Count()} objects"; return; }
        var b = sel.WorldBounds();
        _statusSel.Text = b.IsEmpty ? $"{sel.Count} selected" : $"{sel.Count} selected · {b.Size.X:0.##} × {b.Size.Y:0.##} × {b.Size.Z:0.##} m";
    }

    /// <summary>Runs a UI action, turning <see cref="UserMessageException"/> into a status message.</summary>
    private void Run(Action action)
    {
        try { action(); }
        catch (UserMessageException ex) { _ctx.Status(ex.Message); SystemSounds(); }
    }

    private static void SystemSounds() => System.Media.SystemSounds.Beep.Play();

    // =====================================================================================
    // Keyboard
    // =====================================================================================

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewports.Any(v => v.IsPlaying)) return; // the play controller reads the keyboard directly
        var focused = Keyboard.FocusedElement as DependencyObject;
        bool typing = focused is TextBox || focused is ComboBox { IsEditable: true } || (focused != null && FindParent<TextBox>(focused) != null);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        // Alt is a drag modifier for tools (vertex tool: move vertically); don't let it open the menu mid-drag.
        if (key is Key.LeftAlt or Key.RightAlt && _ctx.Tools.Active.IsBusy) { e.Handled = true; return; }

        // While typing, only let through shortcuts with Ctrl (save, undo is left to the TextBox itself).
        if (typing && (mods & ModifierKeys.Control) == 0) return;
        if (typing && key is Key.Z or Key.Y or Key.C or Key.V or Key.X or Key.A) return;
        if (_viewports.Any(v => v.IsFlying) && mods == ModifierKeys.None && key is Key.W or Key.A or Key.S or Key.D or Key.Q or Key.E) return;

        // The active tool gets the first chance (Enter/Tab/Esc in clip tool, arrows for nudge...).
        if (mods == ModifierKeys.None || mods == ModifierKeys.Shift)
        {
            if (_ctx.Tools.Active.KeyDown(key, ViewportHost.Active)) { e.Handled = true; return; }
        }

        if (key == Key.Escape)
        {
            if (_ctx.Tools.Active.IsBusy) _ctx.Tools.Active.Cancel();
            else if (_ctx.Tools.Active != _ctx.Tools.Select) _ctx.Tools.SetActive(_ctx.Tools.Select);
            else _doc.Selection.Clear();
            e.Handled = true;
            return;
        }

        foreach (var b in _bindings)
        {
            if (b.Key == key && b.Modifiers == mods)
            {
                b.Action();
                e.Handled = true;
                return;
            }
        }
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void ShowShortcuts()
    {
        var w = new Window
        {
            Title = "Keyboard & mouse", Owner = this, Width = 560, Height = 640, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("BgBrush"), Foreground = (Brush)FindResource("TextBrush"),
        };
        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        foreach (var (g, d) in _shortcutHelp.OrderBy(s => s.Description.StartsWith("Fly") ? 0 : 1))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock { Text = g, FontFamily = new FontFamily("Consolas"), Foreground = (Brush)FindResource("AccentBrush"), Margin = new Thickness(0, 1, 8, 1) };
            var t = new TextBlock { Text = d, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
            Grid.SetRow(k, row); Grid.SetRow(t, row); Grid.SetColumn(t, 1);
            grid.Children.Add(k); grid.Children.Add(t);
            row++;
        }
        w.Content = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        w.ShowDialog();
    }

    // =====================================================================================
    // Files
    // =====================================================================================

    private const string MapFilter = "BWCK map (*.bwmap)|*.bwmap|All files|*.*";

    private bool ConfirmDiscard()
    {
        if (!_doc.IsDirty) return true;
        var r = MessageBox.Show(this, $"Save changes to {_doc.DisplayName.TrimEnd(' ', '•')}?", "BWCK", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return Save(false);
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        foreach (var vp in _viewports) if (vp.IsPlaying) vp.StopPlay();
        if (!ConfirmDiscard()) e.Cancel = true;
    }

    private void OpenDialog()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = MapFilter, InitialDirectory = _doc.FilePath != null ? Path.GetDirectoryName(_doc.FilePath) : _doc.Paths.Root };
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    private void OpenFile(string path)
    {
        try
        {
            _doc.Load(path);
            AddRecent(path);
            foreach (var vp in _viewports) vp.ResetCamera();
            _ctx.Status($"Opened {path}  ·  project root: {_doc.Paths.Root}" + (_doc.LastWarning != null ? $"  ·  {_doc.LastWarning}" : ""));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {path}:\n{ex.Message}", "BWCK", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool Save(bool saveAs)
    {
        var path = _doc.FilePath;
        if (saveAs || path == null)
        {
            var dlg = new SaveFileDialog { Filter = MapFilter, FileName = Path.GetFileName(path) ?? SafeFileName(_doc.Scene.Name) + ".bwmap", InitialDirectory = path != null ? Path.GetDirectoryName(path) : _doc.Paths.Root };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            _doc.Save(path);
            AddRecent(path);
            UpdateTitle();
            _ctx.Status($"Saved {path}");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save:\n{ex.Message}", "BWCK", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private static string SafeFileName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "map" : s;
    }

    private void Export(bool chooseTarget)
    {
        var scene = _doc.Scene;
        string? target = string.IsNullOrWhiteSpace(scene.Export.OutputPath) ? null : _doc.Paths.Resolve(scene.Export.OutputPath);
        if (chooseTarget || target == null)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "glTF binary (*.glb)|*.glb",
                FileName = target != null ? Path.GetFileName(target) : (_doc.FilePath != null ? Path.GetFileNameWithoutExtension(_doc.FilePath) : SafeFileName(scene.Name)) + ".glb",
                InitialDirectory = target != null ? Path.GetDirectoryName(target) : (_doc.FilePath != null ? Path.GetDirectoryName(_doc.FilePath) : _doc.Paths.Root),
            };
            if (dlg.ShowDialog(this) != true) return;
            target = dlg.FileName;
            var stored = _doc.Paths.MakeRelative(target);
            if (stored != scene.Export.OutputPath)
                _doc.Execute("Set export path", tx => { tx.ModifySceneSettings(); scene.Export.OutputPath = stored; }, ChangeKind.Settings);
        }
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var exporter = new GltfExporter(scene, _doc.Paths, n => _doc.Assets.GetModelMesh(n));
            exporter.Export(target);
            var msg = $"Exported {target}";
            if (exporter.Warnings.Count > 0)
            {
                msg += $"  ·  {exporter.Warnings.Count} warning(s)";
                MessageBox.Show(this, string.Join("\n", exporter.Warnings.Take(25)), "Export warnings", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            _ctx.Status(msg);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Export failed:\n{ex.Message}", "BWCK", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private void WriteEntityDefsFile()
    {
        var path = Path.Combine(_doc.Paths.Root, EntityDefinitions.FileName);
        if (File.Exists(path))
        {
            _ctx.Status($"{path} already exists — edit it and use File ▸ Reload project");
            return;
        }
        _doc.EntityDefs.Save(path);
        _ctx.Status($"Wrote {path}. Add your own entity classes there, then File ▸ Reload project.");
    }

    // ---- recent files (tiny text file in LocalAppData)

    private static string RecentPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BWCK", "recent.txt");

    private static List<string> LoadRecent()
    {
        try { return File.Exists(RecentPath) ? File.ReadAllLines(RecentPath).Where(File.Exists).Distinct().Take(10).ToList() : new(); }
        catch { return new(); }
    }

    private static void AddRecent(string path)
    {
        try
        {
            var list = LoadRecent();
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, Path.GetFullPath(path));
            Directory.CreateDirectory(Path.GetDirectoryName(RecentPath)!);
            File.WriteAllLines(RecentPath, list.Take(10));
        }
        catch { /* not important */ }
    }

    private void FillRecent()
    {
        _recentMenu.Items.Clear();
        var list = LoadRecent();
        if (list.Count == 0) _recentMenu.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
        foreach (var p in list)
        {
            var mi = new MenuItem { Header = p.Replace("_", "__") };
            var path = p;
            mi.Click += (_, _) => { if (ConfirmDiscard()) OpenFile(path); };
            _recentMenu.Items.Add(mi);
        }
    }

    // ---- asset browse (property grid "…" buttons)

    private string? BrowseAsset(string filter)
    {
        var dlg = new OpenFileDialog { Filter = filter + "|All files|*.*", InitialDirectory = _doc.Paths.Root };
        if (dlg.ShowDialog(this) != true) return null;
        var path = MaybeCopyIntoProject(dlg.FileName);
        return path == null ? null : _doc.Paths.MakeRelative(path);
    }

    private void ImportModelDialog()
    {
        var dlg = new OpenFileDialog { Filter = "Models|*.glb;*.gltf;*.obj|All files|*.*", InitialDirectory = _doc.Paths.Root, Multiselect = true };
        if (dlg.ShowDialog(this) == true) PlaceModels(dlg.FileNames, ViewCenterPoint());
    }

    /// <summary>
    /// Assets outside the project folder can't be loaded by the engine with res:// paths. Offer to copy them in.
    /// Returns the path to use, or null when cancelled.
    /// </summary>
    private string? MaybeCopyIntoProject(string file)
    {
        var rel = _doc.Paths.MakeRelative(file);
        if (!Path.IsPathRooted(rel)) return file; // already inside
        var sub = AssetTypes.IsTexture(file) ? "textures" : "models";
        var r = MessageBox.Show(this,
            $"{Path.GetFileName(file)} is outside the project folder\n({_doc.Paths.Root}).\n\nCopy it into '{sub}/' so the game can load it?\n\nYes = copy (recommended) · No = reference the original location",
            "BWCK", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return null;
        if (r == MessageBoxResult.No) return file;
        var dir = Path.Combine(_doc.Paths.Root, sub);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, Path.GetFileName(file));
        if (!File.Exists(dest)) File.Copy(file, dest);
        // glTF with external buffers/textures and OBJ with MTL: bring the siblings along.
        foreach (var sib in CompanionFiles(file))
        {
            var d = Path.Combine(dir, Path.GetFileName(sib));
            if (!File.Exists(d)) File.Copy(sib, d);
        }
        _assets.Populate();
        return dest;
    }

    private static IEnumerable<string> CompanionFiles(string file)
    {
        var dir = Path.GetDirectoryName(file)!;
        var ext = Path.GetExtension(file).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(file);
        if (ext == ".obj")
        {
            var mtl = Path.Combine(dir, stem + ".mtl");
            if (File.Exists(mtl)) yield return mtl;
        }
        if (ext is ".gltf" or ".obj")
        {
            foreach (var f in Directory.GetFiles(dir, stem + "*").Where(f => f != file && (f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || AssetTypes.IsTexture(f))))
                yield return f;
        }
    }

    // =====================================================================================
    // Drag & drop / placement
    // =====================================================================================

    private Vector3 ViewCenterPoint()
    {
        var vp = ViewportHost.Active ?? _viewports[0];
        var size = vp.DipSize;
        var ray = vp.RayAt(new Point(size.X / 2, size.Y / 2));
        return DropPoint(vp, ray, Picking.Raycast(_doc, ray, includeHelpers: false)).Point;
    }

    private (Vector3 Point, Vector3 Normal) DropPoint(ViewportHost vp, Ray ray, PickHit? hit)
    {
        if (hit != null) return (_ctx.Snap(hit.Value.Point), hit.Value.Normal);
        if (vp.Camera.IsOrtho)
        {
            var o = ray.Origin;
            var arr = new[] { o.X, o.Y, o.Z };
            arr[vp.Camera.DepthAxis] = 0;
            return (_ctx.Snap(new Vector3(arr[0], arr[1], arr[2])), Vector3.UnitY);
        }
        var g = Picking.GroundPoint(ray);
        return (_ctx.Snap(g ?? ray.Origin + ray.Direction * 10), Vector3.UnitY);
    }

    private void OnViewportDrop(ViewportHost vp, IDataObject data, Ray ray, PickHit? hit)
    {
        Run(() =>
        {
            vp.Focus();
            var (point, normal) = DropPoint(vp, ray, hit);
            if (data.GetData(DragFormats.EntityClass) is string cls)
            {
                _ctx.Tools.Entity.Place(cls, point, normal, Placement.FacingYaw(vp.Camera));
                return;
            }
            var files = data.GetData(DragFormats.Asset) is string one ? new[] { one } : data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            HandleFiles(files, point, hit);
        });
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Handled || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        Run(() => HandleFiles(files, ViewCenterPoint(), null));
    }

    private void HandleFiles(string[] files, Vector3 point, PickHit? hit)
    {
        var map = files.FirstOrDefault(AssetTypes.IsMap);
        if (map != null) { if (ConfirmDiscard()) OpenFile(map); return; }

        var models = files.Where(AssetTypes.IsModel).ToList();
        if (models.Count > 0) PlaceModels(models, point);

        foreach (var tex in files.Where(AssetTypes.IsTexture))
        {
            var local = MaybeCopyIntoProject(tex);
            if (local == null) continue;
            var stored = _doc.Paths.MakeRelative(local);
            var mat = _doc.Scene.Materials.FirstOrDefault(m => string.Equals(m.TexturePath, stored, StringComparison.OrdinalIgnoreCase));
            if (mat == null) { _materials.Create(local); mat = _doc.Scene.FindMaterial(_ctx.CurrentMaterial); }
            if (mat == null) continue;
            // Dropped onto a brush face: paint that face (Shift-less TrenchBroom habit: whole brush if faces aren't the target).
            if (hit is { Node: BrushNode bn, Face: >= 0 } h)
            {
                var name = mat.Name;
                _doc.Execute($"Apply {name}", tx => { tx.Modify(bn); bn.Brush.Faces[h.Face].Material = name; });
                _ctx.Status($"Applied '{name}' to a face of {bn.Name}");
            }
        }
        var unknown = files.Where(f => !AssetTypes.IsKnown(f)).ToList();
        if (unknown.Count > 0) _ctx.Status($"Don't know what to do with {Path.GetFileName(unknown[0])} (models: glb/gltf/obj, textures: png/jpg)");
    }

    private void PlaceModels(IEnumerable<string> files, Vector3 point)
    {
        var placed = new List<SceneNode>();
        float offset = 0;
        foreach (var f in files)
        {
            var local = MaybeCopyIntoProject(f);
            if (local == null) continue;
            var node = new ModelNode
            {
                Name = Path.GetFileNameWithoutExtension(local),
                AssetPath = _doc.Paths.MakeRelative(local),
                Position = point + new Vector3(offset, 0, 0),
            };
            var mesh = _doc.Assets.GetModelMesh(node);
            if (mesh == null) { _ctx.Status($"Could not load {Path.GetFileName(local)}"); continue; }
            var b = mesh.ComputeBounds();
            if (!b.IsEmpty)
            {
                node.Position += new Vector3(0, -b.Min.Y, 0); // sit on the surface
                offset += b.Size.X + _ctx.GridSize;
            }
            placed.Add(_ctx.Actions.AddNode(node, $"Place {node.Name}"));
        }
        if (placed.Count > 0)
        {
            _doc.Selection.Set(placed);
            _ctx.Status(placed.Count == 1 ? $"Placed {placed[0].Name}" : $"Placed {placed.Count} models");
        }
    }

    // =====================================================================================
    // Blueprints (high-level level descriptions written by hand or by an AI; see docs/BLUEPRINT.md)
    // =====================================================================================

    private List<string> LinkedBlueprints() =>
        _doc.Scene.Properties.TryGetValue(LinkedBlueprintsKey, out var v)
            ? v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => _doc.Paths.Resolve(p)).ToList()
            : new List<string>();

    private void LoadBlueprintLinks()
    {
        _blueprintStamps.Clear();
        foreach (var p in LinkedBlueprints())
            _blueprintStamps[p] = File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue;
    }

    private BWCK.Editor.Panels.GenerateLevelWindow? _generateWindow;

    private void GenerateLevelDialog()
    {
        if (_generateWindow is { IsLoaded: true }) { _generateWindow.Activate(); return; }
        _generateWindow = new BWCK.Editor.Panels.GenerateLevelWindow(this, InsertGeneratedLevel);
        _generateWindow.Show();
    }

    /// <summary>Adds a generated level as one undo step (replacing <paramref name="replace"/> if it still exists),
    /// selects it and frames it. Returns the new group's id.</summary>
    private Guid? InsertGeneratedLevel(BWCK.Generator.Level level, BWCK.Generator.Bwck.GeneratorSettings settings, Guid? replace)
    {
        var scene = _doc.Scene;
        GroupNode? group = null;
        _doc.Execute($"Generate {settings.PresetName} #{settings.Seed}", tx =>
        {
            tx.ModifySceneSettings(); // the generator adds its materials
            group = BWCK.Generator.Bwck.LevelGenerator.ToGroup(level, settings, scene);
            var old = replace != null ? scene.AllNodes().FirstOrDefault(n => n.Id == replace) : null;
            SceneNode parent = old?.Parent ?? scene.Root;
            int index = old != null ? parent.Children.IndexOf(old) : -1;
            if (old != null)
            {
                // Same spot as the one it replaces (Tom may have moved it next to another level).
                group.Position = old.Position; group.Rotation = old.Rotation; group.Scale = old.Scale;
                tx.Remove(old);
            }
            else BWCK.Generator.Bwck.LevelGenerator.PlaceBeside(group, scene);   // next to what's there, ready to Connect (J)
            tx.Add(group, parent, index);
        }, ChangeKind.Nodes | ChangeKind.Structure | ChangeKind.Settings);
        if (group == null) return null;
        _doc.Selection.Set(group);
        foreach (var vp in _viewports) vp.FrameSelection();
        _ctx.Status($"Generated {settings.PresetName} #{settings.Seed}: {group.SelfAndDescendants().OfType<BrushNode>().Count()} brushes in {group.Children.Count} groups");
        return group.Id;
    }

    private void BuildBlueprintDialog()
    {
        var dlg = new OpenFileDialog { Filter = "Blueprint (*.json)|*.json|All files|*.*", InitialDirectory = _doc.FilePath != null ? Path.GetDirectoryName(_doc.FilePath) : _doc.Paths.Root };
        if (dlg.ShowDialog(this) != true) return;
        if (BuildBlueprint(dlg.FileName, interactive: true))
            _ctx.Status($"Built {Path.GetFileName(dlg.FileName)} — linked to this map{(_watchBlueprints.IsChecked ? " and watched: save the file to rebuild" : "")}");
    }

    private void RebuildLinkedBlueprints()
    {
        var list = LinkedBlueprints();
        if (list.Count == 0) throw new UserMessageException("No linked blueprints (File ▸ Build from blueprint…)");
        int ok = list.Count(p => BuildBlueprint(p, interactive: true));
        _ctx.Status($"Rebuilt {ok}/{list.Count} blueprint(s)");
    }

    private void UnlinkBlueprints()
    {
        if (!_doc.Scene.Properties.ContainsKey(LinkedBlueprintsKey)) return;
        _doc.Execute("Unlink blueprints", tx => { tx.ModifySceneSettings(); _doc.Scene.Properties.Remove(LinkedBlueprintsKey); }, ChangeKind.Settings);
        _blueprintStamps.Clear();
        _ctx.Status("Blueprints unlinked; the built geometry stays and is now plain map content");
    }

    private void CheckBlueprints()
    {
        foreach (var (path, stamp) in _blueprintStamps.ToList())
        {
            if (!File.Exists(path)) continue;
            var now = File.GetLastWriteTimeUtc(path);
            if (now == stamp) continue;
            if (_ctx.Tools.Active.IsBusy) return; // don't rebuild under a drag
            BuildBlueprint(path, interactive: false);
        }
    }

    /// <summary>Builds (or rebuilds) a blueprint as one undo step and links it to the map.</summary>
    private bool BuildBlueprint(string path, bool interactive)
    {
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException) { return false; } // still being written; the next timer tick retries
        _blueprintStamps[path] = File.GetLastWriteTimeUtc(path);
        var scene = _doc.Scene;
        BlueprintBuilder.Result? result = null;
        try
        {
            _doc.Execute($"Build blueprint {Path.GetFileName(path)}", tx =>
            {
                tx.ModifySceneSettings();
                result = BlueprintBuilder.Build(scene, json);
                var old = BlueprintBuilder.FindBuilt(scene, result.Id);
                SceneNode parent = old?.Parent ?? scene.Root;
                int index = old != null ? parent.Children.IndexOf(old) : -1;
                if (old != null) tx.Remove(old);
                tx.Add(result.Group, parent, index);
                var stored = _doc.Paths.MakeRelative(path);
                var links = scene.Properties.TryGetValue(LinkedBlueprintsKey, out var v) ? v.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
                if (!links.Contains(stored, StringComparer.OrdinalIgnoreCase)) { links.Add(stored); scene.Properties[LinkedBlueprintsKey] = string.Join(";", links); }
            }, ChangeKind.Nodes | ChangeKind.Structure | ChangeKind.Settings);
        }
        catch (BlueprintException ex)
        {
            _ctx.Status($"Blueprint {Path.GetFileName(path)}: {ex.Message}");
            if (interactive) MessageBox.Show(this, ex.Message, "Blueprint error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (result!.Warnings.Count > 0)
        {
            _ctx.Status($"Built {Path.GetFileName(path)} with {result.Warnings.Count} warning(s): {result.Warnings[0]}");
            if (interactive) MessageBox.Show(this, string.Join("\n", result.Warnings.Take(20)), "Blueprint warnings", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (!interactive) _ctx.Status($"Rebuilt {Path.GetFileName(path)} (changed on disk) · Ctrl+Z to undo");
        return true;
    }

    // =====================================================================================
    // Misc commands
    // =====================================================================================

    private void Copy()
    {
        var text = _ctx.Actions.CopyToText();
        if (text == null) { _ctx.Status("Nothing to copy"); return; }
        Clipboard.SetText(text);
        _ctx.Status($"Copied {_doc.Selection.TopLevel().Count} object(s)");
    }

    private void Paste()
    {
        if (!Clipboard.ContainsText()) return;
        var text = Clipboard.GetText();
        if (!text.StartsWith(EditorActions.ClipboardPrefix)) { _ctx.Status("Clipboard doesn't contain BWCK objects"); return; }
        _ctx.Status(_ctx.Actions.Paste(text, new Vector3(_ctx.GridSize, 0, _ctx.GridSize)));
    }

    private void TieToEntityPrompt()
    {
        var classes = _doc.EntityDefs.Classes.Where(c => c.IsBrushEntity).Select(c => c.ClassName).ToList();
        if (classes.Count == 0) throw new UserMessageException("No brush entity classes defined");
        var menu = new ContextMenu();
        foreach (var c in classes)
        {
            var cls = c;
            var mi = new MenuItem { Header = c };
            mi.Click += (_, _) => Run(() => _ctx.Status(_ctx.Actions.TieToEntity(cls)));
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = ViewportHost.Active ?? _viewports[0];
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void CreateTerrain()
    {
        var p = ViewCenterPoint();
        var t = new TerrainNode { Name = "Terrain", Position = new Vector3(MathF.Round(p.X), 0, MathF.Round(p.Z)) };
        _ctx.Actions.AddNode(t, "Add terrain");
        _ctx.Tools.SetActive(_ctx.Tools.Terrain);
        _ctx.Status("Terrain added. Paint with LMB (Shift lowers, Ctrl picks flatten height, [ ] radius)");
    }

    private void Play(PreviewMode mode)
    {
        var vp = ViewportHost.Active is { } a && !a.Camera.IsOrtho ? a : _viewports.First(v => !v.Camera.IsOrtho || v == _viewports[0]);
        if (_maximized != vp) { _playMaximized = vp; _maximized = vp; BuildViewGrid(); }
        else _playMaximized = null;
        // Let layout settle so the viewport has its final size before capturing the mouse.
        Dispatcher.BeginInvoke(() => vp.StartPlay(mode), DispatcherPriority.Loaded);
    }

    private void OnPlayStopped(ViewportHost vp)
    {
        if (_playMaximized == vp)
        {
            _playMaximized = null;
            _maximized = null;
            BuildViewGrid();
        }
        _ctx.Status("Back to editing");
    }
}

/// <summary>Minimal ICommand for key bindings.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action _action;
    public RelayCommand(Action action) { _action = action; }
#pragma warning disable CS0067
    public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => _action();
}
