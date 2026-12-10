using System.Numerics;
using BWCK.Core.Model;
using BWCK.Core.Serialization;
using BWCK.Core.Undo;

namespace BWCK.Editor.Editor;

/// <summary>What kind of change happened, so views can decide how much to refresh.</summary>
[Flags]
public enum ChangeKind
{
    None = 0,
    /// <summary>Node properties/geometry changed.</summary>
    Nodes = 1,
    /// <summary>Nodes added, removed, renamed or re-parented (outliner must rebuild).</summary>
    Structure = 2,
    /// <summary>Environment, materials, export or map settings.</summary>
    Settings = 4,
    /// <summary>A different document was loaded.</summary>
    Document = 8,
    All = Nodes | Structure | Settings | Document,
}

/// <summary>
/// The open map plus everything that belongs to it while editing: undo history, selection, file path,
/// project paths, entity definitions and the asset cache. This is the single source of truth every
/// panel, viewport and tool talks to.
/// </summary>
public sealed class EditorDocument
{
    public Scene Scene { get; private set; } = new();
    public string? FilePath { get; private set; }
    public ProjectPaths Paths { get; private set; } = ProjectPaths.FromMapFile(null);
    public UndoStack Undo { get; } = new();
    public SelectionSet Selection { get; } = new();
    public EntityDefinitions EntityDefs { get; private set; } = EntityDefinitions.CreateDefaults();
    public AssetCache Assets { get; }
    /// <summary>Cached pick data (world boxes/matrices); rebuilt after any <see cref="Changed"/>.</summary>
    public PickIndex Picks { get; }

    private int _savedVersion;

    /// <summary>Raised after any change; the argument says what changed.</summary>
    public event Action<ChangeKind>? Changed;

    public EditorDocument()
    {
        Assets = new AssetCache(this);
        Picks = new PickIndex(this);
        Undo.Changed += () => DirtyChanged?.Invoke();
    }

    public event Action? DirtyChanged;

    public bool IsDirty => Undo.Version != _savedVersion;

    public string DisplayName => (FilePath != null ? Path.GetFileName(FilePath) : "Untitled") + (IsDirty ? " •" : "");

    public void RaiseChanged(ChangeKind kind) => Changed?.Invoke(kind);

    // ------------------------------------------------------------------ document lifecycle

    public void New(Scene? scene = null)
    {
        SetScene(scene ?? CreateEmptyScene(), null);
    }

    public static Scene CreateEmptyScene()
    {
        var s = new Scene();
        // A floor to start from, so the first brush has something to sit on.
        var floor = new BrushNode
        {
            Name = "Floor",
            Position = new Vector3(0, -0.25f, 0),
            Brush = BWCK.Core.Geometry.BrushPrimitives.Box(new(-8, -0.25, -8), new(8, 0.25, 8), MaterialDef.DefaultName),
        };
        s.Root.AddChild(floor);
        s.Root.AddChild(new EntityNode { Name = "Player start", ClassName = "player_start", Position = new Vector3(0, 0, 4) });
        return s;
    }

    public void Load(string path)
    {
        var scene = SceneSerializer.Load(path);
        SetScene(scene, path);
    }

    public void Save(string path)
    {
        SceneSerializer.Save(Scene, path);
        if (Scene.Export.WriteBrief)
        {
            try { File.WriteAllText(Path.ChangeExtension(path, ".brief.md"), BWCK.Core.Blueprints.MapDescriber.Describe(Scene, path)); }
            catch (Exception ex) { LastWarning = $"Couldn't write the brief: {ex.Message}"; }
        }
        bool pathChanged = FilePath != path;
        FilePath = path;
        _savedVersion = Undo.Version;
        if (pathChanged) ReloadProject();
        DirtyChanged?.Invoke();
    }

    private void SetScene(Scene scene, string? path)
    {
        Scene = scene;
        FilePath = path;
        Undo.Clear();
        _savedVersion = Undo.Version;
        Selection.Clear();
        ReloadProject();
        Changed?.Invoke(ChangeKind.All);
        DirtyChanged?.Invoke();
    }

