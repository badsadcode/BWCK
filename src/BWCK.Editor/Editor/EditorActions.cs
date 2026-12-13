using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;
using BWCK.Core.Serialization;
using BWCK.Core.Undo;

namespace BWCK.Editor.Editor;

/// <summary>
/// Editing operations behind menus and shortcuts. Each method is one undo step and reports a short
/// status message (or throws <see cref="UserMessageException"/> with an explanation for the user).
/// </summary>
public sealed class EditorActions
{
    private readonly EditorDocument _doc;
    public float GridSize { get; set; } = 0.5f;

    public EditorActions(EditorDocument doc) { _doc = doc; }

    private Scene Scene => _doc.Scene;
    private SelectionSet Sel => _doc.Selection;

    // ======================================================================= create

    public T AddNode<T>(T node, string undoName, SceneNode? parent = null) where T : SceneNode
    {
        node.Name = Scene.UniqueName(node.Name);
        _doc.Execute(undoName, tx => tx.Add(node, parent), ChangeKind.Structure);
        Sel.Set(node);
        return node;
    }

    public List<BrushNode> AddBrushes(IEnumerable<Brush> worldBrushes, string name, SceneNode? parent = null)
    {
        var created = new List<BrushNode>();
        _doc.Execute("Create brush", tx =>
        {
            foreach (var wb in worldBrushes)
                created.Add(CreateBrushNodeFromWorld(tx, wb, parent ?? Scene.Root, Scene.UniqueName(name), null));
        }, ChangeKind.Structure);
        Sel.Set(created);
        return created;
    }

    /// <summary>
    /// Adds a brush given in WORLD space as a new node under <paramref name="parent"/>, with the node origin
    /// at the brush center (so rotation gizmos pivot nicely).
    /// </summary>
    public static BrushNode CreateBrushNodeFromWorld(ChangeTransaction tx, Brush worldBrush, SceneNode parent, string name, BrushNode? template)
    {
        var center = worldBrush.LocalBounds().Center;
        var node = new BrushNode { Name = name, Role = template?.Role ?? BrushRole.Solid, Tags = template?.Tags ?? "" };
        if (template != null) foreach (var kv in template.Properties) node.Properties[kv.Key] = kv.Value;
        tx.Add(node, parent);
        node.SetWorldMatrix(Matrix4x4.CreateTranslation(center));
        Matrix4x4.Invert(node.WorldMatrix, out var inv);
        var local = worldBrush.Clone();
        local.Transform(inv);
        node.Brush = local;
        return node;
    }

    public static Brush WorldBrush(BrushNode b)
    {
        var w = b.Brush.Clone();
        w.Transform(b.WorldMatrix);
        return w;
    }

    // ======================================================================= delete / duplicate / clipboard

