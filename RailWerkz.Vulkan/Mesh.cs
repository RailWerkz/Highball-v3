using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;

namespace RailWerkz.Vulkan;

/// One vertex attribute: shader location, float count and byte offset; or, given a format, that (four bytes of colour, say).
public readonly record struct VertexAttribute(int Location, int Components, int Offset, VkFormat Format = VkFormat.Undefined);

/// Draws recorded and the triangles in them, counted as meshes are drawn (Mesh), for the frame statistics: whoever wants a stretch of a
/// frame's takes the counts before and after it.
public static class DrawCounts
{
    public static long Draws;
    public static long Triangles;

    internal static void Add(int vertices, int instances)
    {
        Draws++;
        Triangles += (long)vertices / 3 * instances;
    }
}

/// A device-local vertex buffer and an optional 32-bit index buffer. Pipelines take the layout and stride from here.
public sealed class Mesh : IDisposable
{
    private BufferEx _vertices;
    private BufferEx _indices;

    public int IndexCount { get; private set; }
    public int VertexCount { get; private set; }
    public int Stride { get; private set; }
    public VertexAttribute[] Layout { get; private set; } = [];

    /// later: copied at the start of the next frame (Buffers.UploadLater) instead of waiting for the GPU now.
    public static Mesh Create<T>(ReadOnlySpan<T> vertices, VertexAttribute[] layout, ReadOnlySpan<uint> indices = default, bool later = false)
        where T : unmanaged
    {
        var mesh = new Mesh
        {
            Stride = Unsafe.SizeOf<T>(),
            Layout = layout,
            VertexCount = vertices.Length,
            IndexCount = indices.Length,
        };

        BufferEx upload(ReadOnlySpan<byte> data, VkBufferUsageFlags usage, string name) =>
            later ? Buffers.UploadLater(data, usage, name) : Buffers.Upload(data, usage, name);
        mesh._vertices = upload(MemoryMarshal.AsBytes(vertices), VkBufferUsageFlags.VertexBufferBit, "mesh.vertices");
        if (!indices.IsEmpty)
            mesh._indices = upload(MemoryMarshal.AsBytes(indices), VkBufferUsageFlags.IndexBufferBit, "mesh.indices");
        return mesh;
    }

    /// The vertex input state for a pipeline drawing this layout from binding 0, and per-instance attributes from
    /// binding 1 if there are any.
    public static VertexInput Input(VertexAttribute[] layout, int stride, VertexAttribute[]? instanceLayout = null, int instanceStride = 0)
    {
        var instanced = instanceLayout is { Length: > 0 };
        var input = new VertexInput(instanced ? 2 : 1, layout.Length + (instanceLayout?.Length ?? 0)).AddBinding(0, ByteSize.Of(stride), VkVertexInputRate.Vertex);
        foreach (var a in layout)
            input.AddAttribute(a.Location, 0, Format(a), ByteSize.Of(a.Offset));
        if (instanced)
        {
            input.AddBinding(1, ByteSize.Of(instanceStride), VkVertexInputRate.Instance);
            foreach (var a in instanceLayout!)
                input.AddAttribute(a.Location, 1, Format(a), ByteSize.Of(a.Offset));
        }

        return input;
    }

    private static VkFormat Format(VertexAttribute a) => a.Format != VkFormat.Undefined ? a.Format : a.Components switch
    {
        1 => VkFormat.R32SFloat,
        2 => VkFormat.R32G32SFloat,
        3 => VkFormat.R32G32B32SFloat,
        _ => VkFormat.R32G32B32A32SFloat,
    };

    private void Bind(CommandBuffer cmd)
    {
        cmd.BindVertexBuffer(0, _vertices.VkBuffer, ByteSize.Zero);
        if (IndexCount > 0)
            cmd.BindIndexBuffer(_indices, VkIndexType.UInt32);
    }

    public void Draw(CommandBuffer cmd, int instances = 1)
    {
        Bind(cmd);
        DrawCounts.Add(IndexCount > 0 ? IndexCount : VertexCount, instances);

        if (IndexCount > 0)
            cmd.DrawIndexed(IndexCount, instances, 0, 0, 0);
        else
            cmd.Draw(VertexCount, instances, 0, 0);
    }

    /// Draws a range of its index buffer (count indices from first).
    public void DrawRange(CommandBuffer cmd, int first, int count)
    {
        Bind(cmd);
        DrawCounts.Add(count, 1);
        cmd.DrawIndexed(count, 1, first, 0, 0);
    }

    /// Draws this mesh's vertices with someone else's 32-bit index buffer (shared index lists, like the terrain's).
    /// Drawn once for each of count instances, their attributes (binding 1) read from a buffer starting at offset bytes.
    public void DrawInstances(CommandBuffer cmd, BufferEx instances, long offset, int count)
    {
        Bind(cmd);
        cmd.BindVertexBuffer(1, instances.VkBuffer, ByteSize.Of(offset));
        DrawCounts.Add(IndexCount > 0 ? IndexCount : VertexCount, count);
        if (IndexCount > 0)
            cmd.DrawIndexed(IndexCount, count, 0, 0, 0);
        else
            cmd.Draw(VertexCount, count, 0, 0);
    }

    /// A range of its index buffer (count indices from first: one level of its detail) drawn once for each of instances, their
    /// attributes (binding 1) read from a buffer starting at offset bytes.
    public void DrawInstancesRange(CommandBuffer cmd, BufferEx instances, long offset, int instanceCount, int first, int count)
    {
        Bind(cmd);
        cmd.BindVertexBuffer(1, instances.VkBuffer, ByteSize.Of(offset));
        DrawCounts.Add(count, instanceCount);
        cmd.DrawIndexed(count, instanceCount, first, 0, 0);
    }

    /// Drawn as an indexed indirect command in a buffer says (at commandOffset bytes; its instance count written on the GPU), its
    /// instances' attributes (binding 1) read from a buffer starting at offset bytes.
    public void DrawIndirect(CommandBuffer cmd, BufferEx instances, long offset, BufferEx commands, long commandOffset)
    {
        Bind(cmd);
        cmd.BindVertexBuffer(1, instances.VkBuffer, ByteSize.Of(offset));
        DrawCounts.Add(IndexCount, 0);
        cmd.DrawIndexedIndirect(commands.VkBuffer, new ByteSize64((ulong)commandOffset), 1, new ByteSize32(20u));
    }

    public void DrawWith(CommandBuffer cmd, BufferEx indices, int count)
    {
        cmd.BindVertexBuffer(0, _vertices.VkBuffer, ByteSize.Zero);
        cmd.BindIndexBuffer(indices, VkIndexType.UInt32);
        DrawCounts.Add(count, 1);
        cmd.DrawIndexed(count, 1, 0, 0, 0);
    }

    public void Dispose()
    {
        if (_vertices.IsNull())
            return;

        var vertices = _vertices;
        var indices = _indices;
        _vertices = default;
        Gpu.Defer(() =>
        {
            vertices.Dispose();
            if (!indices.IsNull())
                indices.Dispose();
        });
    }
}
