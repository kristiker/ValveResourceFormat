using OpenTK.Graphics.OpenGL;

namespace ValveResourceFormat.Renderer;

/// <summary>A vertex or index buffer that holds several meshes, deleted with the last of them.</summary>
internal sealed class SharedMeshBuffer
{
    private int meshes;

    public int Handle { get; }

    public SharedMeshBuffer(string name, long size)
    {
        Handle = GraphicsDevice.CreateBuffer(name);
        GL.NamedBufferStorage(Handle, (int)size, 0, BufferStorageFlags.None);
    }

    /// <summary>Takes in the buffer of a mesh, which is deleted.</summary>
    public void Add(int buffer, int offset, int size)
    {
        GL.CopyNamedBufferSubData(buffer, Handle, 0, offset, size);
        GraphicsDevice.DeleteBuffer(buffer);
        meshes++;
    }

    /// <summary>Takes one mesh out, deleting the buffer when it was the last one.</summary>
    /// <returns>Whether the buffer was deleted.</returns>
    public bool Remove()
    {
        if (--meshes > 0)
        {
            return false;
        }

        GraphicsDevice.DeleteBuffer(Handle);
        return true;
    }
}
