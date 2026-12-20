#if DEBUG
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FastUi.Automation;
using ValveResourceFormat.Renderer.Entities;
using ValveResourceFormat.Renderer.World;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;
using ValveKeyValue;

namespace FastUi;

/// <summary>The map entities as the automation tools see them, read and changed on the render thread.</summary>
internal sealed partial class WorldView
{
    /// <summary>A map entity with an automation id, a live instance, and a spawn group for entities the map itself does not spawn.</summary>
    private sealed record EntityRow(int Id, EntityLump.Entity Data, SpawnGroup? Group, BaseEntity? Instance, Vector3 Position);

    /// <summary>What find_entities matches; regexes are case insensitive.</summary>
    public sealed record EntityFilter(Regex? Classname, Regex? Targetname, string? Key, Regex? Value, bool? Trigger, bool? Sky, Vector3? Near, float Radius, string[]? Fields, int Offset, int Limit);

    // Ids are positions in this list: the map's entities first, then those of spawn groups with their own scene
    private readonly List<(EntityLump.Entity Data, SpawnGroup? Group)> EntityTable = [];
    private readonly Dictionary<EntityLump.Entity, int> EntityIds = new(ReferenceEqualityComparer.Instance);

    private void RefreshEntityTable()
    {
        var world = World ?? throw new ToolException("This tab shows world geometry without a map, so it has no entities.");

        // Playing or stopping the world parses its lumps again, in the same order, so the new entities take the old ids
        if (world.Entities.Count > 0 && !EntityIds.ContainsKey(world.Entities[0]))
        {
            EntityTable.Clear();
            EntityIds.Clear();
        }

        AddEntities(world.Entities, null);

        foreach (var group in OwnSceneSpawnGroups())
        {
            AddEntities(group.Entities, group);
        }
    }

    private void AddEntities(IReadOnlyList<EntityLump.Entity> entities, SpawnGroup? group)
    {
        foreach (var entity in entities)
        {
            if (EntityIds.TryAdd(entity, EntityTable.Count))
            {
                EntityTable.Add((entity, group));
            }
        }
    }

    private List<EntityRow> EntityRows()
    {
        RefreshEntityTable();

        var spawned = new Dictionary<EntityLump.Entity, BaseEntity>(ReferenceEqualityComparer.Instance);

        foreach (var instance in Renderer.EntitySystem.Entities)
        {
            if (instance.Data != null)
            {
                spawned.TryAdd(instance.Data, instance);
            }
        }

        var rows = new List<EntityRow>(EntityTable.Count);

        for (var id = 0; id < EntityTable.Count; id++)
        {
            var (data, group) = EntityTable[id];
            var instance = spawned.GetValueOrDefault(data);
            rows.Add(new EntityRow(id, data, group, instance, EntityPosition(data, group, instance)));
        }

        return rows;
    }

    /// <summary>Where an entity renders; a 3D sky entity appears where its sky is seen.</summary>
    private static Vector3 EntityPosition(EntityLump.Entity data, SpawnGroup? group, BaseEntity? instance)
    {
        if (instance != null)
        {
            return Vector3.Transform(instance.Transform.Translation, instance.Scene.ToViewerWorld);
        }

        var origin = data.GetVector3Property("origin");
        return group == null ? origin : group.EntityOriginToWorld(origin);
    }

