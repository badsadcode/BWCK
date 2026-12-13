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

    /// <summary>Planar UV projection for a point on a face with world normal <paramref name="n"/>:
    /// project (world- or face-aligned) → rotate → shear → scale → offset.</summary>
    public static Vector2 ComputeUv(Vector3 worldPos, Vector3 n, UvParams uv)
    {
        var st = ProjectUv(worldPos, n, uv);
        st = new Vector2(st.X / (uv.ScaleU == 0 ? 1 : uv.ScaleU), st.Y / (uv.ScaleV == 0 ? 1 : uv.ScaleV));
        return st + new Vector2(uv.OffsetU, uv.OffsetV);
    }

    /// <summary>The UV before scale and offset (projection, rotation, shear): in meters on the face.</summary>
    public static Vector2 ProjectUv(Vector3 worldPos, Vector3 n, UvParams uv)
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
        if (uv.ShearU != 0 || uv.ShearV != 0)
        {
            float su = MathF.Tan(Math.Clamp(uv.ShearU, -85f, 85f) * MathUtil.Deg2Rad);
            float sv = MathF.Tan(Math.Clamp(uv.ShearV, -85f, 85f) * MathUtil.Deg2Rad);
            st = new Vector2(st.X + st.Y * su, st.Y + st.X * sv);
        }
        return st;
    }

    /// <summary>
    /// Fits the texture to a face: <paramref name="repeatsU"/> × <paramref name="repeatsV"/> repeats across the
    /// face's extent (keeping rotation, shear and flips). <paramref name="worldPoly"/> are the face corners in world space.
    /// </summary>
    public static void FitUv(UvParams uv, IReadOnlyList<Vector3> worldPoly, Vector3 worldNormal, float repeatsU = 1, float repeatsV = 1)
    {
        if (worldPoly.Count < 3) return;
        float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
        foreach (var p in worldPoly)
        {
            var st = ProjectUv(p, worldNormal, uv);
            minU = MathF.Min(minU, st.X); maxU = MathF.Max(maxU, st.X);
            minV = MathF.Min(minV, st.Y); maxV = MathF.Max(maxV, st.Y);
        }
        float su = MathF.Max(maxU - minU, 1e-4f) / MathF.Max(repeatsU, 1e-3f);
        float sv = MathF.Max(maxV - minV, 1e-4f) / MathF.Max(repeatsV, 1e-3f);
        // Keep flips: a negative scale runs the texture the other way across the same extent.
        uv.ScaleU = uv.ScaleU < 0 ? -su : su;
        uv.ScaleV = uv.ScaleV < 0 ? -sv : sv;
        uv.OffsetU = -(uv.ScaleU < 0 ? maxU : minU) / uv.ScaleU;
        uv.OffsetV = -(uv.ScaleV < 0 ? maxV : minV) / uv.ScaleV;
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

    /// <summary>
    /// Flat road along a path (local space). Empty mesh if RoadWidth is 0 or fewer than 2 points.
    /// Each segment is a quad. A corner gets a proper miter (the road keeps its full width) when the miter fits
    /// inside both segments. Otherwise, for sharp turns or short segments compared to the width, the segments keep
    /// square ends and the outer side of the corner is filled with a rounded fan, so the edges never fold over.
    /// </summary>
    public static MeshData BuildRoad(PathNode path)
    {
        var mesh = new MeshData();
        var pts = path.Points.Select(p => p).ToList();
        if (path.RoadWidth <= 0 || pts.Count < 2) return mesh;
        // Drop repeated points: they have no direction.
        for (int k = pts.Count - 1; k > 0; k--) if (Flat(pts[k] - pts[k - 1]).LengthSquared() < 1e-6f) pts.RemoveAt(k);
        bool closed = path.Closed && pts.Count >= 3;
        if (closed && Flat(pts[^1] - pts[0]).LengthSquared() < 1e-6f) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 2) return mesh;

        var sub = mesh.GetOrAddSubMesh(path.RoadMaterial);
        float half = path.RoadWidth * 0.5f, width = path.RoadWidth;
        var lift = new Vector3(0, 0.02f, 0);
        int segCount = closed ? pts.Count : pts.Count - 1;

        Vector3 SegDir(int s) => Vector3.Normalize(Flat(pts[(s + 1) % pts.Count] - pts[s]));
        float SegLen(int s) => Flat(pts[(s + 1) % pts.Count] - pts[s]).Length();
        static Vector3 Side(Vector3 dir) => Vector3.Cross(Vector3.UnitY, dir); // perpendicular, horizontal; triangle winding is fixed in Tri()

        // Per joint (point index): miter offset, or null when the joint needs a round fill instead.
        var miter = new Vector3?[pts.Count];
        for (int k = 0; k < pts.Count; k++)
        {
            bool endpoint = !closed && (k == 0 || k == pts.Count - 1);
            if (endpoint) { miter[k] = Side(k == 0 ? SegDir(0) : SegDir(pts.Count - 2)) * half; continue; }
            int sIn = (k - 1 + pts.Count) % pts.Count, sOut = k;
            Vector3 dIn = SegDir(sIn), dOut = SegDir(sOut);
            float cos = Math.Clamp(Vector3.Dot(dIn, dOut), -1f, 1f);
            float halfAngle = MathF.Acos(cos) * 0.5f;            // half the turn angle
            float inset = half * MathF.Tan(halfAngle);            // how far the miter reaches along each segment
            if (cos > 0.2f && inset <= 0.5f * MathF.Min(SegLen(sIn), SegLen(sOut)))
            {
                var bis = Vector3.Normalize(Side(dIn) + Side(dOut));
                miter[k] = bis * (half / MathF.Cos(halfAngle));
            }
        }

        void Tri(int a, int b, int c)
        {
            var n = Vector3.Cross(mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a]);
            if (n.Y >= 0) sub.Indices.AddRange(new[] { a, b, c }); else sub.Indices.AddRange(new[] { a, c, b });
        }
        int V(Vector3 pos, float u, float v) { mesh.AddVertex(pos + lift, Vector3.UnitY, new Vector2(u, v)); return mesh.Positions.Count - 1; }

        float dist = 0;
        for (int s = 0; s < segCount; s++)
        {
            int ka = s, kb = (s + 1) % pts.Count;
            var a = pts[ka]; var b = pts[kb];
            var side = Side(SegDir(s)) * half;
            var offA = miter[ka] ?? side;
            var offB = miter[kb] ?? side;
            float len = SegLen(s), v0 = dist / width, v1 = (dist + len) / width;
            int al = V(a - offA, 0, v0), ar = V(a + offA, 1, v0), bl = V(b - offB, 0, v1), br = V(b + offB, 1, v1);
            Tri(al, ar, bl); Tri(bl, ar, br);
            dist += len;

            // Round fill at the joint after this segment (the outer side of the turn).
            bool hasNext = closed || s < segCount - 1;
            if (hasNext && miter[kb] == null)
            {
                var dIn = SegDir(s); var dOut = SegDir((s + 1) % segCount);
                float turn = Vector3.Cross(dIn, dOut).Y;             // sign: which way the road turns
                var from = Side(dIn) * half * (turn > 0 ? -1 : 1);    // outer edge of the incoming segment
                var to = Side(dOut) * half * (turn > 0 ? -1 : 1);     // outer edge of the outgoing segment
                float angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(from), Vector3.Normalize(to)), -1f, 1f));
                int steps = Math.Max(1, (int)MathF.Ceiling(angle / (MathF.PI / 12)));  // 15 degree steps
                float u = turn > 0 ? 0 : 1, vj = dist / width;
                int center = V(b, 0.5f, vj), prev = V(b + from, u, vj);
                for (int t = 1; t <= steps; t++)
                {
                    var dir = Slerp(from, to, t / (float)steps);
                    int cur = V(b + dir, u, vj);
                    Tri(center, prev, cur);
                    prev = cur;
                }
            }
        }
        return mesh;
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);

    /// <summary>Rotates <paramref name="a"/> toward <paramref name="b"/> (same length, horizontal) by fraction t.</summary>
    private static Vector3 Slerp(Vector3 a, Vector3 b, float t)
    {
        float len = a.Length();
        float a0 = MathF.Atan2(a.Z, a.X), a1 = MathF.Atan2(b.Z, b.X);
        float d = a1 - a0;
        while (d > MathF.PI) d -= 2 * MathF.PI;
        while (d < -MathF.PI) d += 2 * MathF.PI;
        float ang = a0 + d * t;
        return new Vector3(MathF.Cos(ang) * len, 0, MathF.Sin(ang) * len);
    }
}
