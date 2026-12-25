using System.Linq;
using ValveResourceFormat.Blocks;

namespace ValveResourceFormat.Renderer
{
    /// <summary>
    /// GPU vertex and index buffers created from <see cref="VBIB"/> mesh data.
    /// </summary>
    public class GPUMeshBuffers
    {
        /// <summary>Gets the OpenGL handles for each uploaded vertex buffer.</summary>
        public int[] VertexBuffers { get; private set; }

        /// <summary>Gets the OpenGL handles for each uploaded index buffer.</summary>
        public int[] IndexBuffers { get; private set; }

        /// <summary>Gets the VBIB of the uploaded buffers.</summary>
        public VBIB Layout { get; }

        /// <summary>Uploads all vertex and index buffers from the provided <see cref="VBIB"/> to the GPU.</summary>
        /// <param name="vbib">Source vertex and index buffer data.</param>
        /// <param name="name">Mesh name used to label the buffers.</param>
        public GPUMeshBuffers(VBIB vbib, string name)
        {
            // Holds only the buffer layouts, so the source resource can be freed once uploaded
            Layout = new VBIB { Resource = null! };
            VertexBuffers = new int[vbib.VertexBuffers.Count];

            for (var i = 0; i < vbib.VertexBuffers.Count; i++)
            {
                var buffer = vbib.VertexBuffers[i];
                VertexBuffers[i] = GraphicsDevice.CreateBuffer($"{name} VB {i}", buffer.Data.AsSpan(0, (int)buffer.TotalSizeInBytes), BufferUsage.Static);
                Layout.VertexBuffers.Add(buffer with { Data = [] });
            }

            IndexBuffers = new int[vbib.IndexBuffers.Count];

            for (var i = 0; i < vbib.IndexBuffers.Count; i++)
            {
                var buffer = vbib.IndexBuffers[i];
                IndexBuffers[i] = GraphicsDevice.CreateBuffer($"{name} IB {i}", buffer.Data.AsSpan(0, (int)buffer.TotalSizeInBytes), BufferUsage.Static);
                Layout.IndexBuffers.Add(buffer with { Data = [] });
            }
        }

        /// <summary>Gets or sets how many meshes were created from these buffers.</summary>
        internal int Users { get; set; }

        /// <summary>Gets whether the buffers can move into shared ones: one mesh uses them and they are not in shared ones yet.</summary>
        internal bool CanMerge => Users == 1 && sharedVertexBuffers == null && IndexBuffers.Length == 1 && Layout.IndexBuffers[0].ElementCount > 0
            && VertexBuffers.Length > 0 && Layout.VertexBuffers[0].ElementCount > 0;

        private SharedMeshBuffer[]? sharedVertexBuffers;
        private SharedMeshBuffer? sharedIndexBuffer;

        /// <summary>Gets the first vertex of the mesh within its buffers, not zero when it shares them.</summary>
        internal int FirstVertex { get; private set; }

        /// <summary>Gets the first index of the mesh within its buffer, not zero when it shares it.</summary>
        internal int FirstIndex { get; private set; }

        /// <summary>Moves the mesh into buffers it shares with others.</summary>
        internal void MoveTo(SharedMeshBuffer[] vertexBuffers, int firstVertex, SharedMeshBuffer indexBuffer, int firstIndex)
        {
            for (var i = 0; i < vertexBuffers.Length; i++)
            {
                var stream = Layout.VertexBuffers[i];
                vertexBuffers[i].Add(VertexBuffers[i], firstVertex * (int)stream.ElementSizeInBytes, (int)stream.TotalSizeInBytes);
                VertexBuffers[i] = vertexBuffers[i].Handle;
            }

            var indices = Layout.IndexBuffers[0];
            indexBuffer.Add(IndexBuffers[0], firstIndex * (int)indices.ElementSizeInBytes, (int)indices.TotalSizeInBytes);
            IndexBuffers[0] = indexBuffer.Handle;

            sharedVertexBuffers = vertexBuffers;
            sharedIndexBuffer = indexBuffer;
            FirstVertex = firstVertex;
            FirstIndex = firstIndex;
        }

        /// <summary>Deletes all GPU vertex and index buffers. A buffer shared with other meshes goes with the last of them.</summary>
        public void Delete() => DeleteBuffers();

        /// <inheritdoc cref="Delete"/>
        /// <returns>The handles that were deleted.</returns>
        internal int[] DeleteBuffers()
        {
            if (sharedVertexBuffers != null && sharedIndexBuffer != null)
            {
                return [.. sharedVertexBuffers.Append(sharedIndexBuffer).Where(static buffer => buffer.Remove()).Select(static buffer => buffer.Handle)];
            }

            int[] handles = [.. VertexBuffers, .. IndexBuffers];

            foreach (var handle in handles)
            {
                GraphicsDevice.DeleteBuffer(handle);
            }

            return handles;
        }
    }
}