    private EntityRow RowById(int id)
    {
        var rows = EntityRows();

        if (id < 0 || id >= rows.Count)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"There is no entity {id}; find_entities lists them."));
        }

        return rows[id];
    }

    public Task<JsonObject> AutomationFindEntities(EntityFilter filter) => AutomationOnRender(() =>
    {
        var matches = new List<EntityRow>();

        foreach (var row in EntityRows())
        {
            if (Matches(filter, row))
            {
                matches.Add(row);
            }
        }

        var entities = new JsonArray();

        foreach (var row in matches.Skip(filter.Offset).Take(filter.Limit))
        {
            entities.Add((JsonNode)DescribeEntity(row, filter.Fields));
        }

        var reply = new JsonObject { ["entities"] = entities, ["total"] = matches.Count };

        if (filter.Offset + filter.Limit < matches.Count)
        {
            reply["next_offset"] = filter.Offset + filter.Limit;
        }

        return reply;
    });

    private static bool Matches(EntityFilter filter, EntityRow row)
    {
        var data = row.Data;

        if (filter.Sky is { } sky && (row.Group?.WorldGroup != null) != sky)
        {
            return false;
        }

        if (filter.Classname != null && !filter.Classname.IsMatch(data.GetStringProperty("classname") ?? string.Empty))
        {
            return false;
        }

        if (filter.Targetname != null && !filter.Targetname.IsMatch(data.TargetName ?? string.Empty))
        {
            return false;
        }

        if ((filter.Key != null || filter.Value != null) && !HasKeyValue(data, filter.Key, filter.Value))
        {
            return false;
        }

        if (filter.Trigger is { } trigger && IsTrigger(row) != trigger)
        {
            return false;
        }

        return filter.Near is not { } near || Vector3.Distance(row.Position, near) <= filter.Radius;
    }

    private static bool HasKeyValue(EntityLump.Entity data, string? key, Regex? value)
    {
        foreach (var pair in data.Properties)
        {
            if (key != null && !pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (value == null || value.IsMatch(KeyValueText(pair.Value)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTrigger(EntityRow row)
        => row.Instance?.IsTrigger == true || row.Data.GetStringProperty("classname")?.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase) == true;

    private static string KeyValueText(KVObject value) => value.ValueType == KVValueType.String ? (string)value : EntityLump.StringifyValue(value);

    private static JsonObject DescribeEntity(EntityRow row, string[]? fields = null)
    {
        var data = row.Data;
        var description = new JsonObject
        {
            ["id"] = row.Id,
            ["classname"] = data.GetStringProperty("classname"),
            ["targetname"] = data.TargetName,
            ["position"] = AutomationVector(row.Position),
        };

        if (row.Group != null)
        {
            description["spawn_group"] = row.Group.MapName;
        }

        if (row.Group?.WorldGroup != null)
        {
            description["sky"] = true;
        }

        if (fields != null)
        {
            var values = new JsonObject();

            foreach (var pair in data.Properties)
            {
                if (fields.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    values[pair.Key] = KeyValueText(pair.Value);
                }
            }

            description["fields"] = values;
        }

        return description;
    }

    public Task<JsonObject> AutomationGetEntity(int id, Regex? keys) => AutomationOnRender(() =>
    {
        var row = RowById(id);
        var description = DescribeEntity(row);
        var keyvalues = new JsonObject();

        foreach (var pair in row.Data.Properties)
        {
            if (pair.Key is "classname" or "targetname" || keys?.IsMatch(pair.Key) == false)
            {
                continue;
            }

            keyvalues[pair.Key] = KeyValueText(pair.Value);
        }

        description["keyvalues"] = keyvalues;

        if (row.Data.Connections is { Count: > 0 } connections)
        {
            var outputs = new JsonArray();

            foreach (var connection in connections)
            {
                outputs.Add((JsonNode)DescribeConnection(connection));
            }

            description["outputs"] = outputs;
        }

        if (row.Instance is { } instance)
        {
            var spawned = new JsonObject
            {
                ["class"] = instance.GetType().Name,
                ["angles"] = AutomationVector(instance.Angles),
            };

            if (instance.Velocity != Vector3.Zero)
            {
                spawned["velocity"] = AutomationVector(instance.Velocity);
            }

            if (!instance.IsDrawn)
            {
                spawned["not_drawn"] = true;
            }

            if (instance.IsRemoved)
            {
                spawned["removed"] = true;
            }

            description["spawned"] = spawned;
        }

        return description;
    });

    // Defaults are left out to keep replies short: no parameter, no delay, and unlimited times to fire
    private static JsonObject DescribeConnection(EntityLump.Connection connection)
    {
        var description = new JsonObject
        {
            ["output"] = connection.OutputName,
            ["target"] = connection.TargetName,
            ["input"] = connection.InputName,
        };

        if (!string.IsNullOrEmpty(connection.OverrideParam))
        {
            description["parameter"] = connection.OverrideParam;
        }

        if (connection.Delay != 0f)
        {
            description["delay"] = connection.Delay;
        }

        if (connection.TimesToFire >= 0)
        {
            description["times_to_fire"] = connection.TimesToFire;
        }

        return description;
    }

    /// <summary>Queues an input with the player as activator; delivered while time runs.</summary>
    public Task<JsonObject> AutomationFireInput(int id, string input, string? parameter, float delay) => AutomationOnRender(() =>
    {
        var instance = LiveEntity(id);
        var entities = Renderer.EntitySystem;
        entities.QueueInput(instance, input, parameter, activator: entities.Player, delay: delay);
        return new JsonObject { ["fired"] = true };
    });

    /// <summary>Fires an output with the player as activator, for what the viewer does not simulate.</summary>
    public Task<JsonObject> AutomationFireOutput(int id, string output, string? value) => AutomationOnRender(() =>
    {
        var instance = LiveEntity(id);

        if (instance.Data?.Connections?.Any(connection => connection.OutputName.Equals(output, StringComparison.OrdinalIgnoreCase)) != true)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Entity {id} has no connections on {output}."));
        }

        var entities = Renderer.EntitySystem;
        entities.TriggerOutput(instance, output, entities.Player, value);
        return new JsonObject { ["fired"] = true };
    });

    private BaseEntity LiveEntity(int id)
    {
        if (Simulation != SimulationState.Playing)
        {
            throw new ToolException("The world is not playing. Press Play on the toolbar, or set_simulation, first.");
        }

        var row = RowById(id);

        if (row.Instance is not { IsRemoved: false } instance)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Entity {id} has no live instance."));
        }

        return instance;
    }

    /// <summary>Moves the camera at once to frame an entity: its node, or a small box at its origin.</summary>
    public Task<JsonObject> AutomationFrameEntity(int id) => AutomationOnRender(() =>
    {
        var row = RowById(id);

        if (Renderer.FindNode(row.Data) is { } node)
        {
            return FrameCamera(node.BoundingBox.Transform(node.Scene.ToViewerWorld));
        }

        // Point entities without a model, framed as a box of a player's size
        var extent = new Vector3(32f);
        return FrameCamera(new AABB(row.Position - extent, row.Position + extent));
    });

    /// <summary>Plays, pauses or stops the world, as the toolbar does.</summary>
    public Task<JsonObject> AutomationSetSimulation(string state) => AutomationOnRender(() =>
    {
        var request = state switch
        {
            "playing" => SimulationState.Playing,
            "paused" => SimulationState.Paused,
            "stopped" => SimulationState.Stopped,
            _ => throw new ToolException("'state' is playing, paused or stopped."),
        };

        ApplySimulation(request);
        return new JsonObject { ["simulation"] = state };
    });

    protected override JsonObject? AutomationDescribeEntity(BaseEntity entity)
    {
        if (entity.Data == null)
        {
            return null;
        }

        RefreshEntityTable();

        if (!EntityIds.TryGetValue(entity.Data, out var id))
        {
            return null;
        }

        var (data, group) = EntityTable[id];
        return DescribeEntity(new EntityRow(id, data, group, entity, EntityPosition(data, group, entity)));
    }

    protected override void CancelCameraIntro() => IntroPending = false;

    protected override EntityLump.Entity AutomationEntityById(int id) => RowById(id).Data;

    protected override int? AutomationEntityId(EntityLump.Entity? data)
    {
        if (data == null || World == null)
        {
            return null;
        }

        RefreshEntityTable();
        return EntityIds.TryGetValue(data, out var id) ? id : null;
    }
}
#endif
