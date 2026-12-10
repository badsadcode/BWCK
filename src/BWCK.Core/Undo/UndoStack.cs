using System.Reflection;
using System.Text.Json.Serialization;
using BWCK.Core.Model;
using BWCK.Core.Serialization;

namespace BWCK.Core.Undo;

/// <summary>
/// One undoable step. Instead of hand-writing an inverse for every operation, a change records JSON snapshots
/// of every node it touches (before and after). Undo/redo just restores snapshots. This keeps every tool
/// trivially undoable: open a transaction, call <see cref="ChangeTransaction.Modify"/> before mutating, commit.
/// </summary>
public sealed class Change
{
    internal sealed class NodeRecord
    {
        public Guid Id;
        public Guid ParentId;           // parent after (or before, for removals)
        public int Index;
        public string? Before;          // shallow JSON before (null = node was created)
        public string? After;           // shallow JSON after  (null = node was deleted)
        public string? BeforeSubtree;   // full JSON for deleted nodes
        public string? AfterSubtree;    // full JSON for created nodes
        public Guid BeforeParentId;
        public int BeforeIndex;
    }

    public string Name { get; }
    internal List<NodeRecord> Records { get; } = new();
    internal string? SceneBefore, SceneAfter; // environment/materials/export/properties snapshot

    public Change(string name) { Name = name; }

    public bool IsEmpty => Records.Count == 0 && SceneBefore == null;

    /// <summary>How many version steps this change represents (more than one after merging).</summary>
    internal int VersionSpan { get; set; } = 1;
}

public sealed class UndoStack
{
    private readonly List<Change> _undo = new();
    private readonly List<Change> _redo = new();
    public int Limit { get; set; } = 200;

    public event Action? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Count > 0 ? _undo[^1].Name : null;
    public string? RedoName => _redo.Count > 0 ? _redo[^1].Name : null;

    /// <summary>Number of committed steps since the last save marker (for the "unsaved" asterisk).</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Pushes a change. With <paramref name="mergeWithPrevious"/>, a change that touches exactly the same nodes
    /// as the previous one (and has the same name) is folded into it — used for slider scrubbing and typing.
    /// </summary>
    public void Push(Change change, bool mergeWithPrevious = false)
    {
        if (change.IsEmpty) return;
        if (mergeWithPrevious && _undo.Count > 0 && _redo.Count == 0 && TryMerge(_undo[^1], change))
        {
            _undo[^1].VersionSpan++;
            Version++;
            Changed?.Invoke();
            return;
        }
        _undo.Add(change);
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
        Version++;
        Changed?.Invoke();
    }

