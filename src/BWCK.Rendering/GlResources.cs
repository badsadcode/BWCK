using System.Numerics;
using System.Runtime.InteropServices;
using BWCK.Core.Meshing;
using OpenTK.Graphics.OpenGL4;

namespace BWCK.Rendering;

/// <summary>Compiled GLSL program with cached uniform locations.</summary>
internal sealed class ShaderProgram : IDisposable
{
    public int Handle { get; }
    private readonly Dictionary<string, int> _locations = new();

    public ShaderProgram(string vertex, string fragment)
    {
        int vs = Compile(ShaderType.VertexShader, vertex);
        int fs = Compile(ShaderType.FragmentShader, fragment);
        Handle = GL.CreateProgram();
        GL.AttachShader(Handle, vs);
        GL.AttachShader(Handle, fs);
        GL.LinkProgram(Handle);
        GL.GetProgram(Handle, GetProgramParameterName.LinkStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException("Shader link failed: " + GL.GetProgramInfoLog(Handle));
        GL.DetachShader(Handle, vs); GL.DetachShader(Handle, fs);
        GL.DeleteShader(vs); GL.DeleteShader(fs);
    }

    private static int Compile(ShaderType type, string src)
    {
        int s = GL.CreateShader(type);
        GL.ShaderSource(s, src);
        GL.CompileShader(s);
        GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException($"{type} compile failed: {GL.GetShaderInfoLog(s)}");
        return s;
    }

    public void Use() => GL.UseProgram(Handle);

    public int Loc(string name)
    {
        if (!_locations.TryGetValue(name, out var loc)) _locations[name] = loc = GL.GetUniformLocation(Handle, name);
        return loc;
    }

    public void Set(string name, Matrix4x4 m) => GL.UniformMatrix4(Loc(name), 1, false, ref m.M11);
    public void Set(string name, Vector3 v) => GL.Uniform3(Loc(name), v.X, v.Y, v.Z);
    public void Set(string name, Vector4 v) => GL.Uniform4(Loc(name), v.X, v.Y, v.Z, v.W);
    public void Set(string name, float v) => GL.Uniform1(Loc(name), v);
    public void Set(string name, int v) => GL.Uniform1(Loc(name), v);
    public void Set(string name, bool v) => GL.Uniform1(Loc(name), v ? 1 : 0);

    public void Dispose() => GL.DeleteProgram(Handle);
}

/// <summary>A MeshData uploaded to the GPU (interleaved pos/normal/uv, 32-bit indices, one range per submesh).</summary>
internal sealed class GpuMesh : IDisposable
{
    public readonly struct Range
    {
        public readonly int Offset, Count;
        public readonly SubMesh Source;
        public Range(int offset, int count, SubMesh source) { Offset = offset; Count = count; Source = source; }
    }

    public int Vao { get; }
    private readonly int _vbo, _ebo;
    public List<Range> Ranges { get; } = new();
    public int IndexCount { get; }

    public GpuMesh(MeshData mesh)
    {
        var verts = new float[mesh.VertexCount * 8];
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            var p = mesh.Positions[i]; var n = mesh.Normals[i]; var uv = i < mesh.UVs.Count ? mesh.UVs[i] : Vector2.Zero;
            int o = i * 8;
            verts[o] = p.X; verts[o + 1] = p.Y; verts[o + 2] = p.Z;
            verts[o + 3] = n.X; verts[o + 4] = n.Y; verts[o + 5] = n.Z;
            verts[o + 6] = uv.X; verts[o + 7] = uv.Y;
        }
        var indices = new List<int>();
        foreach (var s in mesh.SubMeshes)
        {
            Ranges.Add(new Range(indices.Count, s.Indices.Count, s));
            indices.AddRange(s.Indices);
        }
        IndexCount = indices.Count;

