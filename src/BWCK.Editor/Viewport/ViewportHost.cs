using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BWCK.Core.Model;
using BWCK.Core.Physics;
using BWCK.Editor.Editor;
using BWCK.Editor.Tools;
using BWCK.Rendering;
using OpenTK.Wpf;
using Point = System.Windows.Point;

namespace BWCK.Editor.Viewport;

/// <summary>
/// One editor viewport: a GL surface (own context + renderer), camera navigation, tool input routing,
/// drag-and-drop target and the play-test mode.
/// </summary>
public sealed class ViewportHost : UserControl
{
    private readonly EditorContext _ctx;
    private readonly GLWpfControl _gl;
    private SceneRenderer? _renderer;
    private readonly OverlayBatch _overlay = new();
    private readonly Canvas _labels = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly List<Border> _labelPool = new();
    private readonly TextBlock _stats, _hud, _title;
    private readonly ComboBox _kindBox, _modeBox;
    private readonly Border _focusBorder, _header, _hudBorder;

    public Camera Camera { get; } = new();
    public RenderSettings Settings { get; } = new();

    public static ViewportHost? Active { get; private set; }

    /// <summary>Raised when the user asks to maximize/restore this viewport (double-click title).</summary>
    public event Action<ViewportHost>? MaximizeRequested;
    /// <summary>Files or palette items dropped onto the viewport. Args: data object, mouse ray, hit.</summary>
    public event Action<ViewportHost, IDataObject, BWCK.Core.Geometry.Ray, PickHit?>? DropReceived;
    public event Action<ViewportHost>? PlayStopped;

    // camera interaction state
    private enum CamAction { None, Fly, Pan, Orbit }
    private CamAction _camAction;
    private Point _lastMouse;
    private POINT _cursorLock;
    private Vector3 _orbitPivot;
    private float _flySpeed = 8f;
    private bool _toolCaptured;

    // play mode
    private IPreviewController? _play;
    public bool IsPlaying => _play != null;

