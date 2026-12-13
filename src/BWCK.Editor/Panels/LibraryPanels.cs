using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BWCK.Core.Model;
using BWCK.Editor.Controls;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;

namespace BWCK.Editor.Panels;

/// <summary>File types the editor knows what to do with.</summary>
public static class AssetTypes
{
    public static readonly string[] Models = { ".glb", ".gltf", ".obj" };
    public static readonly string[] Textures = { ".png", ".jpg", ".jpeg", ".bmp", ".tga" };
    public static readonly string[] Maps = { ".bwmap" };

    public static bool IsModel(string path) => Models.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsTexture(string path) => Textures.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsMap(string path) => Maps.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsKnown(string path) => IsModel(path) || IsTexture(path) || IsMap(path);

    public static string Icon(string path) => IsModel(path) ? "◆" : IsTexture(path) ? "▦" : IsMap(path) ? "🗺" : "·";
}

// ============================================================================================ assets

/// <summary>
/// Browses the project folder (the folder with project.godot / bwck.project.json, or the map's folder).
/// Drag models into a viewport to place them, textures onto faces or the materials list.
/// </summary>
public sealed class AssetBrowserPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0) };
    private readonly TextBox _search = new() { ToolTip = "Search the whole project" };
    private readonly TextBlock _path = new() { Margin = new Thickness(4, 2, 4, 2), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = PropertyGrid.LabelBrush };
    private string _folder = "";
    private Point _dragStart;

    public event Action<string>? OpenMapRequested;
    public event Action<string>? CreateMaterialRequested;
    public event Action<string>? PlaceModelRequested;

    public AssetBrowserPanel(EditorContext ctx)
    {
        _ctx = ctx;
        var top = new DockPanel { Margin = new Thickness(4) };
        var up = new Button { Content = "↑", Padding = new Thickness(7, 0, 7, 0), ToolTip = "Parent folder" };
        var refresh = new Button { Content = "⟳", Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(2, 0, 4, 0), ToolTip = "Refresh" };
        up.Click += (_, _) => { var root = _ctx.Doc.Paths.Root; if (!SamePath(_folder, root)) Navigate(Path.GetDirectoryName(_folder) ?? root); };
        refresh.Click += (_, _) => Populate();
        SetDock(up, Dock.Left); SetDock(refresh, Dock.Left);
        top.Children.Add(up); top.Children.Add(refresh); top.Children.Add(_search);
        SetDock(top, Dock.Top); Children.Add(top);
        SetDock(_path, Dock.Top); Children.Add(_path);
        Children.Add(_list);

        _search.TextChanged += (_, _) => Populate();
        _list.MouseDoubleClick += (_, _) => Activate();
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Activate(); else if (e.Key == Key.Back) up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_list);
        _list.PreviewMouseMove += OnMouseMove;
        _ctx.Doc.Changed += k => { if (k.HasFlag(ChangeKind.Document)) Navigate(_ctx.Doc.Paths.Root); };
        Navigate(_ctx.Doc.Paths.Root);
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public void Navigate(string folder)
    {
        _folder = folder;
        Populate();
    }

    public void Populate()
    {
        _list.Items.Clear();
        _path.Text = _folder;
        _path.ToolTip = _folder;
        if (!Directory.Exists(_folder)) return;
        try
        {
            var q = _search.Text.Trim();
            if (q.Length > 0)
            {
                foreach (var f in SafeEnumerate(_ctx.Doc.Paths.Root, true).Where(f => AssetTypes.IsKnown(f) && Path.GetFileName(f).Contains(q, StringComparison.OrdinalIgnoreCase)).Take(500))
                    _list.Items.Add(Item(f, false, _ctx.Doc.Paths.MakeRelative(f)));
                return;
            }
            foreach (var d in Directory.GetDirectories(_folder).OrderBy(d => d))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.')) continue; // .godot, .git, .import...
                _list.Items.Add(Item(d, true, name));
            }
            foreach (var f in Directory.GetFiles(_folder).Where(AssetTypes.IsKnown).OrderBy(f => f))
                _list.Items.Add(Item(f, false, Path.GetFileName(f)));
        }
        catch (Exception ex) { _ctx.Status($"Can't read folder: {ex.Message}"); }
    }

    private static IEnumerable<string> SafeEnumerate(string root, bool recursive)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch { continue; }
            foreach (var f in files) yield return f;
            if (!recursive) continue;
            foreach (var d in dirs) if (!Path.GetFileName(d).StartsWith('.')) stack.Push(d);
        }
    }

    private static ListBoxItem Item(string path, bool folder, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = folder ? "📁" : AssetTypes.Icon(path), Width = 22 });
        sp.Children.Add(new TextBlock { Text = text });
        return new ListBoxItem { Content = sp, Tag = (path, folder), ToolTip = path };
    }

    private void Activate()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: (string path, bool folder) }) return;
        if (folder) Navigate(path);
        else if (AssetTypes.IsMap(path)) OpenMapRequested?.Invoke(path);
        else if (AssetTypes.IsTexture(path)) CreateMaterialRequested?.Invoke(path);
        else if (AssetTypes.IsModel(path)) PlaceModelRequested?.Invoke(path);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(_list) - _dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (_list.SelectedItem is not ListBoxItem { Tag: (string path, false) }) return;
        var data = new DataObject();
        data.SetData(DragFormats.Asset, path);
        data.SetData(DataFormats.FileDrop, new[] { path });
        DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy);
    }
}

