using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Meshing;

/// <summary>Turns brushes, terrains and paths into triangle meshes (for rendering, export and collision).</summary>
public static class Meshers
{
    /// <summary>
    /// Brush → mesh in the brush's LOCAL space. World-aligned UVs are computed from world positions
    /// (using <paramref name="world"/>) so textures line up across neighbouring brushes.
    /// </summary>
    public static MeshData BuildBrush(Brush brush, Matrix4x4 world)
    {
        var mesh = new MeshData();
        var polys = brush.Polygons;
        Matrix4x4.Invert(world, out var inv);
        var normalToWorld = Matrix4x4.Transpose(inv);
        for (int f = 0; f < brush.Faces.Count; f++)
        {
            var poly = polys[f];
            if (poly.Count < 3) continue;
            var face = brush.Faces[f];
            var nLocal = face.Plane.Normal.ToVector3();
            var nWorld = Vector3.Normalize(Vector3.TransformNormal(nLocal, normalToWorld));
            var sub = mesh.GetOrAddSubMesh(face.Material);
            int first = mesh.Positions.Count;
            foreach (var p in poly)
            {
                var lp = p.ToVector3();
                var wp = Vector3.Transform(lp, world);
                mesh.AddVertex(lp, nLocal, ComputeUv(wp, nWorld, face.Uv));
            }
            for (int i = 1; i + 1 < poly.Count; i++)
                sub.Indices.AddRange(new[] { first, first + i, first + i + 1 });
        }
        return mesh;
    }

    /// <summary>Planar UV projection for a point on a face with world normal <paramref name="n"/>.</summary>
    public static Vector2 ComputeUv(Vector3 worldPos, Vector3 n, UvParams uv)
    {
        Vector2 st;
        if (uv.Mapping == UvMapping.FaceAligned)
        {
            var plane = Plane3d.FromPointNormal(Vector3d.From(worldPos), Vector3d.From(n));
            var (tu, tv) = plane.Tangents();
            st = new Vector2(Vector3.Dot(worldPos, tu.ToVector3()), -Vector3.Dot(worldPos, tv.ToVector3()));
        }
        else
        {
            float ax = MathF.Abs(n.X), ay = MathF.Abs(n.Y), az = MathF.Abs(n.Z);
            if (ay >= ax && ay >= az) st = new Vector2(worldPos.X, n.Y > 0 ? worldPos.Z : -worldPos.Z);
            else if (ax >= az) st = new Vector2(n.X > 0 ? -worldPos.Z : worldPos.Z, -worldPos.Y);
            else st = new Vector2(n.Z > 0 ? worldPos.X : -worldPos.X, -worldPos.Y);
        }
        if (uv.Rotation != 0)
        {
            float r = uv.Rotation * MathUtil.Deg2Rad, c = MathF.Cos(r), s = MathF.Sin(r);
            st = new Vector2(st.X * c - st.Y * s, st.X * s + st.Y * c);
        }
        st = new Vector2(st.X / (uv.ScaleU == 0 ? 1 : uv.ScaleU), st.Y / (uv.ScaleV == 0 ? 1 : uv.ScaleV));
        return st + new Vector2(uv.OffsetU, uv.OffsetV);
    }

    /// <summary>Heightmap → mesh in local space.</summary>
    public static MeshData BuildTerrain(TerrainNode t)
    {
        var mesh = new MeshData();
        int res = t.Resolution;
        float cs = t.CellSize;
        for (int z = 0; z < res; z++)
        for (int x = 0; x < res; x++)
        {
            var p = t.VertexPosition(x, z);
            float hl = t.GetVertexHeight(x - 1, z), hr = t.GetVertexHeight(x + 1, z);
            float hd = t.GetVertexHeight(x, z - 1), hu = t.GetVertexHeight(x, z + 1);
            var n = Vector3.Normalize(new Vector3(hl - hr, 2 * cs, hd - hu));
            mesh.AddVertex(p, n, new Vector2(p.X, p.Z) / MathF.Max(0.01f, t.UvTiling));
        }
        var sub = mesh.GetOrAddSubMesh(t.Material);
        for (int z = 0; z < res - 1; z++)
        for (int x = 0; x < res - 1; x++)
        {
            int i00 = z * res + x, i10 = i00 + 1, i01 = i00 + res, i11 = i01 + 1;
            // CCW seen from above (+Y): (x,z) → (x,z+1) → (x+1,z)
            sub.Indices.AddRange(new[] { i00, i01, i10, i10, i01, i11 });
        }
        return mesh;
    }

    /// <summary>Flat road strip along a path (local space). Empty mesh if RoadWidth is 0 or fewer than 2 points.</summary>
    public static MeshData BuildRoad(PathNode path)
    {
        var mesh = new MeshData();
        var pts = path.Points;
        if (path.RoadWidth <= 0 || pts.Count < 2) return mesh;
        var sub = mesh.GetOrAddSubMesh(path.RoadMaterial);
        int count = pts.Count + (path.Closed ? 1 : 0);
        float half = path.RoadWidth * 0.5f, dist = 0;
        for (int i = 0; i < count; i++)
        {
            var p = pts[i % pts.Count];
            var prev = pts[(i - 1 + pts.Count) % pts.Count];
            var next = pts[(i + 1) % pts.Count];
            Vector3 dir;
            if (!path.Closed && i == 0) dir = next - p;
            else if (!path.Closed && i == pts.Count - 1) dir = p - prev;
            else dir = Vector3.Normalize(next - p) + Vector3.Normalize(p - prev);
            dir.Y = 0;
            if (dir.LengthSquared() < 1e-8f) dir = Vector3.UnitZ;
            dir = Vector3.Normalize(dir);
            var side = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dir)) * half;
            if (i > 0) dist += Vector3.Distance(p, prev);
            var lift = new Vector3(0, 0.02f, 0);
            mesh.AddVertex(p - side + lift, Vector3.UnitY, new Vector2(0, dist / path.RoadWidth));
            mesh.AddVertex(p + side + lift, Vector3.UnitY, new Vector2(1, dist / path.RoadWidth));
            if (i > 0)
            {
                int b = i * 2;
                // Make the strip face up regardless of direction.
                var e1 = mesh.Positions[b - 1] - mesh.Positions[b - 2];
                var e2 = mesh.Positions[b] - mesh.Positions[b - 2];
                bool up = Vector3.Cross(e1, e2).Y > 0;
                if (up) sub.Indices.AddRange(new[] { b - 2, b - 1, b, b, b - 1, b + 1 });
                else sub.Indices.AddRange(new[] { b - 2, b, b - 1, b, b + 1, b - 1 });
            }
        }
        return mesh;
    }
}
