using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BWCK.Core.Model;
using BWCK.Editor.Controls;
using BWCK.Editor.Editor;
using BWCK.Editor.Viewport;

namespace BWCK.Editor.Panels;

/// <summary>
/// Every note / placeholder in the map: the shared to-do list between level designers (human or AI).
/// Click to select, double-click to fly there.
/// </summary>
public sealed class NotesPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0) };
    private readonly CheckBox _showDone = new() { Content = "Show done", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { Margin = new Thickness(6, 2, 6, 4), Foreground = PropertyGrid.LabelBrush };
    private bool _pending, _syncing;

    public NotesPanel(EditorContext ctx)
    {
        _ctx = ctx;
        var bar = new DockPanel { Margin = new Thickness(4) };
        var add = new Button { Content = Icons.Labeled("note-note", "Note"), Padding = new Thickness(8, 1, 8, 1), ToolTip = "Note tool (O): click to place, drag for an area" };
        add.Click += (_, _) => { _ctx.Tools.Note.Options.Kind = NoteKind.Note; _ctx.Tools.SetActive(_ctx.Tools.Note); };
        var ph = new Button { Content = Icons.Labeled("note-placeholder", "Placeholder"), Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(3, 0, 0, 0), ToolTip = "\"Put something here\": position + facing + what you want" };
        ph.Click += (_, _) => { _ctx.Tools.Note.Options.Kind = NoteKind.Placeholder; _ctx.Tools.SetActive(_ctx.Tools.Note); };
        var done = new Button { Content = Icons.Labeled("note-done", "Done"), Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(3, 0, 0, 0), ToolTip = "Toggle done on the selected notes" };
        done.Click += (_, _) => ToggleDone();
        SetDock(add, Dock.Left); SetDock(ph, Dock.Left); SetDock(done, Dock.Left);
        bar.Children.Add(add); bar.Children.Add(ph); bar.Children.Add(done); bar.Children.Add(_showDone);
        SetDock(bar, Dock.Top); Children.Add(bar);
        SetDock(_count, Dock.Bottom); Children.Add(_count);
        Children.Add(_list);

        _showDone.Click += (_, _) => Rebuild();
        _list.SelectionChanged += (_, _) =>
        {
            if (_syncing || _list.SelectedItem is not ListBoxItem { Tag: NoteNode n }) return;
            _syncing = true;
            _ctx.Doc.Selection.Set(n);
            _syncing = false;
        };
        _list.MouseDoubleClick += (_, _) => (ViewportHost.Active)?.FrameSelection();
        _ctx.Doc.Changed += _ => Schedule();
        Rebuild();
    }

    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(() => { _pending = false; Rebuild(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ToggleDone()
    {
        var notes = _ctx.Doc.Selection.Nodes.OfType<NoteNode>().ToList();
        if (notes.Count == 0) { _ctx.Status("Select notes first"); return; }
        bool value = !notes.All(n => n.Done);
        _ctx.Doc.Execute(value ? "Mark done" : "Reopen", tx => { foreach (var n in notes) { tx.Modify(n); n.Done = value; } }, ChangeKind.Nodes | ChangeKind.Structure);
    }

    public void Rebuild()
    {
        if (_syncing) return;
        var all = _ctx.Doc.Scene.AllNodes().OfType<NoteNode>().ToList();
        var shown = all.Where(n => _showDone.IsChecked == true || !n.Done)
            .OrderBy(n => n.Done).ThenBy(n => n.Kind == NoteKind.Issue ? 0 : n.Kind == NoteKind.Todo ? 1 : n.Kind == NoteKind.Placeholder ? 2 : 3).ToList();
        _syncing = true;
        _list.Items.Clear();
        foreach (var n in shown)
        {
            var c = n.KindColor;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255)));
            var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 2), Opacity = n.Done ? 0.5 : 1 };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            // Kind icon (note-note, note-todo, ... note-done); the coloured dot is the fallback.
            var icon = Icons.Image(n.Done ? "note-done" : "note-" + n.Kind.ToString().ToLowerInvariant(), 16);
            if (icon != null) { icon.Margin = new Thickness(0, 0, 4, 0); icon.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(icon); }
            else head.Children.Add(new Border { Width = 8, Height = 8, Background = brush, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = n.Kind.ToString().ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.Bold, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
            if (n.Wants.Length > 0) head.Children.Add(new TextBlock { Text = "  ▶ " + n.Wants, FontWeight = FontWeights.SemiBold });
            if (n.Author.Length > 0) head.Children.Add(new TextBlock { Text = "  · " + n.Author, Foreground = PropertyGrid.LabelBrush });
            if (n.Done) head.Children.Add(new TextBlock { Text = "  ✓", Foreground = Brushes.LightGreen });
            sp.Children.Add(head);
            var text = n.Text.Trim();
            sp.Children.Add(new TextBlock { Text = text.Length > 0 ? text : $"({n.Name})", TextWrapping = TextWrapping.Wrap, MaxHeight = 48, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(20, 1, 0, 0) });
            var item = new ListBoxItem { Content = sp, Tag = n, ToolTip = text.Length > 0 ? text : null };
            _list.Items.Add(item);
            if (_ctx.Doc.Selection.Contains(n)) _list.SelectedItem = item;
        }
        _syncing = false;
        int open = all.Count(n => !n.Done);
        _count.Text = $"{open} open · {all.Count - open} done";
    }
}
