using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BWCK.Editor.Controls;
using BWCK.Generator;
using BWCK.Generator.Bwck;

namespace BWCK.Editor.Panels;

/// <summary>
/// File ▸ Generate level…: the built-in generator's settings in a PropertyGrid, plus Generate / New seed.
/// Generating again from the same window replaces the level it made last time (one undo step each), so trying
/// seeds is one click. The window stays open (non-modal) so you can look at each result in the viewports.
/// </summary>
public sealed class GenerateLevelWindow : Window
{
    /// <summary>Remembered between openings.</summary>
    private static readonly GeneratorSettings LastSettings = new();

    private readonly GeneratorSettings _settings = LastSettings;
    private readonly Func<Level, GeneratorSettings, Guid?, Guid?> _insert;
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Button _generate, _newSeed;
    private readonly CheckBox _replace = new() { Content = "Replace the last generated level (untick: add another one next to it)", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    private readonly PropertyGrid _grid = new();
    private Guid? _lastGroup;
    private bool _busy;

    /// <param name="insert">Adds the level to the map (replacing the group with the given id when asked) and
    /// returns the new group's id. Runs on the UI thread.</param>
    public GenerateLevelWindow(Window owner, Func<Level, GeneratorSettings, Guid?, Guid?> insert)
    {
        _insert = insert;
        Title = "Generate level";
        Owner = owner;
        Width = 380; Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)owner.FindResource("BgBrush");
        Foreground = (Brush)owner.FindResource("TextBrush");

        _grid.SetTargets(new object[] { _settings }, (_, mutate, _) => { mutate(); _grid.RefreshValues(); });

        _generate = new Button { Content = Icons.Labeled(Icons.Get("gen-level", 16) != null ? "gen-level" : "bp-build", "Generate"), Padding = new Thickness(12, 4, 12, 4), IsDefault = true };
        _newSeed = new Button { Content = "🎲 New seed", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 0, 0, 0) };
        _generate.Click += async (_, _) => await Run();
        _newSeed.Click += async (_, _) =>
        {
            _settings.Seed = Random.Shared.Next(1, 100000);
            _grid.RefreshValues();
            await Run();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_generate);
        buttons.Children.Add(_newSeed);

        var bottom = new StackPanel { Margin = new Thickness(10) };
        bottom.Children.Add(new TextBlock
        {
            Text = "Dials at -1 use the preset's value. The level arrives as one group with a sub-group per room and corridor.",
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)owner.FindResource("DimTextBrush"),
        });
        bottom.Children.Add(_replace);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_status);

        var dock = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(_grid);
        Content = dock;
    }

    private async Task Run()
    {
        if (_busy) return;
        _busy = true;
        _generate.IsEnabled = _newSeed.IsEnabled = false;
        _status.Text = $"Generating {_settings.PresetName} #{_settings.Seed}…";
        var copy = Snapshot(_settings);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // The generator is pure CPU work (0.1–4 s): off the UI thread. Building nodes happens on the UI thread.
            var level = await Task.Run(() => LevelGenerator.Generate(copy));
            var id = _insert(level, copy, _replace.IsChecked == true ? _lastGroup : null);
            if (id != null) _lastGroup = id;
            _status.Text = $"{copy.PresetName} #{copy.Seed}: {level.Rooms.Count} rooms in {sw.ElapsedMilliseconds} ms. Ctrl+Z undoes it.";
        }
        catch (GenerationException ex) { _status.Text = $"No luck with this seed: {ex.Message}. Try another seed or looser settings."; }
        catch (Exception ex) { _status.Text = $"Generator error: {ex.Message}"; }
        finally
        {
            _busy = false;
            _generate.IsEnabled = _newSeed.IsEnabled = true;
        }
    }

    private static GeneratorSettings Snapshot(GeneratorSettings s)
    {
        var c = new GeneratorSettings();
        foreach (var p in typeof(GeneratorSettings).GetProperties().Where(p => p.CanRead && p.CanWrite)) p.SetValue(c, p.GetValue(s));
        c.Extra = new Dictionary<string, object>(s.Extra);
        return c;
    }
}
