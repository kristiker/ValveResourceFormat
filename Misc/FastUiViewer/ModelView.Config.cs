using ValveKeyValue;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes.ModelData;

namespace FastUi;

/// <summary>Source 2 Viewer's Model Config section: a config, the choices of its picks, and rerolling random ones.</summary>
internal sealed partial class ModelView
{
    private const string NoModelConfig = "(none)";

    /// <summary>A pick the config reached, as a dropdown; random picks start with a "Random" option.</summary>
    private sealed record PickRow(string StateKey, string[] Options, int Selected, bool IsRandom, string[] Choices);

    /// <summary>Config choices for the sidebar, published by the render thread after each evaluation.</summary>
    private sealed record ConfigState(PickRow[] Picks, bool CanReroll, HashSet<string> ActiveMeshGroups, string? MaterialGroup);

    // Render thread state
    private string? ConfigName;
    private ModelConfigResult? ConfigResult;
    private readonly List<ModelSceneNode> ConfigNodes = [];
    private readonly Dictionary<string, KVObject> PickedChoices = [];
    private readonly Dictionary<string, int> RolledChoices = [];
    private HashSet<string> DefaultMeshGroups = [];

    // UI thread state
    private string[] ConfigNames = [];
    private int ConfigIndex;
    private bool ConfigOpen;
    private volatile ConfigState? PublishedConfig;
    private ConfigState? ShownConfig;
    private int[] PickSelections = [];
    private bool[] PickOpen = [];

    /// <summary>Lists the configs and applies the spawn config, on the render thread while loading.</summary>
    private void LoadModelConfigs()
    {
        var configs = model.Configs;

        if (configs.Configs.Count == 0)
        {
            return;
        }

        ConfigNames = [.. configs.Configs
            .Where(static config => config.IsTopLevel)
            .OrderBy(static config => config.Name != ModelConfigList.SpawnConfigName)
            .Select(static config => config.Name), NoModelConfig];

        DefaultMeshGroups = [.. Node!.GetActiveMeshGroups()];
        ConfigName = configs.Find(ModelConfigList.SpawnConfigName)?.Name;
        ConfigIndex = ConfigName == null ? ConfigNames.Length - 1 : Array.IndexOf(ConfigNames, ConfigName);
        ApplyModelConfig();
    }

    private void ApplyModelConfig()
    {
        var node = Node!;

        foreach (var configNode in ConfigNodes)
        {
            Scene.Remove(configNode, dynamic: true);
            configNode.Delete();
        }

        ConfigNodes.Clear();
        node.Tint = Vector3.One;

        // What the previous config set goes back to the model's own, while what the user set that it did not stays
        if (ConfigResult != null)
        {
            if (ConfigResult.MaterialGroup != null && node.GetMaterialGroups().FirstOrDefault() is { } defaultMaterialGroup)
            {
                node.SetMaterialGroup(defaultMaterialGroup);
            }

            foreach (var choice in node.GetBodyGroupChoices().ToList())
            {
                if (DefaultMeshGroups.Contains(choice.MeshGroup) && ConfigResult.BodyGroups.Keys.Contains(choice.BodyGroup, StringComparer.OrdinalIgnoreCase))
                {
                    node.SetBodyGroupChoice(choice);
                }
            }
        }

        var state = new KVObject();

        foreach (var (key, choice) in RolledChoices)
        {
            state[key] = choice;
        }

        foreach (var (key, choice) in PickedChoices)
        {
            state[key] = choice;
        }

        ConfigResult = ConfigName == null ? null : model.Configs.Evaluate(ConfigName, state, Random.Shared);

        if (ConfigResult != null)
        {
            foreach (var configNode in node.ApplyConfig(ConfigResult, Vector3.One))
            {
                Scene.Add(configNode, dynamic: true);
                ConfigNodes.Add(configNode);
            }

            foreach (var (pick, choice) in ConfigResult.Picks)
            {
                if (pick is ModelConfigRandomPick && !PickedChoices.ContainsKey(pick.StateKey))
                {
                    RolledChoices[pick.StateKey] = choice;
                }
            }
        }

        PublishConfig();
    }

