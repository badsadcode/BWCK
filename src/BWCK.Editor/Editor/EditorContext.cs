using System.Numerics;
using System.Windows.Input;
using BWCK.Core.Model;
using BWCK.Editor.Tools;

namespace BWCK.Editor.Editor;

/// <summary>
/// Editor-wide state shared by tools, viewports and panels: the document, the active tool,
/// grid/snap settings and the status bar. One instance per main window.
/// </summary>
public sealed class EditorContext
{
    public EditorDocument Doc { get; }
    public EditorActions Actions { get; }
    public ToolBox Tools { get; }

    public static readonly float[] GridSizes = { 0.0625f, 0.125f, 0.25f, 0.5f, 1f, 2f, 4f, 8f, 16f, 32f };

    private float _gridSize = 0.5f;
    public float GridSize
    {
        get => _gridSize;
        set { _gridSize = value; Actions.GridSize = value; SettingsChanged?.Invoke(); }
    }

    private bool _snap = true;
    /// <summary>Grid snapping. Holding Ctrl while dragging temporarily inverts it.</summary>
    public bool SnapEnabled
    {
        get => _snap;
        set { _snap = value; SettingsChanged?.Invoke(); }
    }

    public float RotationSnapDegrees { get; set; } = 15f;

    /// <summary>Material used for new brushes and by "apply material".</summary>
    public string CurrentMaterial { get; set; } = MaterialDef.DefaultName;

    /// <summary>Node under the mouse in any viewport (for hover highlights).</summary>
    public SceneNode? Hovered { get; set; }

    public event Action? SettingsChanged;
    public event Action<string>? StatusMessage;
    public event Action? ToolChanged;
    /// <summary>Raised when something only visual changed (hover, tool preview) and viewports should redraw.</summary>
    public event Action? RedrawRequested;
    /// <summary>Asks the shell to show the inspector (e.g. right after placing a note, so you can type).</summary>
    public event Action? InspectorFocusRequested;
    public void RequestInspectorFocus() => InspectorFocusRequested?.Invoke();

    public EditorContext(EditorDocument doc)
    {
        Doc = doc;
        Actions = new EditorActions(doc) { GridSize = _gridSize };
        Tools = new ToolBox(this);
    }

    public void Status(string message) => StatusMessage?.Invoke(message);
    public void Redraw() => RedrawRequested?.Invoke();
    internal void RaiseToolChanged() => ToolChanged?.Invoke();

    public bool SnapActive => SnapEnabled ^ Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

    public float Snap(float v) => SnapActive ? MathUtil.Snap(v, GridSize) : v;
    public Vector3 Snap(Vector3 v) => SnapActive ? MathUtil.Snap(v, GridSize) : v;

    public void GridSmaller()
    {
        int i = Array.IndexOf(GridSizes, GridSize);
        if (i > 0) GridSize = GridSizes[i - 1];
        Status($"Grid {GridSize} m");
    }

    public void GridBigger()
    {
        int i = Array.IndexOf(GridSizes, GridSize);
        if (i >= 0 && i < GridSizes.Length - 1) GridSize = GridSizes[i + 1];
        Status($"Grid {GridSize} m");
    }
}
