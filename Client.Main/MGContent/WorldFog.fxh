// World / distance fog, same uniforms and formula as DynamicLighting.fx (WorldFog.Apply).
UNIFORM_DEFAULT(float, FogEnabled, 0.0);
UNIFORM_DEFAULT(float3, FogColor, float3(0.0, 0.0, 0.0));
UNIFORM_DEFAULT(float, FogStart, 2000.0);
UNIFORM_DEFAULT(float, FogEnd, 2700.0);
UNIFORM_DEFAULT(float3, FogCameraPosition, float3(0.0, 0.0, 0.0));

// Height fog: a ground-hugging layer below HeightFogBase (world Z near the player), thicker with distance.
// HeightFogDensity 0 = off (uniform branch).
UNIFORM_DEFAULT(float, HeightFogDensity, 0.0);
UNIFORM_DEFAULT(float3, HeightFogColor, float3(0.5, 0.5, 0.5));
UNIFORM_DEFAULT(float, HeightFogBase, 0.0);
UNIFORM_DEFAULT(float, HeightFogFalloff, 0.008);
UNIFORM_DEFAULT(float, HeightFogStart, 400.0);
UNIFORM_DEFAULT(float, HeightFogRange, 2500.0);

// Both fog layers use the same camera. Skip the distance calculation when neither is active.
float2 WorldFogFactors(float3 worldPos)
{
    float2 fog = 0.0;
    [branch] if (FogEnabled > 0.0 || HeightFogDensity > 0.0)
    {
        float dist = length(worldPos - FogCameraPosition);
        fog.x = saturate((dist - FogStart) / max(FogEnd - FogStart, 1.0)) * FogEnabled;
        [branch] if (HeightFogDensity > 0.0)
        {
            float above = max(worldPos.z - HeightFogBase, 0.0);
            fog.y = saturate(HeightFogDensity * exp2(-above * HeightFogFalloff) *
                             saturate((dist - HeightFogStart) / max(HeightFogRange, 1.0)));
        }
    }
    return fog;
}

float3 ApplyWorldFog(float3 color, float3 worldPos)
{
    float2 fog = WorldFogFactors(worldPos);
    return lerp(lerp(color, FogColor, fog.x), HeightFogColor, fog.y);
}
