namespace ValveResourceFormat.Renderer.SceneEnvironment;

/// <summary>Makes players easier to see at a distance.</summary>
/// <param name="Strength">How much players stand out from what is behind them, 0 for not at all.</param>
/// <param name="FogDistanceMultiplier">How many times further away a player takes the same fog as the world.</param>
/// <param name="FogMaxDensityMultiplier">Scale of the fog opacity on players.</param>
public readonly record struct PlayerVisibility(float Strength, float FogDistanceMultiplier, float FogMaxDensityMultiplier)
{
    /// <summary>What a map has without an <c>env_player_visibility</c>.</summary>
    public static PlayerVisibility Default { get; } = new(1.1f, 1.7f, 0.6f);

    internal Vector4 ToShaderParams()
        => new(Strength, FogDistanceMultiplier == 0f ? 1f : 1f / FogDistanceMultiplier, FogMaxDensityMultiplier, 0f);
}
