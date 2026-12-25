using System.Globalization;
using System.Linq;
using System.Text;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Materials;
using ValveResourceFormat.Renderer.Particles;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.Renderer.Utils;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// A material on a preview mesh, with its parameters editable live, a render color and the shader to open, as Source 2
/// Viewer's material viewer shows it.
/// </summary>
internal sealed class MaterialView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    private const float QuadSize = 32;

    // Cable shaders only draw particle cables, so their materials are previewed on this effect instead of a mesh
    private const string CablePreviewEffect = "particles/dev/dev_cables_preview.vpcf";
    private const float CableSettleTime = 1f;

    private enum PreviewObject
    {
        Quad,
        Sphere,
        CustomModel,
        Cable,
    }

    private enum ParamKind
    {
        Float,
        Int,
        Bool,
        Vector,
        Color,
    }

    /// <summary>A material parameter; parameters the shader does not have are shown but not editable.</summary>
    private sealed class ParamRow(string key, string name, ParamKind kind, bool editable, int count, float[] min, float[] max, float[] values)
    {
        public string Key => key;
        public string Name => name;

        /// <summary>Group within the heading, as the shader declares it, or empty.</summary>
        public string Group { get; init; } = string.Empty;
        public ParamKind Kind => kind;
        public bool Editable => editable;
        public int Count => count;
        public float[] Values => values;
        public string[] Texts { get; } = [.. values.Select(FormatValue)];
        public bool Checked = values[0] != 0;

        /// <summary>Slider and number field of a float or integer.</summary>
        public RangeValue? Range { get; } = kind is ParamKind.Float or ParamKind.Int ? new RangeValue(min[0], max[0], values[0], kind == ParamKind.Int) : null;

        public ColorPicker? Picker { get; } = kind == ParamKind.Color ? new ColorPicker(new Vector3(values[0], values[1], values[2])) : null;

    }

    private sealed record ParamGroup(string Heading, ParamRow[] Rows);

    private sealed record LoadedMaterial(string ShaderName, string? ShaderPath, string[] PreviewNames, int Preview, ParamGroup[] Groups);

    // Render thread state
    private readonly Dictionary<PreviewObject, SceneNode> PreviewNodes = [];
    private PreviewObject CurrentPreview = PreviewObject.Quad;
    private RenderMaterial? RenderMaterial;
    private RenderMaterial? PreviewMaterial;
    private float CableFrameDelay = -1;

    // UI thread state
    private volatile LoadedMaterial? Loaded;
    private int PreviewIndex = -1;
    private bool PreviewOpen;
    private readonly ColorPicker RenderColor = new(Vector3.One);

    public override string TabName => "MATERIAL";

    protected override float SidebarWidth => 420;

    /// <summary>Called to open the shader's features file.</summary>
    public Action<string>? OpenFile { get; init; }

    protected override bool ShowsSceneControls => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        var material = Renderer.RendererContext.MaterialLoader.LoadMaterial(resource, Scene.RenderAttributes);
        material.Shader.EnsureLoaded();

        // Render without trying to overlay on empty space
        material.IsOverlay = false;
        RenderMaterial = material;

        if (material.ShaderName == "cables.vfx" && fileLoader.LoadFileCompiled(CablePreviewEffect)?.DataBlock is ParticleSystem cablePreview)
        {
            // Without the endcap, which would decay the cable as soon as it has been emitted
            var cableNode = new ParticleSceneNode(Scene, cablePreview, preview: true)
            {
                PlaybackMode = ParticlePlaybackMode.Normal,
            };
            cableNode.SetMaterialOverride(material);
            Scene.Add(cableNode, true);
            PreviewNodes[PreviewObject.Cable] = cableNode;
            CurrentPreview = PreviewObject.Cable;
            CableFrameDelay = CableSettleTime;
        }
        else
        {
            AddMeshPreviews(fileLoader, material);
        }

        Scene.LightingInfo.SetSunDirectionFromAngles(new Vector3(19, 196, 0));
        PlayerInput.OrbitModeAlways = true;

        var shader = fileLoader.LoadShader(material.Material.ShaderName);

        // Mesh previews may draw with their own copy of the material, so edit that one
        PreviewMaterial = material;

        if (PreviewNodes[CurrentPreview] is MeshCollectionNode meshNode)
        {
            var mesh = meshNode.RenderableMeshes[0];
            PreviewMaterial = mesh.DrawCallsOpaque.Concat(mesh.DrawCallsBlended).First().Material;
        }

        var previews = Enum.GetValues<PreviewObject>().Where(PreviewNodes.ContainsKey).ToArray();
        Loaded = new LoadedMaterial(
            material.Material.ShaderName,
            FindShaderPath(fileLoader, shader, material.Material.ShaderName),
            [.. previews.Select(static preview => preview.ToString())],
            Array.IndexOf(previews, CurrentPreview),
            ListParameters(PreviewMaterial, shader));
    }

    private void AddMeshPreviews(GameFileLoader fileLoader, RenderMaterial material)
    {
        var quad = MeshSceneNode.CreateMaterialPreviewQuad(Scene, material, new Vector2(QuadSize));
        quad.Transform = Matrix4x4.CreateRotationZ(float.DegreesToRadians(90f));

        if (!material.IsCs2Water)
        {
            quad.Transform *= Matrix4x4.CreateRotationY(float.DegreesToRadians(90f));
        }

        Scene.Add(quad, false);
        PreviewNodes[PreviewObject.Quad] = quad;

        var sphere = MeshSceneNode.CreateMaterialPreviewSphere(Scene, material, 8f);
        sphere.Visible = false;
        Scene.Add(sphere, false);
        PreviewNodes[PreviewObject.Sphere] = sphere;

        if (resource.DataBlock is not Material data
            || !data.StringAttributes.TryGetValue("PreviewModel", out var previewModel)
            || fileLoader.LoadFileCompiled(previewModel)?.DataBlock is not Model model)
        {
            return;
        }

        var customModel = new ModelSceneNode(Scene, model);

        foreach (var renderable in customModel.RenderableMeshes)
        {
            renderable.SetMaterialForMaterialViewer(resource);
        }

        Scene.Add(customModel, false);
        PreviewNodes[PreviewObject.CustomModel] = customModel;
        quad.Visible = false;
        CurrentPreview = PreviewObject.CustomModel;
    }

    /// <summary>Link to the shader's features file, in the shader package loading it mounted.</summary>
    private static string? FindShaderPath(GameFileLoader fileLoader, ShaderCollection shader, string shaderName)
    {
        if (shader.Features is not { } features)
        {
            return null;
        }

        var fileName = ShaderUtilHelpers.ComputeVCSFileName(shaderName, VcsProgramType.Features, features.VcsPlatformType, features.VcsShaderModelType);
        var (pathOnDisk, package, entry) = fileLoader.FindFile("shaders/vfx/" + fileName, logNotFound: false);

        if (pathOnDisk != null)
        {
            return pathOnDisk;
        }

        if (package is null or NestedPackage || entry == null)
        {
            return null;
        }

        return VpkLink.Create([PackageTree.FilePath(package), entry.GetFullPath()]);
    }

    /// <summary>Parameters of the material and its shader, grouped under the headings the shader declares.</summary>
    private static ParamGroup[] ListParameters(RenderMaterial material, ShaderCollection shader)
    {
        var shaderParams = material.Shader.Default;
        var names = new HashSet<string>(material.FloatParams.Keys);
        names.UnionWith(material.IntParams.Keys);
        names.UnionWith(material.VectorParams.Keys);
        names.UnionWith(shaderParams.FloatParams.Keys);
        names.UnionWith(shaderParams.IntParams.Keys);
        names.UnionWith(shaderParams.VectorParams.Keys);

        var descriptions = new Dictionary<string, VfxVariableDescription>();

        if (shader.Features != null)
        {
            foreach (var description in shader.Features.VariableDescriptions)
            {
                descriptions[description.Name] = description;
            }
        }

        var rows = new List<(ParamRow Row, VfxVariableDescription? Description)>();

        foreach (var name in names)
        {
            var inMaterial = material.FloatParams.ContainsKey(name) || material.IntParams.ContainsKey(name) || material.VectorParams.ContainsKey(name);
            var inShader = shaderParams.FloatParams.ContainsKey(name) || shaderParams.IntParams.ContainsKey(name) || shaderParams.VectorParams.ContainsKey(name);
            var description = descriptions.GetValueOrDefault(name);

            // Parameters only the shader has are listed when its features describe them
            if (!inMaterial && descriptions.Count > 0 && description == null)
            {
                continue;
            }

            if (CreateRow(material, shaderParams, name, inShader, description) is { } row)
            {
                rows.Add((row, description));
            }
        }

        return [.. rows
            .OrderBy(static p => p.Description?.UiGroup.Heading)
            .ThenBy(static p => p.Description?.UiGroup.HeadingOrder)
            .ThenBy(static p => p.Description?.UiGroup.Group)
            .ThenBy(static p => p.Description?.UiGroup.GroupOrder)
            .ThenBy(static p => p.Description?.UiGroup.VariableOrder)
            .ThenBy(static p => p.Row.Key)
            .GroupBy(static p => p.Description?.UiGroup.Heading ?? string.Empty)
            .Select(static group => new ParamGroup(FormatHeading(group.Key), [.. group.Select(static p => p.Row)]))];
    }

    private static ParamRow? CreateRow(RenderMaterial material, RenderMaterial shaderParams, string name, bool editable, VfxVariableDescription? description)
    {
        var displayName = NormalizeParameterName(name);
        var group = description?.UiGroup.Group ?? string.Empty;

        if (material.FloatParams.TryGetValue(name, out var floatValue) || shaderParams.FloatParams.TryGetValue(name, out floatValue))
        {
            var (min, max) = FloatRange(description, floatValue);
            return new ParamRow(name, displayName, ParamKind.Float, editable, 1, [min], [max], [floatValue]) { Group = group };
        }

        if (material.IntParams.TryGetValue(name, out var intValue) || shaderParams.IntParams.TryGetValue(name, out intValue))
        {
            var value = (int)intValue;

            if (material.Shader.IsBooleanParameter(name) || (name.StartsWith("F_", StringComparison.OrdinalIgnoreCase) && value is 0 or 1))
            {
                return new ParamRow(name, displayName, ParamKind.Bool, editable, 1, [], [], [value]) { Group = group };
            }

            var min = description?.IntMins[0] ?? Math.Min(value, 0);
            var max = description?.IntMaxs[0] ?? Math.Max(value, 1);

            if (min > max)
            {
                min = Math.Min(value, 0);
                max = Math.Max(value, 1);
            }

            return new ParamRow(name, displayName, ParamKind.Int, editable, 1, [min], [Math.Max(max, min + 1)], [Math.Clamp(value, min, max)]) { Group = group };
        }

        if (!material.VectorParams.TryGetValue(name, out var vector) && !shaderParams.VectorParams.TryGetValue(name, out vector))
        {
            return null;
        }

        if (description?.UiType == UiType.Color)
        {
            return new ParamRow(name, displayName, ParamKind.Color, editable, 3, [], [], [vector.X, vector.Y, vector.Z, 1]) { Group = group };
        }

        var count = Math.Clamp(material.Shader.GetRegisterSize(name), 1, 4);
        return new ParamRow(name, displayName, ParamKind.Vector, editable, count, [], [], [vector.X, vector.Y, vector.Z, vector.W]) { Group = group };
    }

    /// <summary>Slider range of a float, widened to include its value; an unusable range starts at 0 to 1.</summary>
    private static (float Min, float Max) FloatRange(VfxVariableDescription? description, float value)
    {
        var min = description?.FloatMins[0] ?? 0f;
        var max = description?.FloatMaxs[0] ?? 1f;

        if (!(min < max) || !float.IsFinite(max - min))
        {
            min = 0f;
            max = 1f;
        }

        return (MathF.Min(min, value), MathF.Max(max, value));
    }

    private static string FormatValue(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FormatHeading(string heading) => heading.ToUpperInvariant();

    private static string NormalizeParameterName(string name)
    {
        // Feature flags are all uppercase, split by underscores
        if (name.StartsWith("F_", StringComparison.Ordinal))
        {
            return name[2..].Replace('_', ' ');
        }

        var span = name.AsSpan();

        foreach (var prefix in VfxVariableDescription.TypePrefixes)
        {
            if (span.StartsWith(prefix))
            {
                span = span[prefix.Length..];
                break;
            }
        }

        var result = new StringBuilder();

        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];

            if (c == '_')
            {
                result.Append(' ');
            }
            else if (char.IsUpper(c) && i > 0 && result.Length > 0 && char.IsLower(span[i - 1]))
            {
                // Split camel case words
                result.Append(' ');
                result.Append(c);
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString().Trim();
    }

    protected override void PlaceCamera(Camera camera)
    {
        var node = PreviewNodes[CurrentPreview];
        var bounds = node.BoundingBox;

        if (CurrentPreview == PreviewObject.CustomModel)
        {
            var direction = CameraPlacement.PreferredDirection(bounds.Size);
            camera.SetLocation(bounds.Center + (direction * camera.GetFramingDistance(bounds.Size, -direction)));
            camera.LookAt(bounds.Center);
        }
        else if (CurrentPreview != PreviewObject.Cable && RenderMaterial!.IsCs2Water)
        {
            camera.FrameObjectFromAngle(Vector3.Zero, new Vector3(QuadSize, QuadSize, 0), 0, float.DegreesToRadians(90f));
        }
        else
        {
            camera.FrameObjectFromAngle(Vector3.Zero, new Vector3(0, QuadSize, QuadSize), float.DegreesToRadians(180f), 0);
        }

        PlayerInput.OrbitTarget = bounds.Center;
    }

    protected override void UpdateScene(float frameTime)
    {
        // Framed once the cable has sagged, it starts out straight
        if (CableFrameDelay < 0f)
        {
            return;
        }

        CableFrameDelay -= frameTime;

        if (CableFrameDelay > 0f)
        {
            return;
        }

        CableFrameDelay = -1f;

        // The preview cable runs along X, so look at it from the side
        var bounds = PreviewNodes[PreviewObject.Cable].BoundingBox;
        PlayerInput.Camera.FrameObjectFromAngle(bounds.Center, bounds.Size, float.DegreesToRadians(-90f), float.DegreesToRadians(15f));
        PlayerInput.OrbitTarget = bounds.Center;
        PlayerInput.ForceUpdate = true;
    }

    protected override void BuildSceneSidebar(Ui ui)
    {
        if (Loaded is not { } loaded)
        {
            return;
        }

        if (PreviewIndex < 0)
        {
            PreviewIndex = loaded.Preview;
        }

        using (Sidebar.Section(ui, "Material"))
        {
            if (loaded.ShaderPath != null && Sidebar.Button(ui, loaded.ShaderName))
            {
                OpenFile?.Invoke(loaded.ShaderPath);
            }

            if (loaded.PreviewNames.Length > 1 && Sidebar.Dropdown(ui, "Render Mesh", loaded.PreviewNames, ref PreviewIndex, ref PreviewOpen, labelColumn: Sidebar.AlignedLabelColumn))
            {
                Post(Enum.Parse<PreviewObject>(loaded.PreviewNames[PreviewIndex]), SetPreview);
            }

            BuildRenderColor(ui);
        }

        if (loaded.Groups.Length == 0)
        {
            return;
        }

        // Parameters without a heading come first, then each heading with its groups nested under it
        using var parameters = Sidebar.Section(ui, "Parameters");

        for (var i = 0; i < loaded.Groups.Length; i++)
        {
            var group = loaded.Groups[i];
            using var id = ui.PushId(i);

            if (group.Heading.Length > 0)
            {
                Sidebar.Heading(ui, group.Heading);
            }

            BuildParameters(ui, group);
        }
    }

    private void BuildParameters(Ui ui, ParamGroup group)
    {
        var shownGroup = string.Empty;

        for (var j = 0; j < group.Rows.Length; j++)
        {
            var row = group.Rows[j];

            // Rows are sorted by group, so a new name starts the next group
            if (row.Group.Length > 0 && row.Group != shownGroup)
            {
                shownGroup = row.Group;
                Sidebar.Subheading(ui, shownGroup);
            }

            using var rowId = ui.PushId(j);
            BuildParameter(ui, row);
        }
    }

    private void BuildRenderColor(Ui ui)
    {
        if (RenderColor.Build(ui, "Render Color", labelColumn: Sidebar.AlignedLabelColumn))
        {
            Post(new Vector4(RenderColor.Color, 1), tint =>
            {
                foreach (var node in PreviewNodes.Values)
                {
                    node.TintAlpha = tint;
                }
            });
        }
    }

    private void BuildParameter(Ui ui, ParamRow row)
    {
        switch (row.Kind)
        {
            case ParamKind.Bool:
                if (BuildCheckbox(ui, row))
                {
                    Post(row.Key, row.Checked ? 1 : 0, SetInt);
                }

                break;

            case ParamKind.Float or ParamKind.Int:
                if (row.Range!.Build(ui, row.Name, row.Editable, Sidebar.AlignedLabelColumn))
                {
                    Post((row.Key, row.Kind, row.Range.Value), scalar => SetScalar(scalar.Key, scalar.Kind, scalar.Value));
                }

                break;

            case ParamKind.Color:
                if (row.Picker!.Build(ui, row.Name, row.Editable, Sidebar.AlignedLabelColumn))
                {
                    Post(row.Key, new Vector4(row.Picker.Color, 1), (key, color) => PreviewMaterial!.VectorParams[key] = color);
                }

                break;

            case ParamKind.Vector:
                if (BuildVectorFields(ui, row))
                {
                    var vector = new Vector4(row.Values[0], row.Values[1], row.Values[2], row.Values[3]);
                    Post(row.Key, vector, (key, value) => PreviewMaterial!.VectorParams[key] = value);
                }

                break;
        }
    }

    /// <summary>The name in the label column and the box in the control column; returns true when toggled.</summary>
    private static bool BuildCheckbox(Ui ui, ParamRow row)
    {
        using var line = Sidebar.LabeledRow(ui, row.Name, row.Editable, Sidebar.AlignedLabelColumn);
        return Sidebar.Checkbox(ui, string.Empty, ref row.Checked, row.Editable);
    }

    /// <summary>A number field per component; returns true when a typed value parsed.</summary>
    private static bool BuildVectorFields(Ui ui, ParamRow row)
    {
        var changed = false;

        using var fields = Sidebar.LabeledRow(ui, row.Name, row.Editable, Sidebar.AlignedLabelColumn);

        for (var i = 0; i < row.Count; i++)
        {
            using var id = ui.PushId(i);

            if (!row.Editable)
            {
                Sidebar.ReadOnlyField(ui, row.Texts[i], Size.Expand());
                continue;
            }

            if (Sidebar.NumberField(ui, ref row.Texts[i], Size.Expand()) && ValueParsing.TryParseFloat(row.Texts[i], out var value))
            {
                row.Values[i] = value;
                changed = true;
            }
        }

        return changed;
    }

    private void SetScalar(string key, ParamKind kind, float value)
    {
        if (kind == ParamKind.Int)
        {
            SetInt(key, (int)value);
            return;
        }

        PreviewMaterial!.FloatParams[key] = value;
    }

    private void SetInt(string key, int value)
    {
        PreviewMaterial!.IntParams[key] = value;
        PreviewMaterial.LoadRenderState();
    }

    private void SetPreview(PreviewObject preview)
    {
        foreach (var node in PreviewNodes.Values)
        {
            node.Visible = false;
        }

        CurrentPreview = preview;
        PreviewNodes[preview].Visible = true;
        PlaceCamera(PlayerInput.Camera);
        PlayerInput.ForceUpdate = true;
    }
}
