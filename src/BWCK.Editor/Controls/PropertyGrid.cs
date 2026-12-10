using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BWCK.Core.Model;

namespace BWCK.Editor.Controls;

/// <summary>
/// Callback used by the grid to apply a change. <c>mutate</c> performs the assignment; the host wraps it in an
/// undo transaction. <c>merge</c> = true for continuous edits (scrubbing, color sliders).
/// </summary>
public delegate void PropertyCommit(string propertyName, Action mutate, bool merge);

/// <summary>
/// Reflection-based inspector. Shows public read/write properties of the targets grouped by [Category],
/// honouring [DisplayName], [Description], [Browsable(false)] and BWCK hint attributes
/// ([Range], [MaterialName], [EntityClass], [AssetPath]). Multiple targets of the same type are edited together.
/// </summary>
public class PropertyGrid : UserControl
{
    private readonly StackPanel _panel = new();
    private IReadOnlyList<object> _targets = Array.Empty<object>();
    private PropertyCommit? _commit;
    private readonly List<Action> _refreshers = new();

    public Func<IEnumerable<string>>? MaterialNames { get; set; }
    public Func<IEnumerable<string>>? EntityClasses { get; set; }
    /// <summary>Opens a file dialog for an asset property; returns the stored (relative) path or null.</summary>
    public Func<string, string?>? BrowseAsset { get; set; }

    /// <summary>Optional extra UI appended after the properties (custom property tables etc.).</summary>
    public Func<IReadOnlyList<object>, UIElement?>? ExtraContent { get; set; }