    private static bool TryMerge(Change prev, Change next)
    {
        if (prev.Name != next.Name || prev.Records.Count != next.Records.Count) return false;
        if ((prev.SceneBefore == null) != (next.SceneBefore == null)) return false;
        for (int i = 0; i < prev.Records.Count; i++)
        {
            var a = prev.Records[i]; var b = next.Records[i];
            if (a.Id != b.Id || a.Before == null || a.After == null || b.Before == null || b.After == null) return false;
            if (a.ParentId != b.ParentId || a.Index != b.Index) return false;
        }
        for (int i = 0; i < prev.Records.Count; i++) prev.Records[i].After = next.Records[i].After;
        if (next.SceneAfter != null) prev.SceneAfter = next.SceneAfter;
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    /// <summary>Returns the nodes affected so the caller can refresh selection/views.</summary>
    public IReadOnlyList<SceneNode> Undo(Scene scene)
    {
        if (_undo.Count == 0) return Array.Empty<SceneNode>();
        var c = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        var affected = Apply(scene, c, undo: true);
        _redo.Add(c);
        Version -= c.VersionSpan;
        Changed?.Invoke();
        return affected;
    }

    public IReadOnlyList<SceneNode> Redo(Scene scene)
    {
        if (_redo.Count == 0) return Array.Empty<SceneNode>();
        var c = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        var affected = Apply(scene, c, undo: false);
        _undo.Add(c);
        Version += c.VersionSpan;
        Changed?.Invoke();
        return affected;
    }

    private static IReadOnlyList<SceneNode> Apply(Scene scene, Change c, bool undo)
    {
        var affected = new List<SceneNode>();
        var records = undo ? Enumerable.Reverse(c.Records) : c.Records;
        foreach (var r in records)
        {
            var targetState = undo ? r.Before : r.After;
            var existing = scene.FindNode(r.Id);
            if (targetState == null)
            {
                // Node must not exist in the target state.
                existing?.RemoveFromParent();
                continue;
            }
            if (existing == null)
            {
                // Re-create the node (with its subtree).
                var subtree = undo ? r.BeforeSubtree : r.AfterSubtree;
                var node = SceneSerializer.DeserializeNode(subtree ?? targetState);
                var parent = scene.FindNode(undo ? r.BeforeParentId : r.ParentId) ?? scene.Root;
                parent.AddChild(node, undo ? r.BeforeIndex : r.Index);
                foreach (var n in node.SelfAndDescendants()) n.MarkChanged();
                affected.Add(node);
            }
            else
            {
                var snapshot = SceneSerializer.DeserializeNode(targetState);
                NodeState.CopyState(snapshot, existing);
                // Restore hierarchy position too (reparent operations).
                var parentId = undo ? r.BeforeParentId : r.ParentId;
                var index = undo ? r.BeforeIndex : r.Index;
                if (existing.Parent?.Id != parentId || existing.Parent?.Children.IndexOf(existing) != index)
                {
                    var parent = scene.FindNode(parentId) ?? scene.Root;
                    if (parent != existing && !parent.IsDescendantOf(existing)) parent.AddChild(existing, index);
                }
                existing.MarkChanged();
                affected.Add(existing);
            }
        }

        var sceneState = undo ? c.SceneBefore : c.SceneAfter;
        if (sceneState != null) SceneSettingsState.Restore(scene, sceneState);
        return affected;
    }
}

/// <summary>Copies serializable state between two nodes of the same type (children/identity untouched).</summary>
public static class NodeState
{
    public static void CopyState(SceneNode from, SceneNode to)
    {
        if (from.GetType() != to.GetType()) throw new InvalidOperationException("Node type mismatch");
        foreach (var p in from.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite) continue;
            if (p.Name is nameof(SceneNode.Children) or nameof(SceneNode.Parent) or nameof(SceneNode.Id)) continue;
            if (p.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;
            p.SetValue(to, p.GetValue(from));
        }
    }
}

/// <summary>Snapshot of the non-node parts of a scene.</summary>
internal static class SceneSettingsState
{
    private sealed class State
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public EnvironmentSettings Environment { get; set; } = new();
        public ExportSettings Export { get; set; } = new();
        public List<MaterialDef> Materials { get; set; } = new();
        public Dictionary<string, string> Properties { get; set; } = new();
    }

    public static string Capture(Scene s) => SceneSerializer.SerializeObject(new State
    {
        Name = s.Name, Description = s.Description, Environment = s.Environment, Export = s.Export,
        Materials = s.Materials, Properties = s.Properties,
    });

    public static void Restore(Scene s, string json)
    {
        var st = SceneSerializer.DeserializeObject<State>(json);
        s.Name = st.Name;
        s.Description = st.Description;
        s.Environment = st.Environment;
        s.Export = st.Export;
        s.Materials = st.Materials;
        s.Properties = st.Properties;
    }
}

/// <summary>
/// Collects snapshots for one undo step. Usage:
/// <code>
/// var tx = new ChangeTransaction(scene, "Move");
/// tx.Modify(node); node.Position += delta;
/// undoStack.Push(tx.Commit());
/// </code>
/// </summary>
public sealed class ChangeTransaction
{
    private readonly Scene _scene;
    private readonly Change _change;
    private readonly Dictionary<Guid, Change.NodeRecord> _records = new();
    private readonly List<SceneNode> _touched = new();
    private bool _sceneTouched;
    private bool _committed;

