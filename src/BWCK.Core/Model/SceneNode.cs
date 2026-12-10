using System.ComponentModel;
using System.Numerics;
using System.Text.Json.Serialization;
using BWCK.Core.Geometry;

namespace BWCK.Core.Model;

/// <summary>
/// Base class of everything that lives in the map hierarchy.
/// Transform convention: Y-up, right-handed, meters (same as Godot and glTF).
/// Rotation is Euler degrees applied in Godot's default YXZ order.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(GroupNode), "group")]
[JsonDerivedType(typeof(BrushNode), "brush")]
[JsonDerivedType(typeof(ModelNode), "model")]
[JsonDerivedType(typeof(LightNode), "light")]
[JsonDerivedType(typeof(EntityNode), "entity")]
[JsonDerivedType(typeof(TerrainNode), "terrain")]
[JsonDerivedType(typeof(PathNode), "path")]
[JsonDerivedType(typeof(NoteNode), "note")]
public abstract class SceneNode
{
    [Browsable(false)]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Category("General")]
    public string Name { get; set; } = "Node";

    [Category("General"), Description("Free-form tags, comma separated. Exported so the game can find nodes by tag.")]
    public string Tags { get; set; } = "";

    [Category("General")]
    public bool Visible { get; set; } = true;

    [Category("General"), Description("Locked nodes can't be selected in the viewports.")]
    public bool Locked { get; set; }

    [Category("Transform")]
    public Vector3 Position { get; set; }

    [Category("Transform"), DisplayName("Rotation (°)")]
    public Vector3 Rotation { get; set; }

    [Category("Transform")]
    public Vector3 Scale { get; set; } = Vector3.One;

    /// <summary>Game-specific key/value data. Exported verbatim; this is how the editor stays engine-agnostic.</summary>
    [Browsable(false)]
    public Dictionary<string, string> Properties { get; set; } = new();

    [Browsable(false)]
    public List<SceneNode> Children { get; set; } = new();

    [JsonIgnore, Browsable(false)]
    public SceneNode? Parent { get; internal set; }

    /// <summary>Bumped whenever the node changes; renderers use it to know when to rebuild GPU data.</summary>
    [JsonIgnore, Browsable(false)]
    public int Revision { get; private set; }

    public void MarkChanged() => Revision++;

    [JsonIgnore, Browsable(false)]
    public virtual string TypeLabel => GetType().Name.Replace("Node", "");

    [JsonIgnore, Browsable(false)]
    public Quaternion RotationQuaternion => Quaternion.CreateFromYawPitchRoll(
        Rotation.Y * MathF.PI / 180f, Rotation.X * MathF.PI / 180f, Rotation.Z * MathF.PI / 180f);

    [JsonIgnore, Browsable(false)]
    public Matrix4x4 LocalMatrix =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(RotationQuaternion) * Matrix4x4.CreateTranslation(Position);

    [JsonIgnore, Browsable(false)]
    public Matrix4x4 WorldMatrix => Parent == null ? LocalMatrix : LocalMatrix * Parent.WorldMatrix;

    [JsonIgnore, Browsable(false)]
    public Vector3 WorldPosition => WorldMatrix.Translation;

    [JsonIgnore, Browsable(false)]
    public bool IsEffectivelyVisible => Visible && (Parent?.IsEffectivelyVisible ?? true);

    [JsonIgnore, Browsable(false)]
    public bool IsEffectivelyLocked => Locked || (Parent?.IsEffectivelyLocked ?? false);

    /// <summary>Bounds in local space of this node only (children excluded).</summary>
    public virtual Bounds LocalBounds() => new(new Vector3(-0.25f), new Vector3(0.25f));

    public Bounds WorldBounds() => LocalBounds().Transformed(WorldMatrix);

    /// <summary>World bounds including all children.</summary>
    public Bounds HierarchyBounds()
    {
        var b = this is GroupNode ? Bounds.Empty : WorldBounds();
        foreach (var c in Children) b.Encapsulate(c.HierarchyBounds());
        return b;
    }

    public void AddChild(SceneNode child, int index = -1)
    {
        child.Parent?.Children.Remove(child);
        child.Parent = this;
        if (index < 0 || index > Children.Count) Children.Add(child);
        else Children.Insert(index, child);
    }

    public void RemoveFromParent()
    {
        Parent?.Children.Remove(this);
        Parent = null;
    }

    /// <summary>This node and everything below it, depth-first pre-order (parent before children, children in
    /// order). Uses an explicit stack: nested recursive iterators cost O(nodes × depth) and an allocation per node,
    /// which showed up as ~2 ms per frame per viewport on a 7k-brush level.</summary>
    public IEnumerable<SceneNode> SelfAndDescendants()
    {
        var stack = new Stack<SceneNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
    }

    public bool IsDescendantOf(SceneNode other)
    {
        for (var p = Parent; p != null; p = p.Parent) if (p == other) return true;
        return false;
    }

    /// <summary>Re-links Parent pointers after deserialization.</summary>
    public void FixupParents()
    {
        foreach (var c in Children)
        {
            c.Parent = this;
            c.FixupParents();
        }
    }

    /// <summary>Sets world transform matrix by decomposing into local position/rotation/scale.</summary>
    public void SetWorldMatrix(Matrix4x4 world)
    {
        var local = world;
        if (Parent != null && Matrix4x4.Invert(Parent.WorldMatrix, out var invParent)) local = world * invParent;
        if (!Matrix4x4.Decompose(local, out var s, out var q, out var t)) return;
        Position = t;
        Scale = s;
        Rotation = MathUtil.QuaternionToEulerYXZ(q);
    }

    public override string ToString() => $"{TypeLabel} '{Name}'";
}

/// <summary>Plain container for organizing (and moving) other nodes.</summary>
public sealed class GroupNode : SceneNode
{
    public GroupNode() { Name = "Group"; }
    public override Bounds LocalBounds() => Bounds.Empty;
}