        Vao = GL.GenVertexArray();
        GL.BindVertexArray(Vao);
        _vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, verts.Length * 4, verts, BufferUsageHint.StaticDraw);
        _ebo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
        var idx = indices.ToArray();
        GL.BufferData(BufferTarget.ElementArrayBuffer, idx.Length * 4, idx, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 32, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, 32, 12);
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, 32, 24);
        GL.BindVertexArray(0);
    }

    public void DrawRange(Range r, PrimitiveType type = PrimitiveType.Triangles) =>
        GL.DrawElements(type, r.Count, DrawElementsType.UnsignedInt, r.Offset * 4);

    public void DrawAll()
    {
        GL.BindVertexArray(Vao);
        GL.DrawElements(PrimitiveType.Triangles, IndexCount, DrawElementsType.UnsignedInt, 0);
    }

    public void Dispose()
    {
        GL.DeleteBuffer(_vbo);
        GL.DeleteBuffer(_ebo);
        GL.DeleteVertexArray(Vao);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct ColorVertex
{
    public Vector3 Position;
    public Vector4 Color;
    public ColorVertex(Vector3 p, Vector4 c) { Position = p; Color = c; }
}

/// <summary>
/// Immediate-mode style batch of colored lines and triangles, rebuilt every frame.
/// Tools and the renderer push helpers (grid, gizmos, selection boxes) here.
/// </summary>
public sealed class OverlayBatch
{
    public List<ColorVertex> Lines { get; } = new();
    public List<ColorVertex> Triangles { get; } = new();
    /// <summary>Drawn after everything with depth testing disabled (always visible).</summary>
    public List<ColorVertex> OnTopLines { get; } = new();
    public List<ColorVertex> OnTopTriangles { get; } = new();

    public void Clear() { Lines.Clear(); Triangles.Clear(); OnTopLines.Clear(); OnTopTriangles.Clear(); }

    public void Line(Vector3 a, Vector3 b, Vector4 color, bool onTop = false)
    {
        var l = onTop ? OnTopLines : Lines;
        l.Add(new ColorVertex(a, color)); l.Add(new ColorVertex(b, color));
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector4 color, bool onTop = false)
    {
        var t = onTop ? OnTopTriangles : Triangles;
        t.Add(new ColorVertex(a, color)); t.Add(new ColorVertex(b, color)); t.Add(new ColorVertex(c, color));
    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 color, bool onTop = false)
    {
        Triangle(a, b, c, color, onTop);
        Triangle(a, c, d, color, onTop);
    }

    public void Box(Vector3 min, Vector3 max, Vector4 color, bool onTop = false) => Box(min, max, Matrix4x4.Identity, color, onTop);

    public void Box(Vector3 min, Vector3 max, Matrix4x4 m, Vector4 color, bool onTop = false)
    {
        Span<Vector3> c = stackalloc Vector3[8];
        for (int i = 0; i < 8; i++)
            c[i] = Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), m);
        int[] e = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };
        for (int i = 0; i < e.Length; i += 2) Line(c[e[i]], c[e[i + 1]], color, onTop);
    }

    public void SolidBox(Vector3 min, Vector3 max, Matrix4x4 m, Vector4 color, bool onTop = false)
    {
        Span<Vector3> c = stackalloc Vector3[8];
        for (int i = 0; i < 8; i++)
            c[i] = Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), m);
        Quad(c[0], c[2], c[3], c[1], color, onTop); // -Z
        Quad(c[4], c[5], c[7], c[6], color, onTop); // +Z
        Quad(c[0], c[4], c[6], c[2], color, onTop); // -X
        Quad(c[1], c[3], c[7], c[5], color, onTop); // +X
        Quad(c[0], c[1], c[5], c[4], color, onTop); // -Y
        Quad(c[2], c[6], c[7], c[3], color, onTop); // +Y
    }

    public void Circle(Vector3 center, Vector3 axisA, Vector3 axisB, float radius, Vector4 color, int segments = 32, bool onTop = false)
    {
        var prev = center + axisA * radius;
        for (int i = 1; i <= segments; i++)
        {
            float a = MathF.PI * 2 * i / segments;
            var p = center + (axisA * MathF.Cos(a) + axisB * MathF.Sin(a)) * radius;
            Line(prev, p, color, onTop);
            prev = p;
        }
    }

    public void WireSphere(Vector3 center, float radius, Vector4 color, bool onTop = false)
    {
        Circle(center, Vector3.UnitX, Vector3.UnitY, radius, color, 24, onTop);
        Circle(center, Vector3.UnitX, Vector3.UnitZ, radius, color, 24, onTop);
        Circle(center, Vector3.UnitY, Vector3.UnitZ, radius, color, 24, onTop);
    }

    /// <summary>Solid arrow (cylinder shaft + cone head) from a to b; thickness in world units.</summary>
    public void Arrow(Vector3 a, Vector3 b, float thickness, Vector4 color, bool onTop = false, bool cubeHead = false)
    {
        var dir = b - a;
        float len = dir.Length();
        if (len < 1e-6f) return;
        dir /= len;
        var side = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var side2 = Vector3.Cross(dir, side);
        float headLen = thickness * 5, headR = thickness * 2.2f;
        var shaftEnd = b - dir * headLen;
        const int seg = 10;
        for (int i = 0; i < seg; i++)
        {
            float a0 = MathF.PI * 2 * i / seg, a1 = MathF.PI * 2 * (i + 1) / seg;
            var o0 = (side * MathF.Cos(a0) + side2 * MathF.Sin(a0));
            var o1 = (side * MathF.Cos(a1) + side2 * MathF.Sin(a1));
            Quad(a + o0 * thickness * 0.5f, a + o1 * thickness * 0.5f, shaftEnd + o1 * thickness * 0.5f, shaftEnd + o0 * thickness * 0.5f, color, onTop);
            if (!cubeHead)
            {
                Triangle(shaftEnd + o0 * headR, shaftEnd + o1 * headR, b, color, onTop);
                Triangle(shaftEnd + o1 * headR, shaftEnd + o0 * headR, shaftEnd, color, onTop);
            }
        }
        if (cubeHead)
        {
            var c = b - dir * headR;
            var m = new Matrix4x4(side.X, side.Y, side.Z, 0, side2.X, side2.Y, side2.Z, 0, dir.X, dir.Y, dir.Z, 0, c.X, c.Y, c.Z, 1);
            SolidBox(new Vector3(-headR), new Vector3(headR), m, color, onTop);
        }
    }
}

