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

    private static readonly string[] VectorComponents = ["X", "Y", "Z", "W"];
    private static readonly string[] ColorComponents = ["R", "G", "B", "A"];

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

    /// <summary>A material parameter; parameters only the shader has are shown but not editable.</summary>
    private sealed class ParamRow(string key, string name, ParamKind kind, bool editable, int count, float[] min, float[] max, float[] values)
    {
        public string Key => key;
        public string Name => name;
        public ParamKind Kind => kind;
        public bool Editable => editable;
        public int Count => count;
        public float[] Min => min;
        public float[] Max => max;
        public float[] Values => values;
        public string[] Texts { get; } = [.. values.Select(FormatValue)];
        public bool Checked = values[0] != 0;

        /// <summary>Values of a parameter that is not editable, which never change.</summary>
        public string ValueText { get; } = string.Join(' ', values.Take(count).Select(FormatValue));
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
    private readonly float[] RenderColor = [1, 1, 1, 1];
    private readonly string[] RenderColorTexts = ["1", "1", "1", "1"];

    public override string TabName => "MATERIAL";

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
            var description = descriptions.GetValueOrDefault(name);

            // Parameters only the shader has are listed when its features describe them
            if (!inMaterial && descriptions.Count > 0 && description == null)
            {
                continue;
            }

            if (CreateRow(material, shaderParams, name, inMaterial, description) is { } row)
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

        if (material.FloatParams.TryGetValue(name, out var floatValue) || shaderParams.FloatParams.TryGetValue(name, out floatValue))
        {
            var (min, max) = FloatRange(description, 0, floatValue);
            return new ParamRow(name, displayName, ParamKind.Float, editable, 1, [min], [max], [floatValue]);
        }

        if (material.IntParams.TryGetValue(name, out var intValue) || shaderParams.IntParams.TryGetValue(name, out intValue))
        {
            var value = (int)intValue;

            if (material.Shader.IsBooleanParameter(name) || (name.StartsWith("F_", StringComparison.OrdinalIgnoreCase) && value is 0 or 1))
            {
                return new ParamRow(name, displayName, ParamKind.Bool, editable, 1, [0], [1], [value]);
            }

            var min = description?.IntMins[0] ?? Math.Min(value, 0);
            var max = description?.IntMaxs[0] ?? Math.Max(value, 1);

            if (min > max)
            {
                min = Math.Min(value, 0);
                max = Math.Max(value, 1);
            }

            return new ParamRow(name, displayName, ParamKind.Int, editable, 1, [min], [Math.Max(max, min + 1)], [Math.Clamp(value, min, max)]);
        }

        if (!material.VectorParams.TryGetValue(name, out var vector) && !shaderParams.VectorParams.TryGetValue(name, out vector))
        {
            return null;
        }

        if (description?.UiType == UiType.Color)
        {
            return new ParamRow(name, displayName, ParamKind.Color, editable, 3, [0, 0, 0, 0], [1, 1, 1, 1], [vector.X, vector.Y, vector.Z, 1]);
        }

        var count = Math.Clamp(material.Shader.GetRegisterSize(name), 1, 4);
        var mins = new float[4];
        var maxs = new float[4];
        var values = new float[] { vector.X, vector.Y, vector.Z, vector.W };

        for (var i = 0; i < 4; i++)
        {
            (mins[i], maxs[i]) = FloatRange(description, i, values[i]);
        }

        return new ParamRow(name, displayName, ParamKind.Vector, editable, count, mins, maxs, values);
    }

    /// <summary>Slider range of a component, widened to include its value; an unusable range starts at 0 to 1.</summary>
    private static (float Min, float Max) FloatRange(VfxVariableDescription? description, int component, float value)
    {
        var min = description?.FloatMins[component] ?? 0f;
        var max = description?.FloatMaxs[component] ?? 1f;

        if (!(min < max) || !float.IsFinite(max - min))
        {
            min = 0f;
            max = 1f;
        }

        return (MathF.Min(min, value), MathF.Max(max, value));
    }

    private static string FormatValue(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FormatHeading(string heading) => heading.Length == 0 ? "PARAMETERS" : heading.ToUpperInvariant();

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
            camera.FrameObjectFromAngle(Vector3.Zero, QuadSize, QuadSize, 0, 0, float.DegreesToRadians(90f));
        }
        else
        {
            camera.FrameObjectFromAngle(Vector3.Zero, 0, QuadSize, QuadSize, float.DegreesToRadians(180f), 0);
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
        PlayerInput.Camera.FrameObjectFromAngle(bounds.Center, bounds.Size.X, bounds.Size.Y, bounds.Size.Z, float.DegreesToRadians(-90f), float.DegreesToRadians(15f));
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

        using (Sidebar.Section(ui, "MATERIAL"))
        {
            if (loaded.ShaderPath != null && Sidebar.Button(ui, loaded.ShaderName))
            {
                OpenFile?.Invoke(loaded.ShaderPath);
            }

            if (loaded.PreviewNames.Length > 1 && Sidebar.Dropdown(ui, "Render Mesh", loaded.PreviewNames, ref PreviewIndex, ref PreviewOpen))
            {
                var preview = Enum.Parse<PreviewObject>(loaded.PreviewNames[PreviewIndex]);
                Post(() => SetPreview(preview));
            }

            BuildRenderColor(ui);
        }

        for (var i = 0; i < loaded.Groups.Length; i++)
        {
            using var id = ui.PushId(i);
            var group = loaded.Groups[i];
            using var section = Sidebar.Section(ui, group.Heading);

            for (var j = 0; j < group.Rows.Length; j++)
            {
                using var rowId = ui.PushId(j);
                BuildParameter(ui, group.Rows[j]);
            }
        }
    }

    private void BuildRenderColor(Ui ui)
    {
        Sidebar.Label(ui, "Render Color");
        var changed = false;

        for (var i = 0; i < 4; i++)
        {
            using var id = ui.PushId(i);

            if (Sidebar.SliderContinuous(ui, ColorComponents[i], RenderColorTexts[i], ref RenderColor[i]))
            {
                RenderColorTexts[i] = FormatValue(RenderColor[i]);
                changed = true;
            }
        }

        if (changed)
        {
            var tint = new Vector4(RenderColor[0], RenderColor[1], RenderColor[2], RenderColor[3]);
            Post(() =>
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
        if (!row.Editable)
        {
            Sidebar.Info(ui, row.Name, row.ValueText);
            return;
        }

        switch (row.Kind)
        {
            case ParamKind.Bool:
                if (Sidebar.Checkbox(ui, row.Name, ref row.Checked))
                {
                    var key = row.Key;
                    var value = row.Checked ? 1 : 0;
                    Post(() => SetInt(key, value));
                }

                break;

            case ParamKind.Float or ParamKind.Int:
                if (BuildComponent(ui, row, 0, row.Name))
                {
                    var key = row.Key;
                    var value = row.Values[0];
                    var kind = row.Kind;
                    Post(() => SetScalar(key, kind, value));
                }

                break;

            default:
                Sidebar.Label(ui, row.Name);
                var names = row.Kind == ParamKind.Color ? ColorComponents : VectorComponents;
                var changed = false;

                for (var i = 0; i < row.Count; i++)
                {
                    using var id = ui.PushId(i);
                    changed |= BuildComponent(ui, row, i, names[i]);
                }

                if (changed)
                {
                    var key = row.Key;
                    var vector = new Vector4(row.Values[0], row.Values[1], row.Values[2], row.Values[3]);
                    Post(() => PreviewMaterial!.VectorParams[key] = vector);
                }

                break;
        }
    }

    /// <summary>A slider over one component's range; returns true when it changed the value.</summary>
    private static bool BuildComponent(Ui ui, ParamRow row, int component, string label)
    {
        var min = row.Min[component];
        var max = row.Max[component];
        var position = (row.Values[component] - min) / (max - min);

        if (!Sidebar.SliderContinuous(ui, label, row.Texts[component], ref position))
        {
            return false;
        }

        var value = min + (position * (max - min));

        if (row.Kind == ParamKind.Int)
        {
            value = MathF.Round(value);
        }

        row.Values[component] = value;
        row.Texts[component] = FormatValue(value);
        return true;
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
