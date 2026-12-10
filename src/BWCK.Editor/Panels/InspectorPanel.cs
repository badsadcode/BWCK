using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Editor.Controls;
using BWCK.Editor.Editor;

namespace BWCK.Editor.Panels;

/// <summary>
/// Object inspector: properties of the selected nodes (or selected brush faces when faces are picked),
/// typed entity properties from the entity definitions, and a free-form key/value table that is exported
/// to the game as-is.
/// </summary>
public sealed class InspectorPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly TextBlock _header = new() { Margin = new Thickness(6, 4, 6, 4), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly PropertyGrid _grid = new();
    private bool _dirtyRebuild = true;
    private bool _selfEdit;

    public InspectorPanel(EditorContext ctx, Func<string, string?> browseAsset)
    {
        _ctx = ctx;
        SetDock(_header, Dock.Top);
        Children.Add(_header);
        Children.Add(_grid);
        _grid.MaterialNames = () => _ctx.Doc.Scene.Materials.Select(m => m.Name);
        _grid.EntityClasses = () => _ctx.Doc.EntityDefs.Classes.Select(c => c.ClassName);
        _grid.BrowseAsset = browseAsset;
        _grid.ExtraContent = BuildExtra;

        _ctx.Doc.Selection.Changed += () => { _dirtyRebuild = true; Dispatcher.BeginInvoke(Refresh); };
        _ctx.Doc.Changed += kind =>
        {
            if (_selfEdit) { _grid.RefreshValues(); return; }
            if (kind.HasFlag(ChangeKind.Structure) || kind.HasFlag(ChangeKind.Document)) _dirtyRebuild = true;
            Dispatcher.BeginInvoke(Refresh);
        };
        Refresh();
    }

    private void Refresh()
    {
        var sel = _ctx.Doc.Selection;
        if (!_dirtyRebuild) { _grid.RefreshValues(); return; }
        _dirtyRebuild = false;

        if (sel.Faces.Count > 0)
        {
            _header.Text = sel.Faces.Count == 1 ? $"Face {sel.Faces[0].Face} of {sel.Faces[0].Brush.Name}" : $"{sel.Faces.Count} faces";
            _grid.SetTargets(sel.Faces.Select(f => (object)new FaceProxy(f.Brush, f.Face)).ToList(), CommitFace);
            return;
        }
        var nodes = sel.Nodes.ToList();
        if (nodes.Count == 0)
        {
            _header.Text = "Nothing selected";
            _grid.Clear();
            return;
        }
        _header.Text = nodes.Count == 1 ? $"{nodes[0].Name}  ({TypeLabel(nodes[0])})" : $"{nodes.Count} objects";
        _grid.SetTargets(nodes.Cast<object>().ToList(), CommitNodes);
    }

    public static string TypeLabel(SceneNode n) => n switch
    {
        BrushNode b => b.Role == BrushRole.Solid ? "brush" : $"brush · {b.Role}",
        ModelNode => "model",
        LightNode l => $"{l.Type} light",
        EntityNode e => e.ClassName,
        TerrainNode => "terrain",
        PathNode p => $"path · {p.Purpose}",
        GroupNode => "group",
        NoteNode note => note.TypeLabel,
        _ => n.GetType().Name,
    };

    private void CommitNodes(string prop, Action mutate, bool merge) => Run($"Change {prop}", tx =>
    {
        foreach (var n in _ctx.Doc.Selection.Nodes) tx.Modify(n);
        mutate();
    }, prop == nameof(SceneNode.Name) ? ChangeKind.Nodes | ChangeKind.Structure : ChangeKind.Nodes, merge);

    private void CommitFace(string prop, Action mutate, bool merge) => Run($"Face {prop}", tx =>
    {
        foreach (var b in _ctx.Doc.Selection.Faces.Select(f => f.Brush).Distinct()) tx.Modify(b);
        mutate();
    }, ChangeKind.Nodes, merge);

    private void Run(string name, Action<BWCK.Core.Undo.ChangeTransaction> edit, ChangeKind kind, bool merge)
    {
        _selfEdit = !kind.HasFlag(ChangeKind.Structure);
        try { _ctx.Doc.Execute(name, edit, kind, merge); }
        catch (UserMessageException ex) { _ctx.Status(ex.Message); }
        finally { _selfEdit = false; }
    }