/// <summary>Streams an <see cref="OverlayBatch"/> list to the GPU.</summary>
internal sealed class DynamicColorBuffer : IDisposable
{
    private readonly int _vao, _vbo;
    private int _capacity;

    public DynamicColorBuffer()
    {
        _vao = GL.GenVertexArray();
        _vbo = GL.GenBuffer();
        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 28, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, 28, 12);
        GL.BindVertexArray(0);
    }

    public void Draw(List<ColorVertex> verts, PrimitiveType type)
    {
        if (verts.Count == 0) return;
        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        var span = CollectionsMarshal.AsSpan(verts);
        int bytes = verts.Count * 28;
        if (bytes > _capacity)
        {
            _capacity = Math.Max(bytes, _capacity * 2);
            GL.BufferData(BufferTarget.ArrayBuffer, _capacity, IntPtr.Zero, BufferUsageHint.StreamDraw);
        }
        unsafe
        {
            fixed (ColorVertex* p = span) GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, bytes, (IntPtr)p);
        }
        GL.DrawArrays(type, 0, verts.Count);
    }

    public void Dispose()
    {
        GL.DeleteBuffer(_vbo);
        GL.DeleteVertexArray(_vao);
    }
}

/// <summary>Decoded RGBA8 image, top row first.</summary>
public sealed class ImageData
{
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Rgba { get; init; } = Array.Empty<byte>();
}
