using ValveResourceFormat.Renderer.SceneEnvironment;
using ValveResourceFormat.Serialization.KeyValues;

namespace ValveResourceFormat.Renderer.Entities;

/// <summary><c>env_player_visibility</c>. Sets how well players can be seen at a distance.</summary>
/// <seealso href="https://s2v.app/SchemaExplorer/cs2/server/CPlayerVisibility">CPlayerVisibility</seealso>
public sealed class EnvPlayerVisibility : BaseEntity
{
    /// <summary>Initializes an <c>env_player_visibility</c> from its keyvalues.</summary>
    public EnvPlayerVisibility(EntitySystem system, EntitySpawnInfo spawnInfo) : base(system, spawnInfo)
    {
    }

    /// <inheritdoc/>
    public override void Spawn()
    {
        base.Spawn();

        if (KeyValues.GetBooleanProperty("startdisabled"))
        {
            return;
        }

        var defaults = PlayerVisibility.Default;

        Scene.FogInfo.PlayerVisibility = new PlayerVisibility(
            KeyValues.GetFloatProperty("playervisibilitystrength", defaults.Strength),
            KeyValues.GetFloatProperty("playerfogdistancemultiplier", defaults.FogDistanceMultiplier),
            KeyValues.GetFloatProperty("playerfogmaxdensitymultiplier", defaults.FogMaxDensityMultiplier));
    }
}