    // ======================================================================= extra sections

    private UIElement? BuildExtra(IReadOnlyList<object> targets)
    {
        var nodes = targets.OfType<SceneNode>().ToList();
        if (nodes.Count == 0) return null;
        var stack = new StackPanel();

        // Typed entity properties from the definition (only when all are the same class).
        if (nodes.All(n => n is EntityNode) && nodes.Cast<EntityNode>().Select(e => e.ClassName).Distinct().Count() == 1)
        {
            var def = _ctx.Doc.EntityDefs.Find(((EntityNode)nodes[0]).ClassName);
            if (def != null && def.Properties.Count > 0) stack.Children.Add(PropertyGrid.Section($"{def.ClassName} properties", EntityProps(def, nodes)));
        }
        if (nodes.Count == 1) stack.Children.Add(PropertyGrid.Section("Custom properties", CustomProps(nodes[0])));
        if (nodes.Count == 1 && nodes[0] is BrushNode bn)
        {
            var info = new TextBlock { Margin = new Thickness(6, 2, 6, 4), Foreground = PropertyGrid.LabelBrush, TextWrapping = TextWrapping.Wrap };
            var size = bn.Brush.LocalBounds().Size;
            info.Text = $"{bn.Brush.Faces.Count} faces · {bn.Brush.Vertices().Count()} vertices\nSize {size.X:0.##} × {size.Y:0.##} × {size.Z:0.##} m" + (bn.Brush.IsValid ? "" : "\n⚠ invalid (degenerate) brush");
            stack.Children.Add(PropertyGrid.Section("Brush info", info));
        }
        return stack;
    }

    private UIElement EntityProps(EntityClassDef def, List<SceneNode> nodes)
    {
        var panel = new StackPanel();
        if (!string.IsNullOrEmpty(def.Description))
            panel.Children.Add(new TextBlock { Text = def.Description, TextWrapping = TextWrapping.Wrap, Foreground = PropertyGrid.LabelBrush, Margin = new Thickness(6, 2, 6, 4), FontStyle = FontStyles.Italic });
        foreach (var pd in def.Properties)
        {
            var key = pd.Name;
            object? Get()
            {
                string? first = null; bool set = false;
                foreach (var n in nodes)
                {
                    var v = n.Properties.TryGetValue(key, out var s) ? s : pd.Default;
                    if (!set) { first = v; set = true; } else if (first != v) return PropertyGrid.Mixed.Value;
                }
                return first;
            }
            void Set(string value, bool merge) => Run($"Change {key}", tx =>
            {
                foreach (var n in nodes) { tx.Modify(n); n.Properties[key] = value; }
            }, ChangeKind.Nodes, merge);

            FrameworkElement editor = pd.Type switch
            {
                EntityPropertyType.Bool => _grid.BoolEditor(() => Get() is string s ? s == "true" || s == "1" : Get(), b => Set(b ? "true" : "false", false)),
                EntityPropertyType.Choice => _grid.ChoiceEditor(() => pd.Choices, Get, s => Set(s, false)),
                EntityPropertyType.Color => _grid.ColorEditor(() => Get() is string s && ColorRgb.TryParse(s, out var c) ? c : Get(), (c, m) => Set(c.ToHex(), m)),
                EntityPropertyType.Float or EntityPropertyType.Int => _grid.NumberEditor(pd.Type == EntityPropertyType.Int ? typeof(int) : typeof(float),
                    () => Get() is string s ? (PropertyGrid.TryEvaluate(s, out var d) ? (pd.Type == EntityPropertyType.Int ? (int)d : (object)(float)d) : 0f) : Get(),
                    (v, m) => Set(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!, m), null),
                _ => _grid.TextEditor(Get, s => Set(s, false)),
            };
            panel.Children.Add(Row(key, editor, pd.Description));
        }
        return panel;
    }