// ============================================================================================ materials

/// <summary>Material library of the map: create, edit, apply (double-click), select users.</summary>
public sealed class MaterialsPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0) };
    private readonly PropertyGrid _grid = new();
    /// <summary>"Editing X · used by N faces" above the material editor: materials are shared, so say so.</summary>
    private readonly TextBlock _usage = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4), FontSize = 11 };
    private bool _usagePending;
    private readonly Dictionary<string, Border> _swatches = new(StringComparer.OrdinalIgnoreCase);
    private bool _rebuilding;
    private bool _selfEdit;
    private string _signature = "";

    public MaterialsPanel(EditorContext ctx, Func<string, string?> browseAsset)
    {
        _ctx = ctx;
        var bar = new WrapPanel { Margin = new Thickness(4) };
        Button B(string text, string tip, Action a)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 3, 3) };
            b.Click += (_, _) => { try { a(); } catch (UserMessageException ex) { _ctx.Status(ex.Message); } };
            bar.Children.Add(b);
            return b;
        }
        B("New", "Create a new material", () => Create(null));
        B("Duplicate", "Copy the selected material", Duplicate);
        B("Delete", "Delete the selected material (faces fall back to dev_grid)", Delete);
        B("Apply", "Apply to selected brushes/faces (or double-click)", Apply);
        B("Select users", "Select every brush using this material", () => { Select(); _ctx.Status(_ctx.Actions.SelectSameMaterial()); });
        SetDock(bar, Dock.Top);
        Children.Add(bar);

        var split = new Grid();
        // Material list | splitter (drag to resize) | material editor. The list scrolls, so it can be small.
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.7, GridUnitType.Star), MinHeight = 60 });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
        split.Children.Add(_list);
        var splitter = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, ToolTip = "Drag to resize the list" };
        Grid.SetRow(splitter, 1); split.Children.Add(splitter);
        var editor = new DockPanel();
        DockPanel.SetDock(_usage, Dock.Top);
        editor.Children.Add(_usage);
        editor.Children.Add(_grid);
        Grid.SetRow(editor, 2); split.Children.Add(editor);
        Children.Add(split);

        _grid.BrowseAsset = browseAsset;
        _list.SelectionChanged += (_, _) => { if (!_rebuilding) Select(); };
        _list.MouseDoubleClick += (_, _) => Apply();
        _list.AllowDrop = true;
        _list.Drop += (_, e) =>
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? (e.Data.GetData(DragFormats.Asset) is string s ? new[] { s } : null);
            if (files == null) return;
            foreach (var f in files.Where(AssetTypes.IsTexture)) Create(f);
        };
        _ctx.Doc.Changed += k =>
        {
            // Our own edits (scrubbing a value, dragging in the color popup) must not rebuild the UI under the mouse.
            if (k.HasFlag(ChangeKind.Nodes) || k.HasFlag(ChangeKind.Structure) || k.HasFlag(ChangeKind.Document)) ScheduleUsage();
            if (_selfEdit) { _grid.RefreshValues(); UpdateSwatches(); return; }
            if (k.HasFlag(ChangeKind.Document) || (k.HasFlag(ChangeKind.Settings) && Signature() != _signature)) Dispatcher.BeginInvoke(Rebuild);
        };
        Rebuild();
    }

    /// <summary>Cheap fingerprint of the material list, so unrelated settings edits don't rebuild the panel.</summary>
    private string Signature() => string.Join("|", _ctx.Doc.Scene.Materials.Select(m => $"{m.Name}:{m.Color.ToHex()}:{m.TexturePath}:{m.Emission > 0}"))
        + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_ctx.Doc.Scene.Materials);

    private void UpdateSwatches()
    {
        foreach (var m in _ctx.Doc.Scene.Materials)
            if (_swatches.TryGetValue(m.Name, out var b)) b.Background = Swatch(m);
        _signature = Signature();
    }

    private MaterialDef? Selected => (_list.SelectedItem as ListBoxItem)?.Tag is string name ? _ctx.Doc.Scene.FindMaterial(name) : null;

    public void Rebuild()
    {
        _rebuilding = true;
        var current = _ctx.CurrentMaterial;
        _list.Items.Clear();
        _swatches.Clear();
        _signature = Signature();
        foreach (var m in _ctx.Doc.Scene.Materials)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var swatch = new Border
            {
                Width = 26, Height = 18, Margin = new Thickness(0, 1, 6, 1), CornerRadius = new CornerRadius(2),
                BorderBrush = Brushes.Black, BorderThickness = new Thickness(1),
                Background = Swatch(m),
            };
            _swatches[m.Name] = swatch;
            sp.Children.Add(swatch);
            sp.Children.Add(new TextBlock { Text = m.Name, VerticalAlignment = VerticalAlignment.Center });
            if (m.Emission > 0) sp.Children.Add(new TextBlock { Text = "  ✦", Foreground = Brushes.Gold, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = sp, Tag = m.Name };
            _list.Items.Add(item);
            if (string.Equals(m.Name, current, StringComparison.OrdinalIgnoreCase)) _list.SelectedItem = item;
        }
        _rebuilding = false;
        var sel = Selected;
        if (sel != null) _grid.SetTargets(new object[] { sel }, Commit); else _grid.Clear();
        UpdateUsage();
    }

    private void ScheduleUsage()
    {
        if (_usagePending) return;
        _usagePending = true;
        Dispatcher.BeginInvoke(() => { _usagePending = false; UpdateUsage(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void UpdateUsage()
    {
        var m = Selected;
        if (m == null) { _usage.Text = ""; return; }
        var (faces, brushes, other) = _ctx.Actions.MaterialUsage(m.Name);
        var used = faces == 0 && other == 0 ? "not used yet"
            : "used by " + string.Join(" + ", new[] { faces > 0 ? $"{faces} face(s) on {brushes} brush(es)" : null, other > 0 ? $"{other} terrain/road(s)" : null }.Where(x => x != null));
        bool shared = faces + other > 0;
        _usage.Text = $"Editing material '{m.Name}' · {used}" + (m.Name == MaterialDef.DefaultName ? " (the default for new brushes)" : "")
            + (shared ? ". Changes here apply to all of them; to texture just your selection, use the Inspector's Surface section." : ".");
        _usage.Foreground = shared ? Brushes.Goldenrod : PropertyGrid.LabelBrush;
    }

    private Brush Swatch(MaterialDef m)
    {
        var c = Color.FromRgb((byte)(m.Color.R * 255), (byte)(m.Color.G * 255), (byte)(m.Color.B * 255));
        if (!string.IsNullOrEmpty(m.TexturePath))
        {
            try
            {
                var path = _ctx.Doc.Paths.Resolve(m.TexturePath);
                if (File.Exists(path))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(path);
                    bmp.DecodePixelWidth = 32;
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    return new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                }
            }
            catch { /* fall back to color */ }
        }
        return new SolidColorBrush(c);
    }

    private void Select()
    {
        var m = Selected;
        if (m == null) { _grid.Clear(); return; }
        _ctx.CurrentMaterial = m.Name;
        _ctx.Tools.Brush.Options.Material = m.Name;
        _grid.SetTargets(new object[] { m }, Commit);
        UpdateUsage();
    }

    private void Commit(string prop, Action mutate, bool merge)
    {
        var m = Selected;
        if (m == null) return;
        if (prop == nameof(MaterialDef.TexturePath) && m.Name == MaterialDef.DefaultName)
        {
            // dev_grid is the fallback on every untextured face: giving it a texture would repaint the whole map.
            // Make a material from the image instead (and put it on the selection, if any).
            var old = m.TexturePath;
            mutate();
            var chosen = m.TexturePath;
            m.TexturePath = old;
            _grid.RefreshValues();
            if (string.IsNullOrWhiteSpace(chosen)) return;
            if (_ctx.Actions.HasMaterialTargets()) _ctx.Status(_ctx.Actions.ApplyTexture(chosen) + " (dev_grid stays as the default)");
            else CreateFromStoredTexture(chosen);
            _ctx.CurrentMaterial = _ctx.Actions.MaterialForTexture(chosen)?.Name ?? _ctx.CurrentMaterial;
            Rebuild();
            return;
        }
        var oldName = m.Name;
        _selfEdit = prop != nameof(MaterialDef.Name);
        try
        {
            _ctx.Doc.Execute($"Material {prop}", tx =>
            {
                tx.ModifySceneSettings();
                mutate();
                if (prop == nameof(MaterialDef.Name))
                {
                    var newName = m.Name.Trim();
                    if (newName.Length == 0) throw new UserMessageException("Material name can't be empty");
                    if (_ctx.Doc.Scene.Materials.Any(o => o != m && string.Equals(o.Name, newName, StringComparison.OrdinalIgnoreCase)))
                        throw new UserMessageException($"A material called '{newName}' already exists");
                    m.Name = newName;
                    EditorActions.RenameMaterialReferences(tx, _ctx.Doc.Scene, oldName, newName);
                    if (string.Equals(_ctx.CurrentMaterial, oldName, StringComparison.OrdinalIgnoreCase)) _ctx.CurrentMaterial = newName;
                }
            }, ChangeKind.Settings | ChangeKind.Nodes, merge);
        }
        catch (UserMessageException ex) { _ctx.Status(ex.Message); Rebuild(); }
        finally { _selfEdit = false; }
    }

    public void Create(string? texturePath) => CreateFromStoredTexture(texturePath != null ? _ctx.Doc.Paths.MakeRelative(texturePath) : null);

    /// <summary>New material, textured with a project-relative image path (or a flat grey when null).</summary>
    private void CreateFromStoredTexture(string? storedTexture)
    {
        var scene = _ctx.Doc.Scene;
        var name = _ctx.Actions.UniqueMaterialName(storedTexture != null ? Path.GetFileNameWithoutExtension(storedTexture) : "material");
        var m = new MaterialDef { Name = name, Color = ColorRgb.White };
        if (storedTexture != null) m.TexturePath = storedTexture;
        else m.Color = ColorRgb.Parse("#a0a0a0");
        _ctx.Doc.Execute($"New material {name}", tx => { tx.ModifySceneSettings(); scene.Materials.Add(m); }, ChangeKind.Settings);
        _ctx.CurrentMaterial = name;
        Rebuild();
        _ctx.Status($"Created material '{name}'");
    }

    private void Duplicate()
    {
        var m = Selected ?? throw new UserMessageException("Select a material first");
        var copy = m.Clone();
        var name = m.Name + "_copy";
        for (int i = 2; _ctx.Doc.Scene.FindMaterial(name) != null; i++) name = $"{m.Name}_copy{i}";
        copy.Name = name;
        _ctx.Doc.Execute($"Duplicate material {m.Name}", tx => { tx.ModifySceneSettings(); _ctx.Doc.Scene.Materials.Add(copy); }, ChangeKind.Settings);
        _ctx.CurrentMaterial = name;
        Rebuild();
    }

    private void Delete()
    {
        var m = Selected ?? throw new UserMessageException("Select a material first");
        if (m.Name == MaterialDef.DefaultName) throw new UserMessageException("dev_grid is the fallback material and can't be deleted");
        _ctx.Doc.Execute($"Delete material {m.Name}", tx =>
        {
            tx.ModifySceneSettings();
            _ctx.Doc.Scene.Materials.Remove(m);
            EditorActions.RenameMaterialReferences(tx, _ctx.Doc.Scene, m.Name, MaterialDef.DefaultName);
        }, ChangeKind.Settings | ChangeKind.Nodes);
        _ctx.CurrentMaterial = MaterialDef.DefaultName;
        Rebuild();
    }

    private void Apply()
    {
        var m = Selected ?? throw new UserMessageException("Select a material first");
        _ctx.Status(_ctx.Actions.ApplyMaterial(m.Name));
    }
}

// ============================================================================================ entities

/// <summary>Entity classes from bwck.entities.json, grouped by category. Click to arm the entity tool, or drag into a viewport.</summary>
public sealed class EntityPalettePanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0) };
    private readonly TextBlock _desc = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), Foreground = PropertyGrid.LabelBrush, MinHeight = 36 };
    private Point _dragStart;
    private bool _rebuilding;

    public EntityPalettePanel(EditorContext ctx)
    {
        _ctx = ctx;
        SetDock(_desc, Dock.Bottom);
        Children.Add(_desc);
        Children.Add(_list);
        _list.SelectionChanged += (_, _) =>
        {
            if (_rebuilding || _list.SelectedItem is not ListBoxItem { Tag: EntityClassDef def }) return;
            _desc.Text = $"{def.ClassName}{(def.IsBrushEntity ? " (brush entity: select brushes and press Ctrl+T)" : "")}\n{def.Description}";
            _ctx.Tools.Entity.Options.ClassName = def.ClassName;
            if (!def.IsBrushEntity) _ctx.Tools.SetActive(_ctx.Tools.Entity);
        };
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_list);
        _list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _list.SelectedItem is not ListBoxItem { Tag: EntityClassDef def } || def.IsBrushEntity) return;
            var d = e.GetPosition(_list) - _dragStart;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            DragDrop.DoDragDrop(_list, new DataObject(DragFormats.EntityClass, def.ClassName), DragDropEffects.Copy);
        };
        _list.MouseDoubleClick += (_, _) =>
        {
            if (_list.SelectedItem is ListBoxItem { Tag: EntityClassDef { IsBrushEntity: true } def })
                try { _ctx.Status(_ctx.Actions.TieToEntity(def.ClassName)); } catch (UserMessageException ex) { _ctx.Status(ex.Message); }
        };
        _ctx.Doc.Changed += k => { if (k.HasFlag(ChangeKind.Document)) Rebuild(); };
        Rebuild();
    }

    public void Rebuild()
    {
        _rebuilding = true;
        _list.Items.Clear();
        foreach (var g in _ctx.Doc.EntityDefs.Classes.GroupBy(c => c.Category).OrderBy(g => g.Key))
        {
            _list.Items.Add(new ListBoxItem
            {
                Content = new TextBlock { Text = g.Key.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = PropertyGrid.LabelBrush, Margin = new Thickness(0, 6, 0, 1) },
                IsEnabled = false, Focusable = false,
            });
            foreach (var def in g.OrderBy(d => d.ClassName))
            {
                var c = def.EditorColor;
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new Border { Width = 10, Height = 10, Margin = new Thickness(4, 0, 8, 0), Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))), CornerRadius = new CornerRadius(def.IsBrushEntity ? 0 : 5) });
                sp.Children.Add(new TextBlock { Text = def.ClassName });
                _list.Items.Add(new ListBoxItem { Content = sp, Tag = def, ToolTip = def.Description });
            }
        }
        _rebuilding = false;
    }
}

