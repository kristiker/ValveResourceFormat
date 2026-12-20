using System.Globalization;
using System.Text;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

namespace FastUi;

/// <summary>
/// VCDLIST tab of a compiled scene list: the list file and its scenes beside the text of the selected one, the list
/// of scene names for the list itself and a scene's KV3 for a scene.
/// </summary>
internal sealed class ChoreoView : IResourceViewer
{
    private readonly ChoreoSceneFileData Data;
    private readonly GridView List;
    private readonly TextPane Text;
    private readonly SplitPane Split = new(560, 260, 320);

    public ChoreoView(string? fileName, ChoreoSceneFileData data, Action wake)
    {
        Data = data;
        Text = new TextPane(wake);

        var rows = new string[data.Scenes.Length + 1][];
        var listName = Path.GetFileNameWithoutExtension(fileName) + ".vcdlist";
        rows[0] = [listName, data.Version.ToString(CultureInfo.InvariantCulture), string.Empty, string.Empty, string.Empty];

        for (var i = 0; i < data.Scenes.Length; i++)
        {
            var scene = data.Scenes[i];
            rows[i + 1] =
            [
                scene.Name ?? string.Empty,
                scene.Version.ToString(CultureInfo.InvariantCulture),
                FormatMilliseconds(scene.Duration),
                FormatMilliseconds(scene.SoundDuration),
                scene.HasSounds ? "Yes" : "No",
            ];
        }

        List = new GridView(TabName, ["Name", "Version", "Duration (s)", "Sound duration (s)", "Has sounds"], [3, 0.7f, 1, 1.2f, 0.8f], rows)
        {
            SelectionChanged = Show,
        };
        List.Select(0);
    }

    public string TabName => "VCDLIST";

    public bool IsReady => Text.IsReady;

    private static string FormatMilliseconds(int milliseconds) => (milliseconds / 1000f).ToString("0.000", CultureInfo.InvariantCulture);

    private void Show(int row)
    {
        if (row == 0)
        {
            Text.Show(SceneNames);
            return;
        }

        var scene = Data.Scenes[row - 1];
        Text.Show(() => scene.ToKeyValues().ToKV3String());
    }

    private string SceneNames()
    {
        var builder = new StringBuilder();

        foreach (var scene in Data.Scenes)
        {
            builder.AppendLine(scene.Name);
        }

        return builder.ToString();
    }

    public void Build(Ui ui)
    {
        using var row = ui.Node().Expand().Enter();

        using (ui.Node().Width(Split.Width).ExpandHeight().Enter())
        {
            List.Build(ui);
        }

        Split.BuildSplitter(ui);

        using var text = ui.Node().Expand().Enter();
        Text.Build(ui);
    }

    public void Dispose()
    {
        List.Dispose();
    }
}