    /// <summary>Publishes a dropdown for each pick the config reaches, in the order it reaches them.</summary>
    private void PublishConfig()
    {
        var reached = (ConfigResult?.Picks ?? []).DistinctBy(static pick => pick.Pick.StateKey).ToList();
        var rows = new PickRow[reached.Count];
        var canReroll = false;

        for (var i = 0; i < rows.Length; i++)
        {
            var (pick, choice) = reached[i];

            if (pick is ModelConfigRandomPick randomPick)
            {
                var picked = PickedChoices.ContainsKey(pick.StateKey);
                canReroll |= !picked;
                var selected = picked ? choice + 1 : 0;
                rows[i] = new PickRow(pick.StateKey, [$"Random ({randomPick.Choices[choice]})", .. randomPick.Choices], selected, true, [.. randomPick.Choices]);
            }
            else if (pick is ModelConfigUserPick userPick)
            {
                rows[i] = new PickRow(pick.StateKey, [.. userPick.Choices], choice, false, [.. userPick.Choices]);
            }
            else
            {
                rows[i] = new PickRow(pick.StateKey, [], 0, false, []);
            }
        }

        PublishedConfig = new ConfigState(rows, canReroll, [.. Node!.GetActiveMeshGroups()], Node.ActiveMaterialGroup);
        Thread.WakeUi();
    }

    private void BuildModelConfig(Ui ui, Choices choices)
    {
        if (ConfigNames.Length == 0)
        {
            return;
        }

        if (PublishedConfig is { } published && published != ShownConfig)
        {
            ShowConfig(published, choices);
        }

        using var section = Sidebar.Section(ui, "MODEL CONFIG");

        if (Sidebar.Dropdown(ui, "Config", ConfigNames, ref ConfigIndex, ref ConfigOpen))
        {
            string? name = ConfigIndex == ConfigNames.Length - 1 ? null : ConfigNames[ConfigIndex];
            Post(() =>
            {
                ConfigName = name;
                ApplyModelConfig();
            });
        }

        if (ShownConfig is not { } config)
        {
            return;
        }

        for (var i = 0; i < config.Picks.Length; i++)
        {
            using var id = ui.PushId(i);
            var row = config.Picks[i];

            if (row.Options.Length > 0 && Sidebar.Dropdown(ui, row.StateKey, row.Options, ref PickSelections[i], ref PickOpen[i]))
            {
                var picked = row;
                var selection = PickSelections[i];
                Post(() => SetPick(picked, selection));
            }
        }

        if (config.CanReroll && Sidebar.Button(ui, "Reroll"))
        {
            Post(() =>
            {
                RolledChoices.Clear();
                ApplyModelConfig();
            });
        }
    }

    /// <summary>Shows a new evaluation: its picks, and the mesh and material groups it chose in the model section.</summary>
    private void ShowConfig(ConfigState config, Choices choices)
    {
        ShownConfig = config;
        PickSelections = [.. config.Picks.Select(static row => row.Selected)];
        PickOpen = new bool[config.Picks.Length];

        for (var i = 0; i < choices.MeshGroups.Length; i++)
        {
            choices.ActiveMeshGroups[i] = config.ActiveMeshGroups.Contains(choices.MeshGroups[i]);
        }

        foreach (var group in choices.BodyGroups)
        {
            var selected = Array.FindIndex(group.MeshGroups, config.ActiveMeshGroups.Contains);
            group.Selected = Math.Max(0, selected);
        }

        if (config.MaterialGroup != null)
        {
            MaterialGroup = Math.Max(0, Array.IndexOf(choices.MaterialGroups, config.MaterialGroup));
        }
    }

    private void SetPick(PickRow row, int selection)
    {
        if (!row.IsRandom)
        {
            PickedChoices[row.StateKey] = row.Choices[selection];
        }
        else if (selection > 0)
        {
            PickedChoices[row.StateKey] = selection - 1;
        }
        else
        {
            PickedChoices.Remove(row.StateKey);
        }

        ApplyModelConfig();
    }
}