// ============================================================================================ world

/// <summary>Map-wide settings: environment (sky, sun, ambient, fog), export options and map info.</summary>
public sealed class WorldPanel : TabControl
{
    private readonly EditorContext _ctx;
    private readonly PropertyGrid _env = new();
    private readonly PropertyGrid _export = new();
    private readonly PropertyGrid _map = new();
    private bool _selfEdit;

    public WorldPanel(EditorContext ctx, Func<string, string?> browseAsset)
    {
        _ctx = ctx;
        _env.BrowseAsset = _export.BrowseAsset = browseAsset;
        Items.Add(new TabItem { Header = "Environment", Content = _env });
        Items.Add(new TabItem { Header = "Export", Content = _export });
        Items.Add(new TabItem { Header = "Map", Content = _map });
        _ctx.Doc.Changed += k =>
        {
            if (_selfEdit) { _env.RefreshValues(); _export.RefreshValues(); _map.RefreshValues(); return; }
            if (k.HasFlag(ChangeKind.Settings) || k.HasFlag(ChangeKind.Document)) Retarget();
        };
        Retarget();
    }

    private void Retarget()
    {
        var s = _ctx.Doc.Scene;
        _env.SetTargets(new object[] { s.Environment }, Commit);
        _export.SetTargets(new object[] { s.Export }, Commit);
        _map.SetTargets(new object[] { s }, Commit);
    }

