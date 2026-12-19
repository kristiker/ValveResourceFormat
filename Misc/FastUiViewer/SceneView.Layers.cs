using ValveResourceFormat.Renderer;

namespace FastUi;

/// <summary>The scene's layers as checkboxes, indented by the slashes in their names.</summary>
internal abstract partial class SceneView
{
    /// <summary>Layers listed in the sidebar, built on the render thread once the scene is loaded.</summary>
    private sealed record LayerList(WorldLayer[] Layers, string[] Labels, float[] Indents, bool[] Enabled);

    private volatile LayerList? Layers;

    // Layers and choices last applied, on the render thread, for reapplying when tools are shown or hidden
    private WorldLayer[] AppliedLayers = [];
    private bool[] AppliedEnabled = [];

    /// <summary>
    /// Lists the layers the scene's nodes are on, plus <paramref name="extra"/>, and applies which start enabled.
    /// Call at the end of <see cref="LoadScene"/>. Layers that have no nodes yet stay enabled and unlisted.
    /// </summary>
    /// <param name="enabledByDefault">Whether a layer starts enabled, given its index in the sorted list.</param>
    protected void ListLayers(Func<WorldLayer, int, bool> enabledByDefault, params ReadOnlySpan<WorldLayer> extra)
    {
        var found = Scene.AllNodes.SelectMany(static node => node.Layers).Where(static layer => !layer.IsInternal).Distinct().ToList();

        if (found.Count == 0)
        {
            return;
        }

        found.AddRange(extra);

        var listed = found.Distinct().OrderBy(static layer => layer.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var enabled = new bool[listed.Length];

        for (var i = 0; i < listed.Length; i++)
        {
            enabled[i] = enabledByDefault(listed[i], i);
        }

        ApplyLayers(listed, enabled);

        Layers = new LayerList(
            listed,
            [.. listed.Select(static layer => layer.Name[(layer.Name.LastIndexOf('/') + 1)..])],
            [.. listed.Select(static layer => layer.Name.Count(static c => c == '/') * 16f)],
            enabled);
    }

    private void ApplyLayers(WorldLayer[] layers, bool[] enabled)
    {
        AppliedLayers = layers;
        AppliedEnabled = enabled;

        foreach (var scene in Renderer.Scenes)
        {
            for (var i = 0; i < layers.Length; i++)
            {
                var shown = enabled[i] && (Tools.ShowTools || !layers[i].IsToolsOnly);
                scene.SetLayersEnabled([layers[i]], shown);
            }
        }
    }

    private void ReapplyLayers() => ApplyLayers(AppliedLayers, AppliedEnabled);

    /// <summary>Builds the layer checkboxes under <paramref name="title"/>, if the scene has layers.</summary>
    protected void BuildLayers(Ui ui, string title)
    {
        if (Layers is not { } list)
        {
            return;
        }

        using var section = Sidebar.Section(ui, title);

        for (var i = 0; i < list.Layers.Length; i++)
        {
            using var id = ui.PushId(i);
            using var row = ui.Node().ExpandWidth().PaddingLeft(list.Indents[i]).Enter();

            if (Sidebar.Checkbox(ui, list.Labels[i], ref list.Enabled[i]))
            {
                var enabled = (bool[])list.Enabled.Clone();
                Post(() => ApplyLayers(list.Layers, enabled));
            }
        }
    }
}