    public ChangeTransaction(Scene scene, string name)
    {
        _scene = scene;
        _change = new Change(name);
    }

    public string Name => _change.Name;
    public IReadOnlyList<SceneNode> Touched => _touched;

    /// <summary>Call BEFORE mutating a node's properties or geometry.</summary>
    public void Modify(SceneNode node)
    {
        if (_records.ContainsKey(node.Id)) return;
        var r = new Change.NodeRecord
        {
            Id = node.Id,
            Before = SceneSerializer.SerializeNodeShallow(node),
            BeforeParentId = node.Parent?.Id ?? _scene.Root.Id,
            BeforeIndex = node.Parent?.Children.IndexOf(node) ?? 0,
        };
        _records[node.Id] = r;
        _change.Records.Add(r);
        _touched.Add(node);
    }

    /// <summary>Adds a new node (and its subtree) under a parent.</summary>
    public void Add(SceneNode node, SceneNode? parent = null, int index = -1)
    {
        (parent ?? _scene.Root).AddChild(node, index);
        var r = new Change.NodeRecord { Id = node.Id, Before = null };
        _records[node.Id] = r;
        _change.Records.Add(r);
        _touched.Add(node);
    }

    /// <summary>Removes a node (and its subtree).</summary>
    public void Remove(SceneNode node)
    {
        if (_records.TryGetValue(node.Id, out var existing) && existing.Before == null)
        {
            // Created and removed in the same transaction: forget it entirely.
            _change.Records.Remove(existing);
            _records.Remove(node.Id);
            _touched.Remove(node);
            node.RemoveFromParent();
            return;
        }
        var r = existing ?? new Change.NodeRecord
        {
            Id = node.Id,
            Before = SceneSerializer.SerializeNodeShallow(node),
            BeforeParentId = node.Parent?.Id ?? _scene.Root.Id,
            BeforeIndex = node.Parent?.Children.IndexOf(node) ?? 0,
        };
        r.BeforeSubtree = SceneSerializer.SerializeNode(node);
        if (existing == null) { _records[node.Id] = r; _change.Records.Add(r); }
        node.RemoveFromParent();
        r.After = null;
        _touched.Remove(node);
        r.Index = -2; // marker: removed
    }

    /// <summary>Call BEFORE changing environment/materials/export settings.</summary>
    public void ModifySceneSettings()
    {
        if (_sceneTouched) return;
        _sceneTouched = true;
        _change.SceneBefore = SceneSettingsState.Capture(_scene);
    }

    public Change Commit()
    {
        if (_committed) throw new InvalidOperationException("Transaction already committed");
        _committed = true;
        foreach (var r in _change.Records)
        {
            if (r.Index == -2) { r.After = null; continue; }
            var node = _scene.FindNode(r.Id);
            if (node == null || node.Parent == null) { r.After = null; continue; }
            r.After = SceneSerializer.SerializeNodeShallow(node);
            if (r.Before == null) r.AfterSubtree = SceneSerializer.SerializeNode(node);
            r.ParentId = node.Parent.Id;
            r.Index = node.Parent.Children.IndexOf(node);
            node.MarkChanged();
        }
        // Drop records where nothing actually changed (e.g. a click without drag).
        _change.Records.RemoveAll(r => r.Before != null && r.After == r.Before && r.ParentId == r.BeforeParentId && r.Index == r.BeforeIndex);
        if (_sceneTouched)
        {
            _change.SceneAfter = SceneSettingsState.Capture(_scene);
            if (_change.SceneAfter == _change.SceneBefore) { _change.SceneBefore = null; _change.SceneAfter = null; }
        }
        return _change;
    }

    /// <summary>Restores everything touched so far (used when a drag is cancelled with Esc).</summary>
    public void Rollback()
    {
        if (_committed) return;
        _committed = true;
        if (_change.IsEmpty) return;
        // An uncommitted change only needs its "before" half, so applying it as an undo restores everything.
        var tmp = new UndoStack();
        tmp.Push(_change);
        tmp.Undo(_scene);
    }
}