    public static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0xBB, 0xC2));
    private static readonly Brush HeaderBrush = new SolidColorBrush(Color.FromRgb(0x35, 0x37, 0x3D));

    public PropertyGrid()
    {
        Content = new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public IReadOnlyList<object> Targets => _targets;

    public void SetTargets(IReadOnlyList<object> targets, PropertyCommit? commit)
    {
        _targets = targets;
        _commit = commit;
        Rebuild();
    }

    public void Clear() => SetTargets(Array.Empty<object>(), null);

    /// <summary>Re-reads values without rebuilding (after undo, drags...).</summary>
    public void RefreshValues()
    {
        foreach (var r in _refreshers) r();
    }

    public void Rebuild()
    {
        _panel.Children.Clear();
        _refreshers.Clear();
        if (_targets.Count == 0) return;
        var type = _targets[0].GetType();
        if (_targets.Any(t => t.GetType() != type))
        {
            // Mixed selection: only show properties declared on a common base type.
            type = CommonBase(_targets.Select(t => t.GetType()));
        }

        var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
            .Where(p => p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false)
            .Where(p => IsSupported(p.PropertyType))
            .ToList();

        // Keep declaration order inside categories, but put base-class "General"/"Transform" first.
        var groups = props.GroupBy(p => p.GetCustomAttribute<CategoryAttribute>()?.Category ?? "Misc")
            .OrderBy(g => g.Key switch { "General" => 0, "Transform" => 1, _ => 2 });

        foreach (var g in groups)
        {
            var body = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var p in g) body.Children.Add(BuildRow(p));
            _panel.Children.Add(Section(g.Key, body));
        }
        var extra = ExtraContent?.Invoke(_targets);
        if (extra != null) _panel.Children.Add(extra);
    }

    public static Expander Section(string title, UIElement body) => new()
    {
        Header = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
        IsExpanded = true,
        Content = body,
        Background = HeaderBrush,
        Margin = new Thickness(0, 0, 0, 1),
        Padding = new Thickness(2),
    };

    private static Type CommonBase(IEnumerable<Type> types)
    {
        var list = types.ToList();
        var t = list[0];
        while (t != null && !list.All(x => t.IsAssignableFrom(x))) t = t.BaseType!;
        return t ?? typeof(object);
    }

    private static bool IsSupported(Type t) =>
        t == typeof(string) || t == typeof(bool) || t == typeof(int) || t == typeof(float) || t == typeof(double) ||
        t.IsEnum || t == typeof(Vector3) || t == typeof(ColorRgb);

    // ======================================================================= rows

    private UIElement BuildRow(PropertyInfo p)
    {
        string label = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? SplitCamel(p.Name);
        string? desc = p.GetCustomAttribute<DescriptionAttribute>()?.Description;
        var range = p.GetCustomAttribute<BWCK.Core.Model.RangeAttribute>();

        object? Get() => CommonValue(p);
        void Set(object? v, bool merge)
        {
            if (_commit == null) { foreach (var t in _targets) p.SetValue(t, v); return; }
            _commit(p.Name, () => { foreach (var t in _targets) p.SetValue(t, v); }, merge);
        }

        FrameworkElement editor;
        var t = p.PropertyType;
        if (t == typeof(bool)) editor = BoolEditor(Get, v => Set(v, false));
        else if (t.IsEnum) editor = EnumEditor(t, Get, v => Set(v, false));
        else if (t == typeof(Vector3)) editor = Vector3Editor(Get, (v, m) => Set(v, m));
        else if (t == typeof(ColorRgb)) editor = ColorEditor(Get, (v, m) => Set(v, m));
        else if (t == typeof(string))
        {
            if (p.GetCustomAttribute<MaterialNameAttribute>() != null) editor = ChoiceEditor(() => MaterialNames?.Invoke() ?? Array.Empty<string>(), Get, v => Set(v, false));
            else if (p.GetCustomAttribute<EntityClassAttribute>() != null) editor = ChoiceEditor(() => EntityClasses?.Invoke() ?? Array.Empty<string>(), Get, v => Set(v, false));
            else if (p.GetCustomAttribute<AssetPathAttribute>() is { } ap) editor = AssetEditor(ap.Filter, Get, v => Set(v, false));
            else editor = TextEditor(Get, v => Set(v, false), p.GetCustomAttribute<MultilineAttribute>() != null);
        }
        else editor = NumberEditor(t, Get, (v, m) => Set(v, m), range);

        var labelBlock = new TextBlock { Text = label, Foreground = LabelBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 4, 0) };
        if (desc != null) labelBlock.ToolTip = desc;
        if (t == typeof(int) || t == typeof(float) || t == typeof(double)) MakeScrubbable(labelBlock, t, Get, (v, m) => Set(v, m), range);

        var row = new Grid { Margin = new Thickness(0, 1, 2, 1), MinHeight = 22 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star) });
        row.Children.Add(labelBlock);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }

    private object? CommonValue(PropertyInfo p)
    {
        object? first = null;
        bool firstSet = false;
        foreach (var t in _targets)
        {
            var v = p.GetValue(t);
            if (!firstSet) { first = v; firstSet = true; }
            else if (!Equals(first, v)) return Mixed.Value;
        }
        return first;
    }

    /// <summary>Marker for "targets disagree".</summary>
    public sealed class Mixed { public static readonly Mixed Value = new(); private Mixed() { } }

    // ======================================================================= editors

    public FrameworkElement BoolEditor(Func<object?> get, Action<bool> set)
    {
        var cb = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        bool updating = false;
        void Refresh() { updating = true; var v = get(); cb.IsChecked = v is Mixed ? null : (bool?)v; updating = false; }
        Refresh();
        _refreshers.Add(Refresh);
        cb.Click += (_, _) => { if (!updating) set(cb.IsChecked == true); };
        return cb;
    }

    public FrameworkElement EnumEditor(Type enumType, Func<object?> get, Action<object> set)
    {
        var combo = new ComboBox();
        foreach (var v in Enum.GetValues(enumType)) combo.Items.Add(v);
        bool updating = false;
        void Refresh() { updating = true; var v = get(); combo.SelectedItem = v is Mixed ? null : v; updating = false; }
        Refresh();
        _refreshers.Add(Refresh);
        combo.SelectionChanged += (_, _) => { if (!updating && combo.SelectedItem != null) set(combo.SelectedItem); };
        return combo;
    }

    public FrameworkElement TextEditor(Func<object?> get, Action<string> set, bool multiline = false)
    {
        var tb = multiline
            ? new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, ToolTip = "Enter = new line · Ctrl+Enter or click away to apply" }
            : new TextBox();
        void Refresh() { if (!tb.IsKeyboardFocused) { var v = get(); tb.Text = v is Mixed ? "" : v as string ?? ""; } }
        Refresh();
        _refreshers.Add(Refresh);
        void Commit() { var v = get(); if (v is Mixed && tb.Text == "") return; if (!Equals(v, tb.Text)) set(tb.Text); }
        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (!multiline || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { tb.Text = get() as string ?? ""; }
        };
        tb.LostKeyboardFocus += (_, _) => Commit();
        return tb;
    }

    public FrameworkElement ChoiceEditor(Func<IEnumerable<string>> items, Func<object?> get, Action<string> set)
    {
        var combo = new ComboBox { IsEditable = true, IsTextSearchEnabled = true };
        bool updating = false;
        void Fill()
        {
            updating = true;
            var current = get();
            combo.Items.Clear();
            foreach (var i in items()) combo.Items.Add(i);
            combo.Text = current is Mixed ? "" : current as string ?? "";
            updating = false;
        }
        Fill();
        _refreshers.Add(Fill);
        combo.DropDownOpened += (_, _) => { var text = combo.Text; updating = true; combo.Items.Clear(); foreach (var i in items()) combo.Items.Add(i); combo.Text = text; updating = false; };
        combo.SelectionChanged += (_, _) => { if (!updating && combo.SelectedItem is string s) set(s); };
        combo.KeyDown += (_, e) => { if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(combo.Text)) set(combo.Text); };
        combo.LostKeyboardFocus += (_, _) => { if (!updating && !combo.IsKeyboardFocusWithin && !string.IsNullOrWhiteSpace(combo.Text) && !Equals(get(), combo.Text)) set(combo.Text); };
        return combo;
    }

    public FrameworkElement AssetEditor(string filter, Func<object?> get, Action<string> set)
    {
        var dock = new DockPanel();
        var btn = new Button { Content = "…", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(2, 0, 0, 0), ToolTip = "Browse" };
        DockPanel.SetDock(btn, Dock.Right);
        dock.Children.Add(btn);
        var tb = (TextBox)TextEditor(get, set);
        dock.Children.Add(tb);
        btn.Click += (_, _) =>
        {
            var path = BrowseAsset?.Invoke(filter);
            if (path != null) set(path);
        };
        return dock;
    }

    public FrameworkElement NumberEditor(Type t, Func<object?> get, Action<object, bool> set, BWCK.Core.Model.RangeAttribute? range)
    {
        var tb = new TextBox();
        void Refresh() { if (!tb.IsKeyboardFocused) tb.Text = Format(get()); }
        Refresh();
        _refreshers.Add(Refresh);
        void Commit()
        {
            if (!TryEvaluate(tb.Text, out var d)) { tb.Text = Format(get()); return; }
            if (range != null) d = Math.Clamp(d, range.Min, range.Max);
            var v = Convert(t, d);
            if (!Equals(get(), v)) set(v, false);
            tb.Text = Format(get());
        }
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key is Key.Up or Key.Down && get() is not Mixed)
            {
                double step = t == typeof(int) ? 1 : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 0.1;
                double cur = System.Convert.ToDouble(get(), CultureInfo.InvariantCulture) + (e.Key == Key.Up ? step : -step);
                if (range != null) cur = Math.Clamp(cur, range.Min, range.Max);
                set(Convert(t, cur), true);
                tb.Text = Format(get());
                e.Handled = true;
            }
        };
        tb.LostKeyboardFocus += (_, _) => Commit();
        return tb;
    }

    public FrameworkElement Vector3Editor(Func<object?> get, Action<Vector3, bool> set)
    {
        var grid = new Grid();
        var colors = new[] { Color.FromRgb(230, 80, 80), Color.FromRgb(110, 200, 90), Color.FromRgb(90, 140, 255) };
        for (int i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            object? GetC() { var v = get(); return v is Vector3 vec ? (axis == 0 ? vec.X : axis == 1 ? vec.Y : vec.Z) : Mixed.Value; }
            void SetC(object c, bool merge)
            {
                // Apply only the edited component to every target (keeps other components per-target).
                float f = (float)System.Convert.ToDouble(c, CultureInfo.InvariantCulture);
                var v = get() is Vector3 cur ? cur : Vector3.Zero;
                if (axis == 0) v.X = f; else if (axis == 1) v.Y = f; else v.Z = f;
                set(v, merge);
            }
            var lbl = new TextBlock { Text = "XYZ"[i].ToString(), Foreground = new SolidColorBrush(colors[i]), Margin = new Thickness(i == 0 ? 0 : 4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold };
            MakeScrubbable(lbl, typeof(float), GetC, SetC, null);
            var box = NumberEditor(typeof(float), GetC, SetC, null);
            Grid.SetColumn(lbl, i * 2);
            Grid.SetColumn(box, i * 2 + 1);
            grid.Children.Add(lbl);
            grid.Children.Add(box);
        }
        return grid;
    }

    public FrameworkElement ColorEditor(Func<object?> get, Action<ColorRgb, bool> set)
    {
        var dock = new DockPanel();
        var swatch = new Button { Width = 34, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(0), ToolTip = "Pick color" };
        DockPanel.SetDock(swatch, Dock.Left);
        var hex = new TextBox();
        dock.Children.Add(swatch);
        dock.Children.Add(hex);
        void Refresh()
        {
            var v = get();
            if (v is ColorRgb c)
            {
                swatch.Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255)));
                if (!hex.IsKeyboardFocused) hex.Text = c.ToHex();
            }
            else { swatch.Background = Brushes.Transparent; if (!hex.IsKeyboardFocused) hex.Text = ""; }
        }
        Refresh();
        _refreshers.Add(Refresh);
        void CommitHex() { if (ColorRgb.TryParse(hex.Text, out var c) && !Equals(get(), c)) set(c, false); Refresh(); }
        hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitHex(); e.Handled = true; } };
        hex.LostKeyboardFocus += (_, _) => CommitHex();
        swatch.Click += (_, _) =>
        {
            var start = get() is ColorRgb c ? c : ColorRgb.White;
            ColorPickerPopup.Show(swatch, start, (c, final) => { set(c, !final); Refresh(); });
        };
        return dock;
    }

    /// <summary>Drag horizontally on a label to change a number (Shift = fine, Ctrl = coarse).</summary>
    public static void MakeScrubbable(FrameworkElement label, Type t, Func<object?> get, Action<object, bool> set, BWCK.Core.Model.RangeAttribute? range)
    {
        label.Cursor = Cursors.SizeWE;
        double startValue = 0; Point start = default; bool dragging = false;
        label.MouseLeftButtonDown += (_, e) =>
        {
            var v = get();
            if (v is Mixed or null) return;
            startValue = System.Convert.ToDouble(v, CultureInfo.InvariantCulture);
            start = e.GetPosition(label);
            dragging = true;
            label.CaptureMouse();
            e.Handled = true;
        };
        label.MouseMove += (_, e) =>
        {
            if (!dragging) return;
            double dx = e.GetPosition(label).X - start.X;
            double step = t == typeof(int) ? 0.25 : range != null ? (range.Max - range.Min) / 400.0 : 0.02;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) step *= 0.1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) step *= 10;
            double v = startValue + dx * step;
            if (range != null) v = Math.Clamp(v, range.Min, range.Max);
            set(Convert(t, v), true);
        };
        label.MouseLeftButtonUp += (_, _) => { dragging = false; label.ReleaseMouseCapture(); };
    }

    // ======================================================================= helpers

    private static object Convert(Type t, double d) =>
        t == typeof(int) ? (object)(int)Math.Round(d) : t == typeof(float) ? (object)(float)d : d; // casts to object: otherwise C# unifies the branches to double

    private static string Format(object? v) => v switch
    {
        Mixed => "",
        float f => f.ToString("0.####", CultureInfo.InvariantCulture),
        double d => d.ToString("0.####", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        _ => v?.ToString() ?? "",
    };

    /// <summary>Parses a number, also accepting simple arithmetic like "2*1.5" or "4/3" (handy for level metrics).</summary>
    public static bool TryEvaluate(string text, out double value)
    {
        text = text.Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        try
        {
            var r = new System.Data.DataTable().Compute(text, null);
            value = System.Convert.ToDouble(r, CultureInfo.InvariantCulture);
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
        catch { value = 0; return false; }
    }

    public static string SplitCamel(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
            sb.Append(i == 0 ? s[i] : char.ToLowerInvariant(s[i]));
        }
        return sb.ToString();
    }
}