    private void Commit(string prop, Action mutate, bool merge)
    {
        _selfEdit = true;
        try { _ctx.Doc.Execute($"Change {PropertyGrid.SplitCamel(prop)}", tx => { tx.ModifySceneSettings(); mutate(); }, ChangeKind.Settings, merge); }
        finally { _selfEdit = false; }
    }
}

// ============================================================================================ tool options

/// <summary>Options of the active tool (not part of the map, so no undo).</summary>
public sealed class ToolOptionsPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly PropertyGrid _grid = new();
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6), Foreground = PropertyGrid.LabelBrush };
    private readonly TextBlock _title = new() { Margin = new Thickness(6, 4, 6, 0), FontWeight = FontWeights.SemiBold };

    public ToolOptionsPanel(EditorContext ctx)
    {
        _ctx = ctx;
        SetDock(_title, Dock.Top); Children.Add(_title);
        SetDock(_hint, Dock.Top); Children.Add(_hint);
        Children.Add(_grid);
        _grid.MaterialNames = () => _ctx.Doc.Scene.Materials.Select(m => m.Name);
        _grid.EntityClasses = () => _ctx.Doc.EntityDefs.Classes.Select(c => c.ClassName);
        _ctx.ToolChanged += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var t = _ctx.Tools.Active;
        _title.Text = $"{t.Name} tool  ({t.Shortcut})";
        _hint.Text = t.Hint;
        if (t.Settings != null) _grid.SetTargets(new[] { t.Settings }, (_, mutate, _) => { mutate(); _ctx.Redraw(); });
        else _grid.Clear();
    }

    public void RefreshValues() => _grid.RefreshValues();
}