    public ViewportHost(EditorContext ctx, ViewKind kind)
    {
        _ctx = ctx;
        Camera.Kind = kind;
        ResetCamera();
        Focusable = true;
        AllowDrop = true;
        Background = Brushes.Black;

        _gl = new GLWpfControl { Focusable = false };
        var grid = new Grid();
        grid.Children.Add(_gl);
        grid.Children.Add(_labels);

        // ---- header (view kind, mode, maximize)
        _title = new TextBlock { Foreground = Brushes.Gainsboro, Margin = new Thickness(6, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        _kindBox = SmallCombo(Enum.GetNames(typeof(ViewKind)), (int)kind);
        _kindBox.SelectionChanged += (_, _) => { SetKind((ViewKind)_kindBox.SelectedIndex); };
        _modeBox = SmallCombo(Enum.GetNames(typeof(ViewMode)), kind == ViewKind.Perspective ? 0 : 2);
        _modeBox.SelectionChanged += (_, _) => { Settings.Mode = (ViewMode)_modeBox.SelectedIndex; };
        Settings.Mode = kind == ViewKind.Perspective ? ViewMode.Lit : ViewMode.Wireframe;
        var maxBtn = new Button { Content = "⤢", ToolTip = "Maximize / restore (or double-click the header)", Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(2), Focusable = false };
        maxBtn.Click += (_, _) => MaximizeRequested?.Invoke(this);
        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal };
        headerPanel.Children.Add(_title);
        headerPanel.Children.Add(_kindBox);
        headerPanel.Children.Add(_modeBox);
        headerPanel.Children.Add(maxBtn);
        _header = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 20, 22, 26)), CornerRadius = new CornerRadius(0, 0, 6, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = headerPanel,
        };
        _header.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) MaximizeRequested?.Invoke(this); };
        grid.Children.Add(_header);

        _stats = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(200, 200, 200, 200)), FontSize = 11, Margin = new Thickness(6, 0, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
        };
        grid.Children.Add(_stats);

        _hud = new TextBlock { Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(12, 6, 12, 6) };
        _hudBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), CornerRadius = new CornerRadius(6), Child = _hud,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        grid.Children.Add(_hudBorder);

        _focusBorder = new Border { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromRgb(45, 47, 52)), IsHitTestVisible = false };
        grid.Children.Add(_focusBorder);
        Content = grid;
        UpdateTitle();

        Loaded += (_, _) =>
        {
            // We drive the frame loop ourselves. GLWpfControl 4.3.x only hooks CompositionTarget.Rendering from an
            // IsVisibleChanged handler registered inside Start(); started from Loaded the control is already
            // visible, that event never fires, and the viewport would only repaint on resize.
            CompositionTarget.Rendering -= OnCompositionRendering;
            CompositionTarget.Rendering += OnCompositionRendering;
            if (_renderer != null) return;
            _gl.Start(new GLWpfControlSettings { MajorVersion = 3, MinorVersion = 3, RenderContinuously = true });
            _renderer = new SceneRenderer(_ctx.Doc.Assets);
            _gl.Render += OnRender;
        };
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnCompositionRendering;

        // Anything that can change what any viewport shows asks all of them to repaint (see NeedsFrame).
        _ctx.Doc.Changed += _ => RequestRedrawAll();
        _ctx.Doc.Selection.Changed += RequestRedrawAll;
        _ctx.SettingsChanged += RequestRedrawAll;
        _ctx.ToolChanged += RequestRedrawAll;
        _ctx.RedrawRequested += RequestRedrawAll;
        PreviewMouseMove += (_, _) => RequestRedrawAll();
        PreviewMouseDown += (_, _) => RequestRedrawAll();
        PreviewMouseUp += (_, _) => RequestRedrawAll();
        PreviewMouseWheel += (_, _) => RequestRedrawAll();
        PreviewKeyDown += (_, _) => RequestRedrawAll();
        PreviewKeyUp += (_, _) => RequestRedrawAll();
        SizeChanged += (_, _) => RequestRedrawAll();

        _gl.MouseDown += OnMouseDown;
        _gl.MouseMove += OnMouseMove;
        _gl.MouseUp += OnMouseUp;
        _gl.MouseWheel += OnMouseWheel;
        _gl.MouseLeave += (_, _) => { if (_ctx.Hovered != null && !_toolCaptured) { _ctx.Hovered = null; } };
        GotKeyboardFocus += (_, _) => { Active = this; _focusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(230, 120, 40)); };
        LostKeyboardFocus += (_, _) => _focusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(45, 47, 52));
        DragOver += OnDragOver;
        Drop += OnDrop;
        Active ??= this;
    }

    private static ComboBox SmallCombo(string[] items, int selected)
    {
        var cb = new ComboBox { Margin = new Thickness(2), MinWidth = 90, Focusable = false, FontSize = 11, Padding = new Thickness(4, 1, 4, 1) };
        foreach (var i in items) cb.Items.Add(i);
        cb.SelectedIndex = selected;
        return cb;
    }

    private void SetKind(ViewKind kind)
    {
        var target = Camera.IsOrtho ? Camera.Position : Camera.Position + Camera.Forward * 10;
        Camera.Kind = kind;
        if (kind == ViewKind.Perspective)
        {
            Camera.Position = target - Camera.Forward * 15;
            if (_modeBox.SelectedIndex == 2) _modeBox.SelectedIndex = 0;
        }
        else
        {
            Camera.Position = target;
            _modeBox.SelectedIndex = 2;
        }
        UpdateTitle();
    }

    private void UpdateTitle() => _title.Text = Camera.Kind switch
    {
        ViewKind.Top => "Top (X/Z)",
        ViewKind.Front => "Front (X/Y)",
        ViewKind.Side => "Side (Z/Y)",
        _ => "3D",
    };

    public void ResetCamera()
    {
        switch (Camera.Kind)
        {
            case ViewKind.Perspective:
                Camera.Position = new Vector3(12, 8, 12); Camera.Yaw = 45; Camera.Pitch = -25; break;
            default:
                Camera.Position = Vector3.Zero; Camera.OrthoHalfHeight = 12; break;
        }
    }

    // =====================================================================================
    // Frame
    // =====================================================================================

    /// <summary>Once per WPF frame: ask the GL control to repaint (it calls <see cref="OnRender"/>). Skipped while
    /// collapsed, e.g. when another viewport is maximized.</summary>
    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_renderer == null || !IsVisible) return;
        if (!NeedsFrame()) return;
        _gl.InvalidateVisual();
    }

    // ---- On-demand redraw: big levels are expensive to draw, so an idle viewport doesn't repaint 60 times a
    // second. It repaints when something it shows may have changed (document, selection, settings, tool, input,
    // camera, size, hover), continuously while playing / flying / orbiting / a tool drags, and once a second anyway
    // as a safety net for anything not covered here.

    private static int s_redrawVersion;
    /// <summary>Asks every viewport to repaint on the next frame.</summary>
    public static void RequestRedrawAll() => s_redrawVersion++;
    private int _renderedVersion = -1;
    private int _renderedKey;
    private DateTime _lastRendered;

    private bool NeedsFrame()
    {
        if (_play != null || _camAction != CamAction.None) return true;
        if (_ctx.Tools.Active.IsBusy) return true;
        if (_renderedVersion != s_redrawVersion || StateKey() != _renderedKey) return true;
        return (DateTime.UtcNow - _lastRendered).TotalSeconds > 1.0;
    }

    private int StateKey()
    {
        var h = new HashCode();
        h.Add(Camera.View); h.Add(Camera.IsOrtho); h.Add(Camera.OrthoHalfHeight);
        h.Add(_gl.ActualWidth); h.Add(_gl.ActualHeight);
        h.Add(Settings.Mode); h.Add(Settings.ShowGrid); h.Add(Settings.ShowHelpers); h.Add(Settings.ShowVolumes); h.Add(Settings.Shadows);
        h.Add(_ctx.Hovered); h.Add(_ctx.GridSize); h.Add(Active == this);
        return h.ToHashCode();
    }

    private DateTime _lastFrame = DateTime.UtcNow;
    private double _fpsAccum; private int _fpsFrames; private double _fps;
    /// <summary>CPU time of a frame (smoothed). Shown instead of fps: idle viewports don't repaint, so fps says little.</summary>
    private double _frameMs;

    private void OnRender(TimeSpan delta)
    {
        // Collapsed (another viewport is maximized) or not laid out yet: skip the frame entirely.
        if (_renderer == null || !IsVisible || _gl.ActualWidth < 2 || _gl.ActualHeight < 2) return;
        var now = DateTime.UtcNow;
        float dt = (float)Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.1);
        _lastFrame = now;
        _fpsAccum += dt; _fpsFrames++;
        if (_fpsAccum > 0.5) { _fps = _fpsFrames / _fpsAccum; _fpsAccum = 0; _fpsFrames = 0; }

        if (_play != null) UpdatePlay(dt);
        else
        {
            if (_camAction == CamAction.Fly) UpdateFly(dt);
            if (Active == this) _ctx.Tools.Active.Tick(this, dt);
        }

        Settings.GridSize = _ctx.GridSize;
        Settings.EntityDefs = _ctx.Doc.EntityDefs;
        Settings.Selection = _ctx.Doc.Selection.Nodes;
        Settings.SelectedFaces = _ctx.Doc.Selection.Faces;
        Settings.Hovered = _ctx.Hovered;
        Settings.GameView = _play != null;

        _renderedVersion = s_redrawVersion;
        _renderedKey = StateKey();
        _lastRendered = now;

        _overlay.Clear();
        if (_play == null) _ctx.Tools.Active.DrawOverlay(this, _overlay);
        else if (_play is DriveController dc) DrawCar(dc);

        int w = _gl.FrameBufferWidth, h = _gl.FrameBufferHeight;
        if (w <= 0 || h <= 0) return;
        var renderClock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            _renderer.Render(_ctx.Doc.Scene, Camera, w, h, Settings, _overlay);
            _frameMs = _frameMs * 0.8 + renderClock.Elapsed.TotalMilliseconds * 0.2;
        }
        catch (Exception ex)
        {
            _stats.Text = "Render error: " + ex.Message;
            return;
        }
        UpdateNoteLabels();
        // On-demand frames are rare enough to refresh the stats every time.
        _stats.Text = _play != null ? $"{_fps:0} fps" :
            Camera.IsOrtho ? $"zoom {Camera.OrthoHalfHeight * 2:0.#} m   grid {_ctx.GridSize} m   {_frameMs:0.0} ms"
                           : $"{_renderer.LastTriangles:N0} tris   {_renderer.LastDrawCalls} draws   {_frameMs:0.0} ms   fly {_flySpeed:0} m/s";
    }

    /// <summary>
    /// Text labels for notes, drawn as WPF elements over the GL image (text in GL would need a font atlas).
    /// Pooled so nothing is allocated per frame once the labels exist.
    /// </summary>
    private void UpdateNoteLabels()
    {
        int used = 0;
        if (_play == null && Settings.ShowHelpers)
        {
            var size = DipSize;
            foreach (var note in _ctx.Doc.Scene.AllNodes().OfType<NoteNode>())
            {
                if (!note.IsEffectivelyVisible) continue;
                var pin = note.PinBounds();
                var head = Vector3.Transform(new Vector3(0, pin.Max.Y, 0), note.WorldMatrix);
                var sp = WorldToScreen(head);
                if (sp == null || sp.Value.X < -200 || sp.Value.Y < -50 || sp.Value.X > size.X + 50 || sp.Value.Y > size.Y + 50) continue;
                if (!Camera.IsOrtho && Vector3.Distance(Camera.Position, head) > 150) continue;
                if (used == _labelPool.Count)
                {
                    var b = new Border
                    {
                        CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1, 5, 2), MaxWidth = 260,
                        Child = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.CharacterEllipsis },
                    };
                    _labelPool.Add(b);
                    _labels.Children.Add(b);
                }
                var label = _labelPool[used++];
                var c = note.KindColor;
                bool selected = _ctx.Doc.Selection.Contains(note);
                label.Background = new SolidColorBrush(Color.FromArgb((byte)(note.Done ? 110 : 200), 20, 22, 26));
                label.BorderBrush = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255)));
                label.BorderThickness = new Thickness(selected ? 2 : 1, 1, 1, 1);
                var tb = (TextBlock)label.Child;
                var first = note.Text.Split('\n', 2)[0].Trim();
                var body = note.Kind == NoteKind.Placeholder && note.Wants.Length > 0 ? "▶ " + note.Wants + (first.Length > 0 ? " — " + first : "") : first.Length > 0 ? first : note.Name;
                var text = (note.Author.Length > 0 ? note.Author + ": " : "") + body;
                if (tb.Text != text) tb.Text = text;
                tb.Foreground = note.Done ? Brushes.Gray : Brushes.White;
                tb.TextDecorations = note.Done ? TextDecorations.Strikethrough : null;
                label.Visibility = Visibility.Visible;
                Canvas.SetLeft(label, sp.Value.X + 8);
                Canvas.SetTop(label, sp.Value.Y - 10);
            }
        }
        for (int i = used; i < _labelPool.Count; i++) _labelPool[i].Visibility = Visibility.Collapsed;
    }

    // =====================================================================================
    // Mouse
    // =====================================================================================

    public Vector2 DipSize => new((float)Math.Max(1, _gl.ActualWidth), (float)Math.Max(1, _gl.ActualHeight));

    public BWCK.Core.Geometry.Ray RayAt(Point p) => Camera.ScreenRay((float)p.X, (float)p.Y, DipSize.X, DipSize.Y);

    public Vector2? WorldToScreen(Vector3 world) => Camera.WorldToScreen(world, DipSize.X, DipSize.Y);

    /// <summary>World units per device-independent pixel at a point.</summary>
    public float WorldPerPixel(Vector3 at) => Camera.WorldPerPixel(at, DipSize.Y);

    private ViewportMouse MakeMouse(MouseEventArgs e, MouseButton button = MouseButton.Left, int clicks = 1)
    {
        var p = e.GetPosition(_gl);
        return new ViewportMouse
        {
            Viewport = this, Position = new Vector2((float)p.X, (float)p.Y), Ray = RayAt(p),
            Button = button, Modifiers = Keyboard.Modifiers, ClickCount = clicks,
        };
    }

    /// <summary>Set when a viewport click happened with Alt held (orbit, vertex tool vertical move), so the
    /// main window can swallow the Alt key-up that would otherwise put keyboard focus on the menu bar.</summary>
    public static bool AltUsedWithMouse;

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        Keyboard.Focus(this);
        Active = this;
        if (_play != null) return;
        _lastMouse = e.GetPosition(_gl);
        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (alt) AltUsedWithMouse = true;

        if (!Camera.IsOrtho)
        {
            if (e.ChangedButton == MouseButton.Right) BeginCam(CamAction.Fly);
            else if (e.ChangedButton == MouseButton.Middle) BeginCam(CamAction.Pan);
            else if (e.ChangedButton == MouseButton.Left && alt && !_ctx.Tools.Active.IsBusy
                     && !_ctx.Tools.Active.WantsAltClick(MakeMouse(e, MouseButton.Left, e.ClickCount)))
            {
                var sb = _ctx.Doc.Selection.WorldBounds();
                _orbitPivot = !sb.IsEmpty ? sb.Center : Camera.Position + Camera.Forward * 10;
                BeginCam(CamAction.Orbit);
            }
        }
        else if (e.ChangedButton is MouseButton.Right or MouseButton.Middle) BeginCam(CamAction.Pan);

        if (_camAction == CamAction.None && e.ChangedButton == MouseButton.Left)
        {
            if (_ctx.Tools.Active.MouseDown(MakeMouse(e, MouseButton.Left, e.ClickCount)))
            {
                _toolCaptured = true;
                _gl.CaptureMouse();
            }
        }
        e.Handled = true;
    }

    private void BeginCam(CamAction action)
    {
        _camAction = action;
        _gl.CaptureMouse();
        if (action == CamAction.Fly)
        {
            GetCursorPos(out _cursorLock);
            _gl.Cursor = Cursors.None;
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_play != null) return;
        var p = e.GetPosition(_gl);
        var d = p - _lastMouse;
        _lastMouse = p;
        switch (_camAction)
        {
            case CamAction.Fly:
            {
                GetCursorPos(out var cur);
                int dx = cur.X - _cursorLock.X, dy = cur.Y - _cursorLock.Y;
                if (dx != 0 || dy != 0)
                {
                    Camera.Yaw -= dx * 0.2f;
                    Camera.Pitch = Math.Clamp(Camera.Pitch - dy * 0.2f, -89f, 89f);
                    SetCursorPos(_cursorLock.X, _cursorLock.Y);
                }
                return;
            }
            case CamAction.Pan:
            {
                float wpp = Camera.IsOrtho ? WorldPerPixel(Camera.Position) : WorldPerPixel(Camera.Position + Camera.Forward * 10);
                Camera.Position += (-Camera.Right * (float)d.X + Camera.Up * (float)d.Y) * wpp;
                return;
            }
            case CamAction.Orbit:
            {
                var offset = Camera.Position - _orbitPivot;
                float dist = offset.Length();
                Camera.Yaw -= (float)d.X * 0.3f;
                Camera.Pitch = Math.Clamp(Camera.Pitch - (float)d.Y * 0.3f, -89f, 89f);
                Camera.Position = _orbitPivot - Camera.Forward * dist;
                return;
            }
        }
        var m = MakeMouse(e);
        _ctx.Tools.Active.MouseMove(m);
        UpdateCursorReadout(m);
    }

    private void UpdateCursorReadout(ViewportMouse m)
    {
        if (!Camera.IsOrtho) return;
        var w = m.Ray.Origin;
        string coords = Camera.Kind switch
        {
            ViewKind.Top => $"X {w.X:0.##}  Z {w.Z:0.##}",
            ViewKind.Front => $"X {w.X:0.##}  Y {w.Y:0.##}",
            _ => $"Z {w.Z:0.##}  Y {w.Y:0.##}",
        };
        _ctx.Status(coords);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_play != null) return;
        if (_camAction != CamAction.None &&
            (e.ChangedButton == MouseButton.Right && _camAction is CamAction.Fly or CamAction.Pan ||
             e.ChangedButton == MouseButton.Middle && _camAction == CamAction.Pan ||
             e.ChangedButton == MouseButton.Left && _camAction == CamAction.Orbit))
        {
            _camAction = CamAction.None;
            _gl.Cursor = null;
            _gl.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton == MouseButton.Left && _toolCaptured)
        {
            _toolCaptured = false;
            _gl.ReleaseMouseCapture();
            _ctx.Tools.Active.MouseUp(MakeMouse(e));
        }
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_play != null) return;
        float steps = e.Delta / 120f;
        if (Camera.IsOrtho)
        {
            // Zoom toward the cursor.
            var p = e.GetPosition(_gl);
            var before = RayAt(p).Origin;
            Camera.OrthoHalfHeight = Math.Clamp(Camera.OrthoHalfHeight * MathF.Pow(0.85f, steps), 0.25f, 20000f);
            var after = RayAt(p).Origin;
            Camera.Position += before - after;
        }
        else if (_camAction == CamAction.Fly)
        {
            _flySpeed = Math.Clamp(_flySpeed * MathF.Pow(1.25f, steps), 0.5f, 500f);
            _ctx.Status($"Fly speed {_flySpeed:0.#} m/s");
        }
        else
        {
            // Dolly toward what's under the cursor.
            var ray = RayAt(e.GetPosition(_gl));
            var hit = Picking.Raycast(_ctx.Doc, ray, includeHelpers: false);
            float dist = hit?.Distance ?? 20f;
            Camera.Position += ray.Direction * MathF.Max(0.25f, dist * 0.18f) * steps;
        }
        e.Handled = true;
    }

    private void UpdateFly(float dt)
    {
        var move = Vector3.Zero;
        if (Keyboard.IsKeyDown(Key.W)) move += Camera.Forward;
        if (Keyboard.IsKeyDown(Key.S)) move -= Camera.Forward;
        if (Keyboard.IsKeyDown(Key.D)) move += Camera.Right;
        if (Keyboard.IsKeyDown(Key.A)) move -= Camera.Right;
        if (Keyboard.IsKeyDown(Key.E)) move += Vector3.UnitY;
        if (Keyboard.IsKeyDown(Key.Q)) move -= Vector3.UnitY;
        if (move == Vector3.Zero) return;
        float speed = _flySpeed * (Keyboard.IsKeyDown(Key.LeftShift) ? 3f : 1f);
        Camera.Position += Vector3.Normalize(move) * speed * dt;
    }

    /// <summary>True while the right mouse button is flying the camera (WASD belongs to the camera then).</summary>
    public bool IsFlying => _camAction == CamAction.Fly;

    public void FrameSelection()
    {
        var b = _ctx.Doc.Selection.WorldBounds();
        if (b.IsEmpty)
        {
            b = BWCK.Core.Geometry.Bounds.Empty;
            foreach (var n in _ctx.Doc.Scene.Root.Children) b.Encapsulate(n.HierarchyBounds());
        }
        if (b.IsEmpty) return;
        Camera.Frame(b);
    }

    /// <summary>Moves this (ortho) camera so the given world point is centered.</summary>
    public void CenterOn(Vector3 p)
    {
        if (Camera.IsOrtho) Camera.Position = p;
        else Camera.Position = p - Camera.Forward * Vector3.Distance(Camera.Position, p);
    }

    // =====================================================================================
    // Drag & drop
    // =====================================================================================

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DragFormats.Asset) || e.Data.GetDataPresent(DragFormats.EntityClass)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(_gl);
        var ray = RayAt(p);
        var hit = Picking.Raycast(_ctx.Doc, ray, includeHelpers: false);
        DropReceived?.Invoke(this, e.Data, ray, hit);
        e.Handled = true;
    }

    // =====================================================================================
    // Play mode
    // =====================================================================================

    public void StartPlay(PreviewMode mode)
    {
        if (Camera.IsOrtho) SetKind(ViewKind.Perspective);
        var doc = _ctx.Doc;
        var world = SceneCollision.Build(doc.Scene, m => doc.Assets.GetModelMesh(m));
        string className = mode == PreviewMode.Drive ? "vehicle_spawn" : "player_start";
        var spawn = doc.Scene.AllNodes().OfType<EntityNode>().FirstOrDefault(e => e.ClassName == className && e.IsEffectivelyVisible)
                    ?? (mode == PreviewMode.Drive ? doc.Scene.AllNodes().OfType<EntityNode>().FirstOrDefault(e => e.ClassName == "player_start") : null);
        Vector3 pos; float yaw;
        if (spawn != null && mode != PreviewMode.Fly)
        {
            var w = spawn.WorldMatrix;
            pos = w.Translation + new Vector3(0, 0.05f, 0);
            var fwd = Vector3.TransformNormal(-Vector3.UnitZ, w);
            yaw = MathF.Atan2(-fwd.X, -fwd.Z) * MathUtil.Rad2Deg;
        }
        else
        {
            pos = mode == PreviewMode.Fly ? Camera.Position : Camera.Position - new Vector3(0, 1.6f, 0);
            yaw = Camera.Yaw;
        }
        _play = mode switch
        {
            PreviewMode.Walk => new WalkController(world, pos, yaw),
            PreviewMode.Drive => new DriveController(world, pos, yaw),
            _ => new FlyController(pos, yaw, Camera.Pitch),
        };
        _savedCamera = (Camera.Position, Camera.Yaw, Camera.Pitch);
        _header.Visibility = Visibility.Collapsed;
        _hudBorder.Visibility = Visibility.Visible;
        Focus();
        Keyboard.Focus(this);
        GetCursorPos(out _cursorLock);
        _gl.Cursor = Cursors.None;
        _gl.CaptureMouse();
        if (world.TriangleCount == 0 && mode != PreviewMode.Fly) _ctx.Status("Nothing solid to stand on — add a floor brush or terrain!");
        else _ctx.Status($"{mode} preview — Esc to return to editing");
    }

    private (Vector3 Pos, float Yaw, float Pitch) _savedCamera;

    /// <summary>Stand-in car body for the drive preview (a game would use its own vehicle model).</summary>
    private void DrawCar(DriveController dc)
    {
        float h = dc.Heading * MathUtil.Deg2Rad;
        var up = dc.Up;
        var fwd0 = new Vector3(-MathF.Sin(h), 0, -MathF.Cos(h));
        var right = Vector3.Normalize(Vector3.Cross(fwd0, up));
        var fwd = Vector3.Cross(up, right);
        var p = dc.Position;
        var m = new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, -fwd.X, -fwd.Y, -fwd.Z, 0, p.X, p.Y, p.Z, 1);
        _overlay.SolidBox(new Vector3(-0.9f, -0.35f, -2.1f), new Vector3(0.9f, 0.35f, 2.1f), m, new Vector4(0.75f, 0.12f, 0.1f, 1));
        _overlay.SolidBox(new Vector3(-0.8f, 0.35f, -0.9f), new Vector3(0.8f, 0.95f, 1.2f), m, new Vector4(0.25f, 0.3f, 0.38f, 1));
        _overlay.Box(new Vector3(-0.9f, -0.35f, -2.1f), new Vector3(0.9f, 0.35f, 2.1f), m, new Vector4(0, 0, 0, 1));
    }

    public void StopPlay()
    {
        if (_play == null) return;
        _play = null;
        Camera.Position = _savedCamera.Pos; Camera.Yaw = _savedCamera.Yaw; Camera.Pitch = _savedCamera.Pitch;
        _header.Visibility = Visibility.Visible;
        _hudBorder.Visibility = Visibility.Collapsed;
        _gl.Cursor = null;
        _gl.ReleaseMouseCapture();
        PlayStopped?.Invoke(this);
    }

    private void UpdatePlay(float dt)
    {
        if (_play == null) return;
        if (Keyboard.IsKeyDown(Key.Escape) || !IsKeyboardFocusWithin) { StopPlay(); return; }
        GetCursorPos(out var cur);
        int dx = cur.X - _cursorLock.X, dy = cur.Y - _cursorLock.Y;
        if (dx != 0 || dy != 0) SetCursorPos(_cursorLock.X, _cursorLock.Y);
        var input = new ControlInput
        {
            Forward = (Keyboard.IsKeyDown(Key.W) || Keyboard.IsKeyDown(Key.Up) ? 1 : 0) - (Keyboard.IsKeyDown(Key.S) || Keyboard.IsKeyDown(Key.Down) ? 1 : 0),
            Right = (Keyboard.IsKeyDown(Key.D) || Keyboard.IsKeyDown(Key.Right) ? 1 : 0) - (Keyboard.IsKeyDown(Key.A) || Keyboard.IsKeyDown(Key.Left) ? 1 : 0),
            Up = (Keyboard.IsKeyDown(Key.Space) ? 1 : 0) - (Keyboard.IsKeyDown(Key.C) ? 1 : 0),
            Jump = Keyboard.IsKeyDown(Key.Space),
            Brake = Keyboard.IsKeyDown(Key.Space),
            Sprint = Keyboard.IsKeyDown(Key.LeftShift),
            MouseDX = dx, MouseDY = dy,
        };
        _play.Update(dt, input);
        Camera.Position = _play.EyePosition;
        Camera.Yaw = _play.Yaw;
        Camera.Pitch = _play.Pitch;
        _hud.Text = _play.Hud;
    }

    // =====================================================================================
    // Win32 cursor helpers (relative mouse look)
    // =====================================================================================

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
}

/// <summary>Custom drag-and-drop formats used between panels and viewports.</summary>
public static class DragFormats
{
    /// <summary>Absolute path of a project asset (string).</summary>
    public const string Asset = "BWCK.AssetPath";
    /// <summary>Entity class name (string).</summary>
    public const string EntityClass = "BWCK.EntityClass";
}