/// <summary>Small popup with RGB sliders, hex field and a palette.</summary>
public static class ColorPickerPopup
{
    private static readonly string[] Palette =
    {
        "#ffffff", "#c8c8c8", "#8c8c88", "#505050", "#202020", "#fff1d6", "#ffd9a0", "#ffb060", "#ff7040", "#d93a2a",
        "#8a4b3a", "#8b6a43", "#d9c27a", "#4f7a35", "#2f8f4f", "#3b7dd8", "#a0c8ff", "#5a50c8", "#c050ff", "#ff60c0",
    };

    /// <param name="changed">(color, isFinal) — isFinal is true when the popup closes.</param>
    public static void Show(FrameworkElement anchor, ColorRgb start, Action<ColorRgb, bool> changed)
    {
        var current = start;
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        var root = new StackPanel { Margin = new Thickness(8) };
        var preview = new Border { Height = 28, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        root.Children.Add(preview);
        var sliders = new Slider[3];
        bool updating = false;
        var hex = new TextBox { Margin = new Thickness(0, 4, 0, 4) };

        void UpdateUi()
        {
            updating = true;
            preview.Background = new SolidColorBrush(Color.FromRgb((byte)(current.R * 255), (byte)(current.G * 255), (byte)(current.B * 255)));
            sliders[0].Value = current.R * 255; sliders[1].Value = current.G * 255; sliders[2].Value = current.B * 255;
            if (!hex.IsKeyboardFocused) hex.Text = current.ToHex();
            updating = false;
        }

        string[] names = { "R", "G", "B" };
        for (int i = 0; i < 3; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var lbl = new TextBlock { Text = names[i], Width = 14 };
            DockPanel.SetDock(lbl, Dock.Left);
            row.Children.Add(lbl);
            var s = new Slider { Minimum = 0, Maximum = 255, Width = 200, SmallChange = 1, LargeChange = 16 };
            s.ValueChanged += (_, _) =>
            {
                if (updating) return;
                current = new ColorRgb((float)sliders[0].Value / 255f, (float)sliders[1].Value / 255f, (float)sliders[2].Value / 255f);
                UpdateUi();
                changed(current, false);
            };
            sliders[i] = s;
            row.Children.Add(s);
            root.Children.Add(row);
        }
        hex.KeyDown += (_, e) => { if (e.Key == Key.Enter && ColorRgb.TryParse(hex.Text, out var c)) { current = c; UpdateUi(); changed(current, false); } };
        root.Children.Add(hex);
        var wrap = new WrapPanel { Width = 220 };
        foreach (var p in Palette)
        {
            var c = ColorRgb.Parse(p);
            var b = new Button { Width = 20, Height = 20, Margin = new Thickness(1), Padding = new Thickness(0), Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))), ToolTip = p };
            b.Click += (_, _) => { current = c; UpdateUi(); changed(current, false); };
            wrap.Children.Add(b);
        }
        root.Children.Add(wrap);
        popup.Child = new Border { Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)), BorderBrush = Brushes.DimGray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = root };
        popup.Closed += (_, _) => changed(current, true);
        UpdateUi();
        popup.IsOpen = true;
    }
}
