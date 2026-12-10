using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Editor.Editor;

/// <summary>Selected nodes (object mode) and selected brush faces (surface mode).</summary>
public sealed class SelectionSet
{
    private readonly HashSet<SceneNode> _nodes = new();
    private readonly List<(BrushNode Brush, int Face)> _faces = new();

    public event Action? Changed;

    public IReadOnlyCollection<SceneNode> Nodes => _nodes;
    public IReadOnlyList<(BrushNode Brush, int Face)> Faces => _faces;
    public int Count => _nodes.Count;
    public bool IsEmpty => _nodes.Count == 0 && _faces.Count == 0;
    public SceneNode? Primary { get; private set; }

    public bool Contains(SceneNode n) => _nodes.Contains(n);

    /// <summary>Selected nodes without the ones whose ancestor is also selected (what transforms should move).</summary>
    public List<SceneNode> TopLevel() =>
        _nodes.Where(n => !_nodes.Any(o => o != n && n.IsDescendantOf(o))).ToList();

    /// <summary>All selected brushes, including brushes inside selected groups/entities.</summary>
    public List<BrushNode> Brushes() =>
        _nodes.SelectMany(n => n.SelfAndDescendants()).OfType<BrushNode>().Distinct().ToList();

    public void Set(IEnumerable<SceneNode> nodes)
    {
        _nodes.Clear();
        _faces.Clear();
        foreach (var n in nodes) _nodes.Add(n);
        Primary = _nodes.LastOrDefault();
        Changed?.Invoke();
    }

    public void Set(SceneNode? node) => Set(node == null ? Array.Empty<SceneNode>() : new[] { node });

    public void Toggle(SceneNode node)
    {
        if (!_nodes.Remove(node)) { _nodes.Add(node); Primary = node; }
        else if (Primary == node) Primary = _nodes.LastOrDefault();
        Changed?.Invoke();
    }

    public void Add(IEnumerable<SceneNode> nodes)
    {
        foreach (var n in nodes) { _nodes.Add(n); Primary = n; }
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_nodes.Count == 0 && _faces.Count == 0) return;
        _nodes.Clear();
        _faces.Clear();
        Primary = null;
        Changed?.Invoke();
    }

    // ---- faces

    public void SetFaces(IEnumerable<(BrushNode, int)> faces)
    {
        _nodes.Clear();
        _faces.Clear();
        _faces.AddRange(faces);
        Primary = null;
        Changed?.Invoke();
    }

    public void ToggleFace(BrushNode b, int face)
    {
        _nodes.Clear();
        var idx = _faces.FindIndex(f => f.Brush == b && f.Face == face);
        if (idx >= 0) _faces.RemoveAt(idx); else _faces.Add((b, face));
        Changed?.Invoke();
    }

    /// <summary>Drops nodes that were deleted (after undo or delete).</summary>
    public void Prune(Scene scene)
    {
        var alive = new HashSet<SceneNode>(scene.AllNodes());
        int before = _nodes.Count + _faces.Count;
        _nodes.RemoveWhere(n => !alive.Contains(n));
        // Undo may have replaced node instances: re-resolve by id.
        _faces.RemoveAll(f => !alive.Contains(f.Brush) || f.Face >= f.Brush.Brush.Faces.Count);
        if (Primary != null && !alive.Contains(Primary)) Primary = _nodes.LastOrDefault();
        if (before != _nodes.Count + _faces.Count) Changed?.Invoke();
    }

    public Bounds WorldBounds()
    {
        var b = Bounds.Empty;
        foreach (var n in _nodes) b.Encapsulate(n.HierarchyBounds());
        foreach (var (brush, face) in _faces)
        {
            var m = brush.WorldMatrix;
            foreach (var v in brush.Brush.Polygons[face]) b.Encapsulate(System.Numerics.Vector3.Transform(v.ToVector3(), m));
        }
        return b;
    }

    public void NotifyChanged() => Changed?.Invoke();
}
