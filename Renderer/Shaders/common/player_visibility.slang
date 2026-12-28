#version 460

#ifndef VRF_PLAYER_VISIBILITY_INCLUDE
#define VRF_PLAYER_VISIBILITY_INCLUDE

// Makes players easier to see at a distance, by less fog and by more contrast to what is behind them.

uniform int F_DISTANCE_CONTRAST_ADJUSTMENT;
uniform float g_fDistanceContrastExposure = 0.6;
uniform vec3 g_vAvgAlbedo = vec3(0.5);

/* Expressions
g_vAvgAlbedo = TextureAverageColor(g_tColor);
*/

void ReducePlayerFog()
{
    g_flFogDistanceScale = g_vPlayerVisibilityParams.y;
    g_vMaterialFogAmounts.xy = vec2(g_vPlayerVisibilityParams.z);
}

void ApplyDistanceContrast(inout vec3 color, MaterialProperties_t mat)
{
#if (D_BAKED_LIGHTING_FROM_PROBE == 1)
    float cameraDistance = distance(mat.PositionWS, g_vCameraPositionWs);
    float amount = min(0.8, g_vPlayerVisibilityParams.x) * smoothstep(400.0, 1400.0, cameraDistance);

    if (amount <= 0.0)
    {
        return;
    }

    float averageLuma = GetLuma(g_vAvgAlbedo);
    float highlightScale = 1.0;

    if (F_DISTANCE_CONTRAST_ADJUSTMENT == 1)
    {
        highlightScale = 1.0 - g_fDistanceContrastExposure;
        averageLuma = max(averageLuma, highlightScale);
    }

    averageLuma = max(averageLuma, 0.001);

    // Darkens what is darker than the material is on average, and brightens the rest
    float albedoLuma = GetLuma(mat.Albedo);
    float contrast = 0.5 * smoothstep(0.0, averageLuma, albedoLuma) + 0.5 * smoothstep(averageLuma, averageLuma + 0.15, albedoLuma);

    // Up to twice as bright where the player would look as bright as what is behind
    float playerLuma = saturate(GetLuma(SampleLightProbeIrradiance(mat.PositionWS, mat.ViewDir))) * averageLuma;
    float behindLuma = saturate(GetLuma(SampleLightProbeIrradiance(mat.PositionWS, -mat.ViewDir)));
    float brightness = 2.0 + 2.0 * (1.0 - smoothstep(0.0, 0.5, abs(playerLuma - behindLuma)));

    // Strengthens the color that the material has on average, unless it is vivid already
    vec3 averageColor = g_vAvgAlbedo / averageLuma;
    float colorMax = Max3(averageColor);
    float colorMin = Min3(averageColor);
    vec3 colorBoost = mix(averageColor, vec3(1.0), smoothstep(0.45, 0.55, (colorMax - colorMin) / max(colorMax + colorMin, 0.0001)));

    vec3 adjusted = min(vec3(1.0), color * contrast * brightness * colorBoost) + max(vec3(0.0), color - 1.0) * highlightScale;
    color = mix(color, adjusted, amount);
#endif
}

#endif