    /// <summary>Re-resolves the project root and entity definitions (after load/save-as).</summary>
    public void ReloadProject()
    {
        Paths = ProjectPaths.FromMapFile(FilePath);
        var defs = EntityDefinitions.CreateDefaults();
        var custom = Path.Combine(Paths.Root, EntityDefinitions.FileName);
        if (File.Exists(custom))
        {
            try { defs.MergeFrom(EntityDefinitions.Load(custom)); }
            catch (Exception ex) { LastWarning = $"Could not read {EntityDefinitions.FileName}: {ex.Message}"; }
        }
        EntityDefs = defs;
        Assets.Clear();
        ApplyEntityBounds();
    }

    public string? LastWarning { get; set; }

    /// <summary>Copies entity definition sizes onto entity nodes (used for picking/bounds).</summary>
    public void ApplyEntityBounds()
    {
        foreach (var e in Scene.AllNodes().OfType<EntityNode>())
        {
            var def = EntityDefs.Find(e.ClassName);
            if (def == null || def.IsBrushEntity) { e.DefinitionBounds = def?.IsBrushEntity == true ? new BWCK.Core.Geometry.Bounds(new Vector3(-0.1f), new Vector3(0.1f)) : null; continue; }
            var b = def.GetBounds();
            e.DefinitionBounds = new BWCK.Core.Geometry.Bounds(b.Min, b.Max);
        }
    }

    // ------------------------------------------------------------------ undoable editing

    /// <summary>
    /// Runs an edit as one undo step. The action receives a transaction: call tx.Modify(node) BEFORE changing a node,
    /// tx.Add / tx.Remove for structure, tx.ModifySceneSettings() before touching environment/materials.
    /// </summary>
    public void Execute(string name, Action<ChangeTransaction> edit, ChangeKind kind = ChangeKind.Nodes, bool mergeWithPrevious = false)
    {
        var tx = new ChangeTransaction(Scene, name);
        try
        {
            edit(tx);
        }
        catch
        {
            tx.Rollback();
            throw;
        }
        var change = tx.Commit();
        Undo.Push(change, mergeWithPrevious);
        if (kind.HasFlag(ChangeKind.Structure)) ApplyEntityBounds();
        Selection.Prune(Scene);
        Changed?.Invoke(kind);
    }

    /// <summary>
    /// Starts a long-running edit (drag, slider scrub). Call <see cref="InteractiveEdit.Update"/> as often as needed,
    /// then <see cref="InteractiveEdit.Commit"/> or <see cref="InteractiveEdit.Cancel"/>.
    /// </summary>
    public InteractiveEdit BeginInteractive(string name) => new(this, new ChangeTransaction(Scene, name));

    public void UndoStep()
    {
        if (!Undo.CanUndo) return;
        Undo.Undo(Scene);
        AfterHistoryJump();
    }

    public void RedoStep()
    {
        if (!Undo.CanRedo) return;
        Undo.Redo(Scene);
        AfterHistoryJump();
    }

    private void AfterHistoryJump()
    {
        ApplyEntityBounds();
        Selection.Prune(Scene);
        Changed?.Invoke(ChangeKind.Nodes | ChangeKind.Structure | ChangeKind.Settings);
    }

    public sealed class InteractiveEdit
    {
        private readonly EditorDocument _doc;
        public ChangeTransaction Transaction { get; }
        public bool IsFinished { get; private set; }

        internal InteractiveEdit(EditorDocument doc, ChangeTransaction tx) { _doc = doc; Transaction = tx; }

        /// <summary>Notify views that the edited nodes changed (no undo step yet).</summary>
        public void Update(ChangeKind kind = ChangeKind.Nodes)
        {
            foreach (var n in Transaction.Touched) n.MarkChanged();
            _doc.Changed?.Invoke(kind);
        }

        public void Commit(ChangeKind kind = ChangeKind.Nodes)
        {
            if (IsFinished) return;
            IsFinished = true;
            _doc.Undo.Push(Transaction.Commit());
            if (kind.HasFlag(ChangeKind.Structure)) _doc.ApplyEntityBounds();
            _doc.Selection.Prune(_doc.Scene);
            _doc.Changed?.Invoke(kind);
        }

        public void Cancel()
        {
            if (IsFinished) return;
            IsFinished = true;
            Transaction.Rollback();
            _doc.ApplyEntityBounds();
            _doc.Selection.Prune(_doc.Scene);
            _doc.Changed?.Invoke(ChangeKind.Nodes | ChangeKind.Structure);
        }
    }
}
