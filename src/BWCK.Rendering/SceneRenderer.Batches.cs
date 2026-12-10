using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Meshing;
using BWCK.Core.Model;
using OpenTK.Graphics.OpenGL4;

namespace BWCK.Rendering;

/// <summary>
/// Brush batching: big levels have thousands of brushes, and one draw call (plus uniforms) per brush per pass per
/// viewport doesn't scale. Brushes that share a parent group are merged into one world-space mesh (and one edge
/// mesh for the wireframe views), so a generated level of 6000 brushes in 40 rooms costs ~40 draws per pass.
///
/// A batch is rebuilt when its signature changes: the parent's world matrix, or any member's id, revision or
/// transform (so drags show live). A brush that is selected *by itself* leaves its batch and is drawn on its own
/// (tinted, with its edges); when the whole group is selected the batch stays and is tinted as a whole.
/// Only plain world geometry is batched (Solid / VisualOnly, not inside a brush entity); everything else is
/// drawn per node as before. Groups with fewer than <see cref="MinBatch"/> brushes aren't worth it.
/// </summary>
public sealed partial class SceneRenderer
{
    private sealed class Batch
    {
        public int Signature;
        public int Count;
        public GpuMesh? Mesh;
        public GpuMesh? Edges;
        public BrushNode First = null!;
        public bool Selected;
        public Bounds Bounds;
        public int LastFrame;
    }

    private const int MinBatch = 4;
    private readonly Dictionary<Guid, Batch> _batches = new();
    private readonly List<Batch> _frameBatches = new();
    /// <summary>Brushes drawn through a batch this frame, by their parent (for selection edges).</summary>
    private readonly Dictionary<SceneNode, Batch> _batchByParent = new();

    /// <summary>Total brushes drawn through batches last frame (viewport stats).</summary>
    public int LastBatchedBrushes { get; private set; }

    private static bool Batchable(BrushNode b) =>
        b.Role is BrushRole.Solid or BrushRole.VisualOnly && b.Parent is not null and not EntityNode;

    /// <summary>Sorts this frame's visible nodes into batches (rebuilt if stale) and returns the nodes still
    /// drawn one by one.</summary>
    private List<SceneNode> PrepareBatches(List<SceneNode> visible, ISet<SceneNode> selected)
    {
        _frameBatches.Clear();
        _batchByParent.Clear();
        LastBatchedBrushes = 0;
        var byParent = new Dictionary<SceneNode, List<BrushNode>>();
        var rest = new List<SceneNode>(visible.Count);
        foreach (var n in visible)
        {
            if (n is BrushNode b && Batchable(b) && !selected.Contains(b))
            {
                if (!byParent.TryGetValue(b.Parent!, out var list)) byParent[b.Parent!] = list = new List<BrushNode>();
                list.Add(b);
            }
            else rest.Add(n);
        }

        foreach (var (parent, members) in byParent)
        {
            if (members.Count < MinBatch) { rest.AddRange(members); continue; }
            int sig = Signature(parent, members);
            if (!_batches.TryGetValue(parent.Id, out var batch)) _batches[parent.Id] = batch = new Batch();
            if (batch.Signature != sig || batch.Count != members.Count || batch.Mesh == null) Rebuild(batch, members, sig);
            batch.First = members[0];
            batch.LastFrame = _frame;
            batch.Selected = IsSelectedOrChildOfSelected(parent, selected);
            if (batch.Mesh == null) { rest.AddRange(members); continue; }
            _frameBatches.Add(batch);
            _batchByParent[parent] = batch;
            LastBatchedBrushes += members.Count;
        }
        return rest;
    }

    private static int Signature(SceneNode parent, List<BrushNode> members)
    {
        var h = new HashCode();
        h.Add(parent.WorldMatrix);
        foreach (var m in members)
        {
            h.Add(m.Id);
            h.Add(m.Revision);
            h.Add(m.Position);
            h.Add(m.Rotation);
            h.Add(m.Scale);
        }
        return h.ToHashCode();
    }

    private static void Rebuild(Batch batch, List<BrushNode> members, int sig)
    {
        batch.Mesh?.Dispose();
        batch.Edges?.Dispose();
        var data = new MeshData();
        var edges = new MeshData();
        var esub = edges.GetOrAddSubMesh("edges");
        var bounds = Bounds.Empty;
        foreach (var m in members)
        {
            var world = m.WorldMatrix;
            data.Append(Meshers.BuildBrush(m.Brush, world), world);
            foreach (var poly in m.Brush.Polygons)
            {
                if (poly.Count < 3) continue;
                int first = edges.VertexCount;
                foreach (var v in poly)
                {
                    var p = Vector3.Transform(v.ToVector3(), world);
                    edges.AddVertex(p, Vector3.UnitY, Vector2.Zero);
                    bounds.Encapsulate(p);
                }
                for (int i = 0; i < poly.Count; i++) { esub.Indices.Add(first + i); esub.Indices.Add(first + (i + 1) % poly.Count); }
            }
        }
        batch.Mesh = data.TriangleCount > 0 ? new GpuMesh(data) : null;
        batch.Edges = edges.VertexCount > 0 ? new GpuMesh(edges) : null;
        batch.Signature = sig;
        batch.Count = members.Count;
        batch.Bounds = bounds;
    }

    private void DrawBatchEdges(ShaderProgram p, Batch batch, Vector4 color)
    {
        if (batch.Edges == null) return;
        p.Set("uModel", Matrix4x4.Identity);
        p.Set("uColor", color);
        GL.BindVertexArray(batch.Edges.Vao);
        GL.DrawElements(PrimitiveType.Lines, batch.Edges.IndexCount, DrawElementsType.UnsignedInt, 0);
        LastDrawCalls++;
    }

    private void EvictBatches()
    {
        foreach (var key in _batches.Where(kv => _frame - kv.Value.LastFrame > 240).Select(kv => kv.Key).ToList())
        {
            _batches[key].Mesh?.Dispose();
            _batches[key].Edges?.Dispose();
            _batches.Remove(key);
        }
    }

    private void DisposeBatches()
    {
        foreach (var b in _batches.Values) { b.Mesh?.Dispose(); b.Edges?.Dispose(); }
        _batches.Clear();
    }
}
