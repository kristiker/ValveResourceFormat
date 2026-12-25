using System.Linq;
using System.Text;
using OpenTK.Graphics.OpenGL;

namespace ValveResourceFormat.Renderer;

public partial class GPUMeshBufferCache
{
    // Larger buffers are split, as a size is an int and the driver has to find the memory in one piece
    private const long MaxSharedBufferSize = 512L * 1024 * 1024;

    /// <summary>
    /// Moves the meshes into buffers they share, one set per vertex layout and index size, so that draws of different
    /// meshes need no vertex array change between them and can go in one multidraw. Meshes that already share
    /// buffers, or whose draws do not all bind the same streams, stay as they are.
    /// </summary>
    /// <param name="meshes">The meshes to move. Their draw calls are updated.</param>
    internal void MergeBuffers(IEnumerable<RenderableMesh> meshes)
    {
        var groups = meshes
            .Distinct()
            .Where(CanMerge)
            .GroupBy(static mesh => GetLayoutKey(mesh.Buffers!))
            .Where(static group => group.Skip(1).Any());

        var freed = new HashSet<int>();

        foreach (var group in groups)
        {
            var members = group.ToList();

            for (var start = 0; start < members.Count;)
            {
                var size = 0L;
                var end = start;

                while (end < members.Count && (end == start || size + GetSize(members[end]) <= MaxSharedBufferSize))
                {
                    size += GetSize(members[end++]);
                }

                Merge(members[start..end], freed);
                start = end;
            }
        }

        if (freed.Count > 0)
        {
            DeleteVertexArrayObjects(key => freed.Contains(key.IndexBuffer) || key.VertexBuffers.Any(freed.Contains));
        }
    }

    // All streams of a draw take the same base vertex, so they have to move by the same number of vertices.
    // Draws of skinned meshes may read a buffer differently than its layout says.
    private static bool CanMerge(RenderableMesh mesh)
    {
        if (mesh.Skinning != MeshSkinning.None || mesh.Buffers is not { CanMerge: true } buffers)
        {
            return false;
        }

        var streams = buffers.Layout.VertexBuffers;

        return streams.All(stream => stream.ElementCount == streams[0].ElementCount)
            && mesh.DrawCalls.All(drawCall => drawCall.VertexBuffers.Length == streams.Count
                && drawCall.VertexBuffers.Index().All(static stream => stream.Item.BufferIndex == stream.Index));
    }

    private static long GetSize(RenderableMesh mesh)
        => mesh.Buffers!.Layout.VertexBuffers.Sum(static stream => stream.TotalSizeInBytes)
            + mesh.Buffers.Layout.IndexBuffers[0].TotalSizeInBytes;

    // The vertex array cache only compares handles, so everything that shapes a vertex array is in the key
    private static string GetLayoutKey(GPUMeshBuffers buffers)
    {
        var key = new StringBuilder();
        key.Append(buffers.Layout.IndexBuffers[0].ElementSizeInBytes);

        foreach (var stream in buffers.Layout.VertexBuffers)
        {
            key.Append('/').Append(stream.ElementSizeInBytes);

            foreach (var field in stream.InputLayoutFields)
            {
                key.Append('|').Append(field.SemanticName).Append(field.SemanticIndex).Append(',').Append(field.Format).Append(',').Append(field.Offset);
            }
        }

        return key.ToString();
    }

    private static void Merge(List<RenderableMesh> meshes, HashSet<int> freed)
    {
        var layout = meshes[0].Buffers!.Layout;
        var vertexCount = meshes.Sum(static mesh => mesh.Buffers!.Layout.VertexBuffers[0].ElementCount);
        var indexCount = meshes.Sum(static mesh => mesh.Buffers!.Layout.IndexBuffers[0].ElementCount);

        var vertexBuffers = layout.VertexBuffers.Select(stream => new SharedMeshBuffer("Shared VB", vertexCount * stream.ElementSizeInBytes)).ToArray();
        var indexBuffer = new SharedMeshBuffer("Shared IB", indexCount * layout.IndexBuffers[0].ElementSizeInBytes);

        var firstVertex = 0;
        var firstIndex = 0;

        foreach (var mesh in meshes)
        {
            var buffers = mesh.Buffers!;

            freed.UnionWith(buffers.VertexBuffers);
            freed.UnionWith(buffers.IndexBuffers);

            buffers.MoveTo(vertexBuffers, firstVertex, indexBuffer, firstIndex);

            foreach (var drawCall in mesh.DrawCalls)
            {
                drawCall.MoveToSharedBuffers(buffers);
            }

            firstVertex += (int)buffers.Layout.VertexBuffers[0].ElementCount;
            firstIndex += (int)buffers.Layout.IndexBuffers[0].ElementCount;
        }
    }
}
