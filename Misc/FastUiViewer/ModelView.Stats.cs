using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Utils;

namespace FastUi;

internal sealed partial class ModelView
{
    private string ModelStatsText = string.Empty;
    private int ModelStatsKey;

    /// <summary>Whether the model has levels of detail to pick from, for the corner level text.</summary>
    private bool HasSelectableLods;

    /// <summary>Text of the active level: "LOD: Auto (2)" while chosen by distance, "LOD: 2" when forced.</summary>
    private readonly TextRenderer.TextBuffer LodText = new("LOD: Auto (100)");

    protected override void AddOverlayText(Camera camera)
    {
        if (Node == null)
        {
            return;
        }

        if (HasSelectableLods)
        {
            var text = Node.IsAutoLod
                ? LodText.Format($"LOD: Auto ({Node.ActiveLod})")
                : LodText.Format($"LOD: {Node.ActiveLod}");
            Text!.AddTextRelative(new TextRenderer.TextRenderRequest { X = 0.005f, Y = 0.97f, Scale = 14f, Color = Color32.White, Text = text }, camera);
        }

        if (Selection.IsEmpty)
        {
            return;
        }

        var overlay = PlayingGraph is { } session ? FormatGraphDebugText(session.Graph) : GetModelStatsText().AsMemory();

        Text!.AddTextRelative(new TextRenderer.TextRenderRequest
        {
            X = 0.005f,
            Y = 0.03f,
            Scale = 14f,
            Text = overlay,
        }, camera);
    }

    /// <summary>The cached stats text, rebuilt when the level, mesh groups or materials change.</summary>
    private string GetModelStatsText()
    {
        var key = HashCode.Combine(Node!.ActiveLod, Node.RenderableMeshes.Count);

        foreach (var mesh in Node.RenderableMeshes)
        {
            key = HashCode.Combine(key, RuntimeHelpers.GetHashCode(mesh));
            key = AddMaterialsToKey(key, mesh.DrawCallsOpaque);
            key = AddMaterialsToKey(key, mesh.DrawCallsOverlay);
            key = AddMaterialsToKey(key, mesh.DrawCallsBlended);
        }

        if (key != ModelStatsKey || ModelStatsText.Length == 0)
        {
            ModelStatsKey = key;
            ModelStatsText = FormatModelStats();
        }

        return ModelStatsText;
    }

    private static int AddMaterialsToKey(int key, List<DrawCall> calls)
    {
        foreach (var call in calls)
        {
            key = HashCode.Combine(key, RuntimeHelpers.GetHashCode(call.Material));
        }

        return key;
    }

    /// <summary>Per mesh vertex, triangle, meshlet, skinning and draw call counts, with the materials in their tint colors.</summary>
    private string FormatModelStats()
    {
        var text = new StringBuilder();

        if (HasSelectableLods)
        {
            text.AppendLine(Node!.IsAutoLod
                ? string.Create(CultureInfo.InvariantCulture, $"LOD: Auto ({Node.ActiveLod})")
                : string.Create(CultureInfo.InvariantCulture, $"LOD: {Node.ActiveLod}"));
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"Mesh Count: {Node!.RenderableMeshes.Count}");

        foreach (var mesh in Node.RenderableMeshes)
        {
            var meshName = mesh.Name.Split(':')[^1];
            var size = mesh.BoundingBox.Max - mesh.BoundingBox.Min;
            var vertexTotal = 0;
            var triangleTotal = 0;
            var vertexBufferSize = 0L;
            var indexBufferSize = 0L;
            var materials = new List<string>();

            foreach (var draw in mesh.DrawCalls)
            {
                var tint = Color32.FromVector4(draw.TintColor).HexCode;
                materials.Add($"\\{tint}{Path.GetFileNameWithoutExtension(draw.Material.Material.Name)}");
                vertexTotal += (int)draw.VertexCount;
                triangleTotal += draw.IndexCount / 3;

                foreach (var buffer in draw.VertexBuffers)
                {
                    vertexBufferSize += draw.VertexCount * buffer.ElementSizeInBytes;
                }

                indexBufferSize += draw.IndexCount * draw.IndexSizeInBytes;
            }

            var ellipsis = materials.Count > 6 ? "..." : string.Empty;
            var materialList = string.Join("\\#FFFFFFFF, ", materials.Take(6)) + "\\#FFFFFFFF" + ellipsis;

            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"Mesh '{meshName}':");
            text.AppendLine(CultureInfo.InvariantCulture, $"    Vertices  : {vertexTotal:N0} | {PackageFolder.FormatSize(vertexBufferSize)}");
            text.AppendLine(CultureInfo.InvariantCulture, $"    Triangles : {triangleTotal:N0} | {PackageFolder.FormatSize(indexBufferSize)}");

            if (mesh.Meshlets.Count > 0)
            {
                var trianglesPerMeshlet = mesh.Meshlets[0].TriangleCount;

                if (trianglesPerMeshlet == 0)
                {
                    trianglesPerMeshlet = (uint)triangleTotal / (uint)mesh.Meshlets.Count;
                }

                text.AppendLine(CultureInfo.InvariantCulture, $"    Meshlets  : {mesh.Meshlets.Count:N0} | {trianglesPerMeshlet:N0} triangles each");
            }

            if (mesh.MeshBoneCount > 0)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"    Skinning  : {mesh.MeshBoneCount} bones, {mesh.BoneWeightCount} per vertex");
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"    Drawcalls : {materials.Count} ({materialList})");
            text.AppendLine(CultureInfo.InvariantCulture, $"    Size      : X: {size.X:0.##} | Y: {size.Y:0.##} | Z: {size.Z:0.##}");
        }

        return text.ToString();
    }
}
