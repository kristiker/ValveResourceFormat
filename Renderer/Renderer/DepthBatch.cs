using OpenTK.Graphics.OpenGL;

namespace ValveResourceFormat.Renderer;

/// <summary>
/// Aggregates whose depth goes in one multidraw: they share vertex and index buffers and only differ in material
/// data that the shared depth only shader does not read. Their indirect commands follow each other.
/// </summary>
/// <param name="drawCall">A draw call of one of the aggregates, for its vertex array and render state.</param>
/// <param name="firstCommand">Index of the first indirect command of the batch.</param>
internal sealed class DepthBatch(DrawCall drawCall, int firstCommand)
{
    /// <summary>What the aggregates of a batch have in common.</summary>
    public readonly record struct Key(int VertexBuffer, int IndexBuffer, DrawElementsType IndexType, RenderState State);

    public DrawCall DrawCall { get; } = drawCall;

    public int FirstCommand { get; } = firstCommand;

    public int CommandCount { get; set; }

    /// <summary>Gets the batch an aggregate belongs to, or <see langword="null"/> when its material takes part in its depth.</summary>
    public static Key? GetKey(SceneAggregate aggregate)
    {
        // The multidraw of an aggregate takes everything but the index range from its first draw call
        var drawCall = aggregate.RenderMesh.DrawCallsOpaque[0];
        var material = drawCall.Material;

        if (material.VertexAnimation || material.IsAlphaTest || !material.CanPrimeDepth)
        {
            return null;
        }

        return new Key(drawCall.VertexBuffers[0].Handle, drawCall.IndexBuffer.Handle, drawCall.IndexType, material.ComposeRenderState(default));
    }
}
