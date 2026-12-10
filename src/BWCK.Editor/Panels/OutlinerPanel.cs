using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BWCK.Core.Model;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;

namespace BWCK.Editor.Panels;

/// <summary>
/// Scene hierarchy. Implemented as a flattened, indented ListBox (rather than a TreeView) because that gives
/// us extended multi-selection, virtualization and simple drag & drop for free.
/// </summary>
public sealed class OutlinerPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0) };
    private readonly TextBox _filter = new() { Margin = new Thickness(4), ToolTip = "Filter by name, type or tag" };
    private readonly HashSet<Guid> _collapsed = new();
    /// <summary>Groups we've shown before. A group seen for the first time with many children starts collapsed:
    /// every row is a handful of WPF elements, and a generated level has thousands of brushes.</summary>
    private readonly HashSet<Guid> _seen = new();
    private const int AutoCollapseChildren = 12;
    private readonly List<Row> _rows = new();
    private bool _syncing;
    private Point _dragStart;
    private bool _pendingRebuild;

    private sealed class Row
    {
        public required SceneNode Node;
        public required ListBoxItem Item;
        public required TextBlock Eye;
        public required TextBlock Lock;
        public required TextBlock Label;
        public required TextBlock Type;
    }

    private static readonly Brush DimBrush = new SolidColorBrush(Color.FromRgb(0x80, 0x84, 0x8C));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDF, 0xE4));

    public OutlinerPanel(EditorContext ctx)
    {
        _ctx = ctx;
        SetDock(_filter, Dock.Top);
        Children.Add(_filter);
        Children.Add(_list);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        _list.AllowDrop = true;

        _filter.TextChanged += (_, _) => Rebuild();
        _list.SelectionChanged += (_, _) => PushSelection();
        _list.MouseDoubleClick += (_, _) => ViewportHost.Active?.FrameSelection();
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_list);
        _list.PreviewMouseMove += OnMouseMove;
        _list.DragOver += OnDragOver;
        _list.Drop += OnDrop;
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { Try(() => _ctx.Actions.Delete()); e.Handled = true; }
            else if (e.Key == Key.F) { ViewportHost.Active?.FrameSelection(); e.Handled = true; }
        };
        _list.ContextMenu = BuildContextMenu();

        _ctx.Doc.Changed += kind =>
        {
            if (kind.HasFlag(ChangeKind.Structure) || kind.HasFlag(ChangeKind.Document)) ScheduleRebuild();
            else UpdateFlags();
        };
        _ctx.Doc.Selection.Changed += PullSelection;
        Rebuild();
    }

    private void ScheduleRebuild()
    {
        if (_pendingRebuild) return;
        _pendingRebuild = true;
        Dispatcher.BeginInvoke(() => { _pendingRebuild = false; Rebuild(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Try(Func<string> action)
    {
        try { _ctx.Status(action()); }
        catch (UserMessageException ex) { _ctx.Status(ex.Message); }
    }

    // ======================================================================= build

    public void Rebuild()
    {
        _syncing = true;
        _list.Items.Clear();
        _rows.Clear();
        var filter = _filter.Text.Trim();
        foreach (var child in _ctx.Doc.Scene.Root.Children) AddRows(child, 0, filter);
        _syncing = false;
        PullSelection();
    }

    private bool Matches(SceneNode n, string filter) =>
        n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        n.Tags.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        InspectorPanel.TypeLabel(n).Contains(filter, StringComparison.OrdinalIgnoreCase);

    private void AddRows(SceneNode node, int depth, string filter)
    {
        bool filtering = filter.Length > 0;
        if (filtering)
        {
            // Flat list of matches when filtering.
            if (Matches(node, filter)) _rows.Add(MakeRow(node, 0, false));
            foreach (var c in node.Children) AddRows(c, 0, filter);
            return;
        }
        if (node.Children.Count >= AutoCollapseChildren && _seen.Add(node.Id)) _collapsed.Add(node.Id);
        _rows.Add(MakeRow(node, depth, node.Children.Count > 0));
        if (!_collapsed.Contains(node.Id))
            foreach (var c in node.Children) AddRows(c, depth + 1, filter);
    }

    private Row MakeRow(SceneNode node, int depth, bool expandable)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(depth * 14, 0, 0, 0) };
        var arrow = new TextBlock { Width = 14, Text = expandable ? (_collapsed.Contains(node.Id) ? "▸" : "▾") : "", Foreground = DimBrush, Cursor = expandable ? Cursors.Hand : null };
        if (expandable)
            arrow.MouseLeftButtonDown += (_, e) =>
            {
                if (!_collapsed.Remove(node.Id)) _collapsed.Add(node.Id);
                Rebuild();
                e.Handled = true;
            };
        var eye = new TextBlock { Width = 18, Cursor = Cursors.Hand, ToolTip = "Toggle visibility", TextAlignment = TextAlignment.Center };
        eye.MouseLeftButtonDown += (_, e) =>
        {
            _ctx.Doc.Execute(node.Visible ? "Hide" : "Show", tx => { tx.Modify(node); node.Visible = !node.Visible; });
            e.Handled = true;
        };
        var lk = new TextBlock { Width = 18, Cursor = Cursors.Hand, ToolTip = "Toggle lock", TextAlignment = TextAlignment.Center };
        lk.MouseLeftButtonDown += (_, e) =>
        {
            _ctx.Doc.Execute(node.Locked ? "Unlock" : "Lock", tx => { tx.Modify(node); node.Locked = !node.Locked; });
            e.Handled = true;
        };
        var icon = new TextBlock { Text = Icon(node), Width = 20, Foreground = IconBrush(node) };
        var label = new TextBlock { Text = node.Name };
        var type = new TextBlock { Text = "  " + InspectorPanel.TypeLabel(node), Foreground = DimBrush, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(arrow);
        panel.Children.Add(eye);
        panel.Children.Add(lk);
        panel.Children.Add(icon);
        panel.Children.Add(label);
        panel.Children.Add(type);
        var item = new ListBoxItem { Content = panel, Tag = node, Padding = new Thickness(2, 1, 2, 1) };
        _list.Items.Add(item);
        var row = new Row { Node = node, Item = item, Eye = eye, Lock = lk, Label = label, Type = type };
        UpdateRow(row);
        return row;
    }

    private static void UpdateRow(Row r)
    {
        r.Eye.Text = r.Node.Visible ? "👁" : "–";
        r.Eye.Foreground = r.Node.Visible ? TextBrush : DimBrush;
        r.Lock.Text = r.Node.Locked ? "🔒" : "·";
        r.Lock.Foreground = r.Node.Locked ? TextBrush : DimBrush;
        r.Label.Foreground = r.Node.Visible ? TextBrush : DimBrush;
        if (r.Label.Text != r.Node.Name) r.Label.Text = r.Node.Name;
        var typeText = "  " + InspectorPanel.TypeLabel(r.Node);
        if (r.Type.Text != typeText) r.Type.Text = typeText;
    }

    private void UpdateFlags()
    {
        foreach (var r in _rows) UpdateRow(r);
    }

    public static string Icon(SceneNode n) => n switch
    {
        BrushNode => "■",
        ModelNode => "◆",
        LightNode => "☀",
        EntityNode => "●",
        TerrainNode => "▲",
        PathNode => "〰",
        GroupNode => "▣",
        NoteNode note => note.Kind == NoteKind.Placeholder ? "⌖" : "✎",
        _ => "?",
    };

    private static Brush IconBrush(SceneNode n) => new SolidColorBrush(n switch
    {
        BrushNode b when b.Role == BrushRole.Trigger => Color.FromRgb(240, 160, 60),
        BrushNode => Color.FromRgb(150, 170, 200),
        ModelNode => Color.FromRgb(120, 200, 255),
        LightNode => Color.FromRgb(255, 220, 90),
        EntityNode => Color.FromRgb(90, 220, 140),
        TerrainNode => Color.FromRgb(140, 190, 90),
        PathNode => Color.FromRgb(220, 140, 220),
        NoteNode note => Color.FromRgb((byte)(note.KindColor.R * 255), (byte)(note.KindColor.G * 255), (byte)(note.KindColor.B * 255)),
        _ => Color.FromRgb(200, 200, 200),
    });

    // ======================================================================= selection sync

    private void PushSelection()
    {
        if (_syncing) return;
        _syncing = true;
        _ctx.Doc.Selection.Set(_list.SelectedItems.Cast<ListBoxItem>().Select(i => (SceneNode)i.Tag));
        _syncing = false;
        _ctx.Redraw();
    }

    private void PullSelection()
    {
        if (_syncing) return;
        _syncing = true;
        var sel = _ctx.Doc.Selection;
        _list.SelectedItems.Clear();
        ListBoxItem? first = null;
        foreach (var r in _rows)
        {
            if (!sel.Contains(r.Node)) continue;
            _list.SelectedItems.Add(r.Item);
            first ??= r.Item;
        }
        // Expand collapsed ancestors of the primary selection so it becomes visible.
        if (first == null && sel.Primary != null && _filter.Text.Length == 0)
        {
            bool expanded = false;
            for (var p = sel.Primary.Parent; p != null; p = p.Parent) expanded |= _collapsed.Remove(p.Id);
            if (expanded) { _syncing = false; Rebuild(); return; }
        }
        first?.BringIntoView();
        _syncing = false;
    }

    // ======================================================================= drag & drop (reparent)

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _list.SelectedItems.Count == 0) return;
        var d = e.GetPosition(_list) - _dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (e.OriginalSource is DependencyObject src && FindItem(src) == null) return; // scrollbar etc.
        var data = new DataObject("BWCK.OutlinerNodes", _ctx.Doc.Selection.TopLevel());
        DragDrop.DoDragDrop(_list, data, DragDropEffects.Move);
    }

    private static ListBoxItem? FindItem(DependencyObject d)
    {
        while (d != null && d is not ListBoxItem) d = VisualTreeHelper.GetParent(d);
        return d as ListBoxItem;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("BWCK.OutlinerNodes") ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("BWCK.OutlinerNodes") is not List<SceneNode> nodes) return;
        var targetItem = e.OriginalSource is DependencyObject d ? FindItem(d) : null;
        var target = targetItem?.Tag as SceneNode;
        SceneNode parent;
        int index = -1;
        if (target == null) parent = _ctx.Doc.Scene.Root;
        else if (target is GroupNode || target is EntityNode) parent = target;
        else { parent = target.Parent ?? _ctx.Doc.Scene.Root; index = parent.Children.IndexOf(target) + 1; }
        // Can't drop a node into itself or its own descendants.
        nodes = nodes.Where(n => n != parent && !parent.IsDescendantOf(n)).ToList();
        if (nodes.Count == 0) return;
        Try(() => _ctx.Actions.Reparent(nodes, parent, index));
    }

    // ======================================================================= context menu

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        void Add(string header, string gesture, Func<string> action)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture };
            mi.Click += (_, _) => Try(action);
            menu.Items.Add(mi);
        }
        var frame = new MenuItem { Header = "Frame", InputGestureText = "F" };
        frame.Click += (_, _) => ViewportHost.Active?.FrameSelection();
        menu.Items.Add(frame);
        menu.Items.Add(new Separator());
        Add("Group", "Ctrl+G", _ctx.Actions.Group);
        Add("Ungroup", "Ctrl+Shift+G", _ctx.Actions.Ungroup);
        Add("Duplicate", "Ctrl+D", () => _ctx.Actions.Duplicate(System.Numerics.Vector3.Zero));
        menu.Items.Add(new Separator());
        Add("Hide", "H", _ctx.Actions.HideSelected);
        Add("Unhide all", "Alt+H", _ctx.Actions.UnhideAll);
        Add("Toggle lock", "", _ctx.Actions.ToggleLock);
        menu.Items.Add(new Separator());
        var expand = new MenuItem { Header = "Expand all" };
        expand.Click += (_, _) => { _collapsed.Clear(); Rebuild(); };
        var collapse = new MenuItem { Header = "Collapse all" };
        collapse.Click += (_, _) => { foreach (var n in _ctx.Doc.Scene.AllNodes().Where(n => n.Children.Count > 0)) _collapsed.Add(n.Id); Rebuild(); };
        menu.Items.Add(expand);
        menu.Items.Add(collapse);
        menu.Items.Add(new Separator());
        Add("Delete", "Del", _ctx.Actions.Delete);
        return menu;
    }
}