    public string Delete()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        _doc.Execute($"Delete {nodes.Count}", tx => { foreach (var n in nodes) tx.Remove(n); }, ChangeKind.Structure);
        Sel.Clear();
        return $"Deleted {nodes.Count} object(s)";
    }

    public string Duplicate(Vector3 offset)
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        var copies = new List<SceneNode>();
        _doc.Execute("Duplicate", tx =>
        {
            foreach (var n in nodes)
            {
                var c = SceneSerializer.CloneWithNewIds(n);
                c.Name = Scene.UniqueName(n.Name);
                var parent = n.Parent ?? Scene.Root;
                tx.Add(c, parent, parent.Children.IndexOf(n) + 1);
                c.SetWorldMatrix(n.WorldMatrix * Matrix4x4.CreateTranslation(offset));
                copies.Add(c);
            }
        }, ChangeKind.Structure);
        Sel.Set(copies);
        return $"Duplicated {copies.Count} object(s)";
    }

    public const string ClipboardPrefix = "BWCK-NODES:";

    /// <summary>Serializes the selection for the system clipboard (world transforms baked so paste lands in place).</summary>
    public string? CopyToText()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return null;
        var group = new GroupNode { Name = "clipboard" };
        foreach (var n in nodes)
        {
            var c = SceneSerializer.CloneWithNewIds(n);
            c.SetWorldMatrix(n.WorldMatrix); // parent is null → world == local
            group.Children.Add(c);
        }
        return ClipboardPrefix + SceneSerializer.SerializeNode(group);
    }

    public string Paste(string text, Vector3 offset)
    {
        if (!text.StartsWith(ClipboardPrefix)) return "Clipboard has no BWCK objects";
        var group = (GroupNode)SceneSerializer.DeserializeNode(text[ClipboardPrefix.Length..]);
        var pasted = new List<SceneNode>();
        _doc.Execute("Paste", tx =>
        {
            foreach (var c in group.Children.ToList())
            {
                foreach (var d in c.SelfAndDescendants()) d.Id = Guid.NewGuid();
                c.Name = Scene.UniqueName(c.Name);
                var world = c.LocalMatrix * Matrix4x4.CreateTranslation(offset);
                tx.Add(c, Scene.Root);
                c.SetWorldMatrix(world);
                pasted.Add(c);
            }
        }, ChangeKind.Structure);
        Sel.Set(pasted);
        return $"Pasted {pasted.Count} object(s)";
    }

    // ======================================================================= hierarchy

    public string Group()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        var b = Sel.WorldBounds();
        var group = new GroupNode { Name = Scene.UniqueName("Group") };
        var commonParent = nodes.Select(n => n.Parent).Distinct().Count() == 1 ? nodes[0].Parent ?? Scene.Root : Scene.Root;
        _doc.Execute("Group", tx =>
        {
            tx.Add(group, commonParent);
            group.SetWorldMatrix(Matrix4x4.CreateTranslation(MathUtilSnap(b.Center)));
            foreach (var n in nodes) Reparent(tx, n, group);
        }, ChangeKind.Structure);
        Sel.Set(group);
        return $"Grouped {nodes.Count} object(s)";
    }

    private Vector3 MathUtilSnap(Vector3 v) => MathUtil.Snap(v, GridSize);

    public string Ungroup()
    {
        var groups = Sel.TopLevel().Where(n => n is GroupNode or EntityNode && n.Children.Count > 0).ToList();
        if (groups.Count == 0) return "Select a group (or brush entity) to ungroup";
        var freed = new List<SceneNode>();
        _doc.Execute("Ungroup", tx =>
        {
            foreach (var g in groups)
            {
                var parent = g.Parent ?? Scene.Root;
                foreach (var c in g.Children.ToList()) { Reparent(tx, c, parent); freed.Add(c); }
                tx.Remove(g);
            }
        }, ChangeKind.Structure);
        Sel.Set(freed);
        return $"Ungrouped {groups.Count} group(s)";
    }

    /// <summary>Moves a node under a new parent keeping its world transform.</summary>
    public static void Reparent(ChangeTransaction tx, SceneNode node, SceneNode newParent, int index = -1)
    {
        if (node == newParent || newParent.IsDescendantOf(node)) return;
        tx.Modify(node);
        var world = node.WorldMatrix;
        newParent.AddChild(node, index);
        node.SetWorldMatrix(world);
    }

    public string Reparent(IEnumerable<SceneNode> nodes, SceneNode newParent, int index = -1)
    {
        var list = nodes.Where(n => n != newParent && !newParent.IsDescendantOf(n)).ToList();
        if (list.Count == 0) return "Can't move there";
        _doc.Execute("Re-parent", tx => { foreach (var n in list) Reparent(tx, n, newParent, index); }, ChangeKind.Structure);
        return $"Moved {list.Count} object(s)";
    }

    /// <summary>Puts the selected brushes inside a new brush entity (door, trigger, platform...).</summary>
    public string TieToEntity(string className)
    {
        var brushes = Sel.TopLevel().OfType<BrushNode>().ToList();
        if (brushes.Count == 0) return "Select brushes to turn into a brush entity";
        var b = Sel.WorldBounds();
        var e = new EntityNode { Name = Scene.UniqueName(className), ClassName = className };
        var def = _doc.EntityDefs.Find(className);
        if (def != null) foreach (var p in def.Properties) e.Properties[p.Name] = p.Default;
        _doc.Execute("Create brush entity", tx =>
        {
            tx.Add(e, brushes[0].Parent ?? Scene.Root);
            e.SetWorldMatrix(Matrix4x4.CreateTranslation(b.Center));
            foreach (var br in brushes)
            {
                Reparent(tx, br, e);
                if (className.StartsWith("trigger")) br.Role = BrushRole.Trigger;
            }
        }, ChangeKind.Structure);
        Sel.Set(e);
        return $"Created {className} from {brushes.Count} brush(es)";
    }

    // ======================================================================= visibility

    public string HideSelected()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        _doc.Execute("Hide", tx => { foreach (var n in nodes) { tx.Modify(n); n.Visible = false; } }, ChangeKind.Structure);
        Sel.Clear();
        return $"Hid {nodes.Count} object(s) — Alt+H shows everything";
    }

    public string UnhideAll()
    {
        var hidden = Scene.AllNodes().Where(n => !n.Visible).ToList();
        if (hidden.Count == 0) return "Nothing is hidden";
        _doc.Execute("Unhide all", tx => { foreach (var n in hidden) { tx.Modify(n); n.Visible = true; } }, ChangeKind.Structure);
        return $"Showing {hidden.Count} hidden object(s)";
    }

    public string ToggleLock()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        bool lockIt = nodes.Any(n => !n.Locked);
        _doc.Execute(lockIt ? "Lock" : "Unlock", tx => { foreach (var n in nodes) { tx.Modify(n); n.Locked = lockIt; } }, ChangeKind.Structure);
        if (lockIt) Sel.Clear();
        return lockIt ? $"Locked {nodes.Count} object(s) (unlock from the outliner)" : "Unlocked";
    }

    // ======================================================================= transforms

    /// <summary>Applies a world-space transform about a pivot to every selected top-level node.</summary>
    public static void TransformNodes(ChangeTransaction tx, IEnumerable<SceneNode> nodes, Matrix4x4 worldDelta, bool bakeScaleIntoBrushes)
    {
        foreach (var n in nodes)
        {
            tx.Modify(n);
            var w = n.WorldMatrix;
            if (bakeScaleIntoBrushes && n is BrushNode b)
            {
                // Keep the node's own transform; express the change in local brush space.
                Matrix4x4.Invert(w, out var inv);
                var localDelta = w * worldDelta * inv;
                b.Brush.Transform(localDelta);
                // Re-center the node origin on the new geometry.
                RecenterBrush(b);
            }
            else n.SetWorldMatrix(w * worldDelta);
        }
    }

    /// <summary>Moves the node origin to the brush's bounding box center without moving the geometry.</summary>
    public static void RecenterBrush(BrushNode b)
    {
        var c = b.Brush.LocalBounds().Center;
        if (c.LengthSquared() < 1e-10f) return;
        b.Brush.Translate(-Vector3d.From(c));
        b.SetWorldMatrix(Matrix4x4.CreateTranslation(c) * b.WorldMatrix);
    }

    public string Rotate90(int axis, bool clockwise = false)
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        var pivot = MathUtil.Snap(Sel.WorldBounds().Center, GridSize);
        float angle = MathF.PI / 2 * (clockwise ? -1 : 1);
        var r = axis switch { 0 => Matrix4x4.CreateRotationX(angle), 1 => Matrix4x4.CreateRotationY(angle), _ => Matrix4x4.CreateRotationZ(angle) };
        var m = Matrix4x4.CreateTranslation(-pivot) * r * Matrix4x4.CreateTranslation(pivot);
        _doc.Execute("Rotate 90°", tx => TransformNodes(tx, nodes, m, bakeScaleIntoBrushes: true));
        return $"Rotated 90° around {"XYZ"[axis]}";
    }

    public string Flip(int axis)
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        var pivot = Sel.WorldBounds().Center;
        var s = axis switch { 0 => new Vector3(-1, 1, 1), 1 => new Vector3(1, -1, 1), _ => new Vector3(1, 1, -1) };
        var m = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateScale(s) * Matrix4x4.CreateTranslation(pivot);
        _doc.Execute("Flip", tx => TransformNodes(tx, nodes, m, bakeScaleIntoBrushes: true));
        return $"Flipped along {"XYZ"[axis]}";
    }

    public string SnapToGrid()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        _doc.Execute("Snap to grid", tx =>
        {
            foreach (var n in nodes)
            {
                tx.Modify(n);
                if (n is BrushNode b)
                {
                    // Snap the brush's world bounds minimum to the grid.
                    var bb = b.WorldBounds();
                    var delta = MathUtil.Snap(bb.Min, GridSize) - bb.Min;
                    n.SetWorldMatrix(n.WorldMatrix * Matrix4x4.CreateTranslation(delta));
                }
                else
                {
                    var w = n.WorldMatrix;
                    n.SetWorldMatrix(w * Matrix4x4.CreateTranslation(MathUtil.Snap(w.Translation, GridSize) - w.Translation));
                }
            }
        });
        return "Snapped to grid";
    }

    /// <summary>Drops each selected object straight down onto whatever is below it.</summary>
    public string DropToFloor()
    {
        var nodes = Sel.TopLevel();
        if (nodes.Count == 0) return "Nothing selected";
        var exclude = new HashSet<SceneNode>(nodes.SelectMany(n => n.SelfAndDescendants()));
        int dropped = 0;
        _doc.Execute("Drop to floor", tx =>
        {
            foreach (var n in nodes)
            {
                var bb = n.HierarchyBounds();
                if (bb.IsEmpty) continue;
                var origin = new Vector3(bb.Center.X, bb.Min.Y + 0.01f, bb.Center.Z);
                var hit = Picking.Raycast(_doc, new Ray(origin, -Vector3.UnitY), x => !exclude.Contains(x), includeHelpers: false);
                float floor = hit?.Point.Y ?? 0f;
                if (hit == null && bb.Min.Y < 0) continue;
                tx.Modify(n);
                n.SetWorldMatrix(n.WorldMatrix * Matrix4x4.CreateTranslation(0, floor - bb.Min.Y, 0));
                dropped++;
            }
        });
        return $"Dropped {dropped} object(s)";
    }

    // ======================================================================= CSG

    /// <summary>Subtracts the selected brushes from every other brush they touch, then deletes the cutters.</summary>
    public string CsgCarve()
    {
        var cutters = Sel.Brushes();
        if (cutters.Count == 0) throw new UserMessageException("Select the brush(es) to carve with.");
        var cutterSet = new HashSet<SceneNode>(cutters);
        var cutterWorld = cutters.Select(c => (Node: c, Brush: WorldBrush(c), Bounds: c.WorldBounds())).ToList();
        var targets = Scene.AllNodes().OfType<BrushNode>()
            .Where(b => !cutterSet.Contains(b) && b.IsEffectivelyVisible && !b.IsEffectivelyLocked)
            .Where(b => cutterWorld.Any(c => c.Bounds.Intersects(b.WorldBounds(), 1e-3f)))
            .ToList();
        if (targets.Count == 0) throw new UserMessageException("The selected brushes don't touch any other brush.");

        int pieces = 0, carved = 0;
        _doc.Execute("CSG carve", tx =>
        {
            foreach (var t in targets)
            {
                var parts = new List<Brush> { WorldBrush(t) };
                bool changed = false;
                foreach (var c in cutterWorld)
                {
                    var next = new List<Brush>();
                    foreach (var p in parts)
                    {
                        if (Csg.Intersect(p, c.Brush) == null) { next.Add(p); continue; }
                        changed = true;
                        next.AddRange(Csg.Subtract(p, c.Brush));
                    }
                    parts = next;
                }
                if (!changed) continue;
                carved++;
                var parent = t.Parent ?? Scene.Root;
                int i = 0;
                foreach (var p in parts) { CreateBrushNodeFromWorld(tx, p, parent, parts.Count == 1 ? t.Name : $"{t.Name}.{++i}", t); pieces++; }
                tx.Remove(t);
            }
            foreach (var c in cutters) tx.Remove(c);
        }, ChangeKind.Structure);
        Sel.Clear();
        return $"Carved {carved} brush(es) into {pieces} piece(s)";
    }

    public string CsgHollow(float thickness)
    {
        var brushes = Sel.Brushes();
        if (brushes.Count == 0) throw new UserMessageException("Select brushes to hollow.");
        var created = new List<SceneNode>();
        _doc.Execute("CSG hollow", tx =>
        {
            foreach (var b in brushes)
            {
                var walls = Csg.Hollow(WorldBrush(b), thickness);
                var parent = b.Parent ?? Scene.Root;
                var group = new GroupNode { Name = Scene.UniqueName(b.Name + " (hollow)") };
                tx.Add(group, parent);
                group.SetWorldMatrix(Matrix4x4.CreateTranslation(b.WorldBounds().Center));
                int i = 0;
                foreach (var w in walls) CreateBrushNodeFromWorld(tx, w, group, $"Wall {++i}", b);
                tx.Remove(b);
                created.Add(group);
            }
        }, ChangeKind.Structure);
        Sel.Set(created);
        return $"Hollowed {brushes.Count} brush(es) (walls {thickness} m)";
    }

    public string CsgMerge()
    {
        var brushes = Sel.Brushes();
        if (brushes.Count < 2) throw new UserMessageException("Select two or more brushes to merge (convex hull).");
        var merged = Csg.Merge(brushes.Select(WorldBrush), brushes[0].Brush.Faces.FirstOrDefault()?.Material ?? MaterialDef.DefaultName)
            ?? throw new UserMessageException("Merge failed (degenerate result).");
        BrushNode? result = null;
        _doc.Execute("CSG merge", tx =>
        {
            result = CreateBrushNodeFromWorld(tx, merged, brushes[0].Parent ?? Scene.Root, brushes[0].Name, brushes[0]);
            foreach (var b in brushes) tx.Remove(b);
        }, ChangeKind.Structure);
        Sel.Set(result);
        return $"Merged {brushes.Count} brushes";
    }

    public string CsgIntersect()
    {
        var brushes = Sel.Brushes();
        if (brushes.Count < 2) throw new UserMessageException("Select two or more overlapping brushes.");
        Brush? acc = WorldBrush(brushes[0]);
        foreach (var b in brushes.Skip(1)) { acc = acc == null ? null : Csg.Intersect(acc, WorldBrush(b)); }
        if (acc == null) throw new UserMessageException("The selected brushes don't overlap.");
        BrushNode? result = null;
        _doc.Execute("CSG intersect", tx =>
        {
            result = CreateBrushNodeFromWorld(tx, acc, brushes[0].Parent ?? Scene.Root, brushes[0].Name, brushes[0]);
            foreach (var b in brushes) tx.Remove(b);
        }, ChangeKind.Structure);
        Sel.Set(result);
        return "Intersected brushes";
    }

    /// <summary>Splits the selected brushes by a world plane. keep: 0 both, 1 front only, -1 back only.</summary>
    public string Clip(Plane3d worldPlane, int keep)
    {
        var brushes = Sel.Brushes();
        if (brushes.Count == 0) throw new UserMessageException("Select brushes to clip.");
        var created = new List<SceneNode>();
        _doc.Execute("Clip", tx =>
        {
            foreach (var b in brushes)
            {
                var wb = WorldBrush(b);
                var material = b.Brush.Faces.FirstOrDefault()?.Material ?? MaterialDef.DefaultName;
                var (front, back) = Csg.Split(wb, worldPlane, material);
                if (front == null || back == null) { created.Add(b); continue; } // plane misses this brush
                var parent = b.Parent ?? Scene.Root;
                if (keep >= 0) created.Add(CreateBrushNodeFromWorld(tx, front, parent, b.Name, b));
                if (keep <= 0) created.Add(CreateBrushNodeFromWorld(tx, back, parent, keep == 0 ? Scene.UniqueName(b.Name) : b.Name, b));
                tx.Remove(b);
            }
        }, ChangeKind.Structure);
        Sel.Set(created.Where(c => c.Parent != null));
        return $"Clipped {brushes.Count} brush(es)";
    }

    // ======================================================================= materials

    // Materials are a shared library: editing a MaterialDef changes every face that uses it. Texturing a selection
    // therefore means *assigning* a material to it (ApplyMaterial / ApplyTexture), never editing the definition.

    /// <summary>True when the selection has something a material can go on (faces, brushes, terrain, roads).</summary>
    public bool HasMaterialTargets() =>
        Sel.Faces.Count > 0 || Sel.Brushes().Count > 0 || Sel.Nodes.Any(n => n is TerrainNode or PathNode);

    public const string NoMaterialTargets = "Select brushes, faces, terrain or a road first";

    public string ApplyMaterial(string material)
    {
        if (!HasMaterialTargets()) return NoMaterialTargets;
        string what = "";
        _doc.Execute("Apply material", tx => what = ApplyMaterialTo(tx, material));
        return $"Applied '{material}' to {what}";
    }

    /// <summary>
    /// Textures the selection with an image (project-relative path): reuses the material that already has this
    /// texture, or creates one named after the file, and applies it to the selection only. One undo step.
    /// </summary>
    public string ApplyTexture(string storedTexturePath)
    {
        if (!HasMaterialTargets()) return NoMaterialTargets;
        var existing = MaterialForTexture(storedTexturePath);
        var name = existing?.Name ?? UniqueMaterialName(Path.GetFileNameWithoutExtension(storedTexturePath));
        string what = "";
        _doc.Execute($"Texture {name}", tx =>
        {
            if (existing == null)
            {
                tx.ModifySceneSettings();
                Scene.Materials.Add(new MaterialDef { Name = name, Color = ColorRgb.White, TexturePath = storedTexturePath });
            }
            what = ApplyMaterialTo(tx, name);
        }, ChangeKind.Nodes | ChangeKind.Settings);
        return existing == null ? $"Created material '{name}' and applied it to {what}" : $"Applied '{name}' to {what}";
    }

    /// <summary>The material whose texture is this file, if any (so one image doesn't spawn many materials).</summary>
    public MaterialDef? MaterialForTexture(string storedTexturePath) =>
        Scene.Materials.FirstOrDefault(m => string.Equals(m.TexturePath, storedTexturePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>A free material name based on a file name: "Stone Wall" → "stone_wall", then "stone_wall_2"...</summary>
    public string UniqueMaterialName(string baseName)
    {
        baseName = string.IsNullOrWhiteSpace(baseName) ? "material" : baseName.Trim().ToLowerInvariant().Replace(' ', '_');
        var name = baseName;
        for (int i = 2; Scene.FindMaterial(name) != null; i++) name = $"{baseName}_{i}";
        return name;
    }

    /// <summary>Assigns a material to the selected faces, or else to the selected brushes, terrain and roads.
    /// Returns a short description of what got it.</summary>
    private string ApplyMaterialTo(ChangeTransaction tx, string material)
    {
        if (Sel.Faces.Count > 0)
        {
            var faces = Sel.Faces.ToList();
            foreach (var (b, f) in faces) { tx.Modify(b); b.Brush.Faces[f].Material = material; }
            return $"{faces.Count} face(s)";
        }
        var brushes = Sel.Brushes();
        var terrains = Sel.Nodes.OfType<TerrainNode>().ToList();
        var paths = Sel.Nodes.OfType<PathNode>().ToList();
        foreach (var b in brushes) { tx.Modify(b); foreach (var f in b.Brush.Faces) f.Material = material; }
        foreach (var t in terrains) { tx.Modify(t); t.Material = material; }
        foreach (var p in paths) { tx.Modify(p); p.RoadMaterial = material; }
        return string.Join(", ", new[] { (brushes.Count, "brush(es)"), (terrains.Count, "terrain"), (paths.Count, "road(s)") }
            .Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
    }

    /// <summary>Faces the UV buttons work on: the selected faces, or else every face of the selected brushes.</summary>
    private List<(BrushNode Brush, int Face)> UvTargets() =>
        Sel.Faces.Count > 0 ? Sel.Faces.ToList()
            : Sel.Brushes().SelectMany(b => Enumerable.Range(0, b.Brush.Faces.Count).Select(i => (b, i))).ToList();

    /// <summary>
    /// Applies a UV operation to the selected faces (or all faces of the selected brushes) in one undo step.
    /// The callback gets the face's UV params, its corners in world space and its world normal (for Fit).
    /// </summary>
    public string TransformUvs(string name, Action<UvParams, IReadOnlyList<Vector3>, Vector3> op)
    {
        var targets = UvTargets();
        if (targets.Count == 0) return "Select faces (Surface tool, U) or brushes first";
        _doc.Execute(name, tx =>
        {
            foreach (var brush in targets.Select(t => t.Brush).Distinct()) tx.Modify(brush);
            foreach (var (b, f) in targets)
            {
                var poly = b.Brush.Polygons[f];
                if (poly.Count < 3) continue;
                var world = b.WorldMatrix;
                Matrix4x4.Invert(world, out var inv);
                var n = Vector3.Normalize(Vector3.TransformNormal(b.Brush.Faces[f].Plane.Normal.ToVector3(), Matrix4x4.Transpose(inv)));
                op(b.Brush.Faces[f].Uv, poly.Select(p => Vector3.Transform(p.ToVector3(), world)).ToList(), n);
            }
        });
        return $"{name}: {targets.Count} face(s)";
    }

    /// <summary>How widely a material is used (for the material editor's "shared by" line).</summary>
    public (int Faces, int Brushes, int Other) MaterialUsage(string material)
    {
        int faces = 0, brushes = 0, other = 0;
        foreach (var n in Scene.AllNodes())
            switch (n)
            {
                case BrushNode b:
                    int c = 0;
                    foreach (var f in b.Brush.Faces) if (string.Equals(f.Material, material, StringComparison.OrdinalIgnoreCase)) c++;
                    if (c > 0) { faces += c; brushes++; }
                    break;
                case TerrainNode t when string.Equals(t.Material, material, StringComparison.OrdinalIgnoreCase): other++; break;
                case PathNode p when string.Equals(p.RoadMaterial, material, StringComparison.OrdinalIgnoreCase): other++; break;
            }
        return (faces, brushes, other);
    }

    /// <summary>Renames a material and every reference to it.</summary>
    public static void RenameMaterialReferences(ChangeTransaction tx, Scene scene, string oldName, string newName)
    {
        foreach (var b in scene.AllNodes().OfType<BrushNode>())
            if (b.Brush.Faces.Any(f => f.Material == oldName))
            {
                tx.Modify(b);
                foreach (var f in b.Brush.Faces) if (f.Material == oldName) f.Material = newName;
            }
        foreach (var t in scene.AllNodes().OfType<TerrainNode>()) if (t.Material == oldName) { tx.Modify(t); t.Material = newName; }
        foreach (var p in scene.AllNodes().OfType<PathNode>()) if (p.RoadMaterial == oldName) { tx.Modify(p); p.RoadMaterial = newName; }
    }

    /// <summary>Selects every brush that uses any material of the current selection.</summary>
    public string SelectSameMaterial()
    {
        var mats = new HashSet<string>(Sel.Faces.Select(f => f.Brush.Brush.Faces[f.Face].Material)
            .Concat(Sel.Brushes().SelectMany(b => b.Brush.Faces.Select(f => f.Material))));
        if (mats.Count == 0) return "Select something with a material first";
        var nodes = Scene.AllNodes().OfType<BrushNode>().Where(b => b.IsEffectivelyVisible && b.Brush.Faces.Any(f => mats.Contains(f.Material))).ToList();
        Sel.Set(nodes);
        return $"Selected {nodes.Count} brush(es)";
    }
}

/// <summary>An expected failure whose message should be shown to the user as-is.</summary>
public sealed class UserMessageException : Exception
{
    public UserMessageException(string message) : base(message) { }
}