    private UIElement CustomProps(SceneNode node)
    {
        var panel = new StackPanel();
        var defined = node is EntityNode en ? _ctx.Doc.EntityDefs.Find(en.ClassName)?.Properties.Select(p => p.Name).ToHashSet() ?? new HashSet<string>() : new HashSet<string>();
        foreach (var kv in node.Properties.Where(kv => !defined.Contains(kv.Key)).OrderBy(kv => kv.Key))
        {
            var key = kv.Key;
            var value = _grid.TextEditor(() => node.Properties.TryGetValue(key, out var v) ? v : "", v => Run($"Change {key}", tx => { tx.Modify(node); node.Properties[key] = v; }, ChangeKind.Nodes, false));
            var dock = new DockPanel();
            var del = new Button { Content = "✕", Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(2, 0, 0, 0), ToolTip = "Remove property" };
            del.Click += (_, _) => { Run($"Remove {key}", tx => { tx.Modify(node); node.Properties.Remove(key); }, ChangeKind.Nodes, false); _dirtyRebuild = true; Refresh(); };
            SetDock(del, Dock.Right);
            dock.Children.Add(del);
            dock.Children.Add(value);
            panel.Children.Add(Row(key, dock, null));
        }
        // "Add" row
        var add = new DockPanel { Margin = new Thickness(6, 4, 2, 4) };
        var keyBox = new TextBox { Width = 90, ToolTip = "Key" };
        var valBox = new TextBox { ToolTip = "Value" };
        var addBtn = new Button { Content = "Add", Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(2, 0, 0, 0) };
        void DoAdd()
        {
            var k = keyBox.Text.Trim();
            if (k.Length == 0) return;
            Run($"Add {k}", tx => { tx.Modify(node); node.Properties[k] = valBox.Text; }, ChangeKind.Nodes, false);
            _dirtyRebuild = true; Refresh();
        }
        addBtn.Click += (_, _) => DoAdd();
        valBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) DoAdd(); };
        SetDock(keyBox, Dock.Left); SetDock(addBtn, Dock.Right);
        add.Children.Add(keyBox); add.Children.Add(addBtn); add.Children.Add(valBox);
        panel.Children.Add(add);
        panel.Children.Add(new TextBlock { Text = "Exported in node extras (glTF) and the JSON sidecar.", Foreground = PropertyGrid.LabelBrush, FontSize = 11, Margin = new Thickness(6, 0, 6, 4) });
        return panel;
    }

    private static UIElement Row(string label, FrameworkElement editor, string? tooltip)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 2, 1), MinHeight = 22 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star) });
        var lbl = new TextBlock { Text = label, Foreground = PropertyGrid.LabelBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = string.IsNullOrEmpty(tooltip) ? null : tooltip };
        row.Children.Add(lbl);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }
}

/// <summary>Editable view of one brush face for the inspector (surface tool).</summary>
public sealed class FaceProxy
{
    private readonly BrushNode _brush;
    private readonly int _face;
    public FaceProxy(BrushNode brush, int face) { _brush = brush; _face = face; }
    private BrushFace F => _brush.Brush.Faces[Math.Clamp(_face, 0, _brush.Brush.Faces.Count - 1)];

    [Category("Surface"), MaterialName] public string Material { get => F.Material; set => F.Material = value; }
    [Category("Texture mapping")] public UvMapping Mapping { get => F.Uv.Mapping; set => F.Uv.Mapping = value; }
    [Category("Texture mapping"), DisplayName("Scale U")] public float ScaleU { get => F.Uv.ScaleU; set => F.Uv.ScaleU = value; }
    [Category("Texture mapping"), DisplayName("Scale V")] public float ScaleV { get => F.Uv.ScaleV; set => F.Uv.ScaleV = value; }
    [Category("Texture mapping"), DisplayName("Offset U")] public float OffsetU { get => F.Uv.OffsetU; set => F.Uv.OffsetU = value; }
    [Category("Texture mapping"), DisplayName("Offset V")] public float OffsetV { get => F.Uv.OffsetV; set => F.Uv.OffsetV = value; }
    [Category("Texture mapping"), DisplayName("Rotation (°)")] public float Rotation { get => F.Uv.Rotation; set => F.Uv.Rotation = value; }

    public override bool Equals(object? obj) => obj is FaceProxy p && p._brush == _brush && p._face == _face;
    public override int GetHashCode() => HashCode.Combine(_brush, _face);
}
