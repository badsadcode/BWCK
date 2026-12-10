using System.Numerics;
using BWCK.Core.Meshing;
using BWCK.Core.Model;

namespace BWCK.Core.Physics;

public static class SceneCollision
{
    /// <summary>
    /// Builds a collision world from everything that should be solid in game:
    /// solid/clip brushes, terrains with collision, and models with a collision mode.
    /// </summary>
    /// <param name="modelMesh">Returns the loaded mesh of a model node (or null if not loaded).</param>
    public static CollisionWorld Build(Scene scene, Func<ModelNode, MeshData?> modelMesh)
    {
        var world = new CollisionWorld();
        foreach (var node in scene.AllNodes())
        {
            if (!node.IsEffectivelyVisible) continue;
            var m = node.WorldMatrix;
            switch (node)
            {
                case BrushNode b when b.Role is BrushRole.Solid or BrushRole.CollisionOnly:
                    AddMesh(world, Meshers.BuildBrush(b.Brush, m), m);
                    break;
                case TerrainNode t when t.HasCollision:
                    AddMesh(world, Meshers.BuildTerrain(t), m);
                    break;
                case PathNode p when p.RoadWidth > 0:
                    AddMesh(world, Meshers.BuildRoad(p), m);
                    break;
                case ModelNode mn when mn.Collision != ModelCollision.None:
                    if (mn.Collision == ModelCollision.Box || modelMesh(mn) is not { } mesh)
                    {
                        var bb = mn.LocalBounds();
                        var box = Geometry.BrushPrimitives.Box(Geometry.Vector3d.From(bb.Min), Geometry.Vector3d.From(bb.Max), "");
                        AddMesh(world, Meshers.BuildBrush(box, m), m);
                    }
                    else AddMesh(world, mesh, m);
                    break;
            }
        }
        return world;
    }

    private static void AddMesh(CollisionWorld world, MeshData mesh, Matrix4x4 m)
    {
        foreach (var (a, b, c) in mesh.Triangles(m)) world.AddTriangle(a, b, c);
    }
}
