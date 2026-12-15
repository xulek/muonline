// Shared, mipless 512x512 lattice. Linear filtering interpolates the four
// neighbouring hashes after the same cubic smoothing as the procedural noise.
#if SM6
Texture2D WorldNoiseTexture : register(t6);
SamplerState WorldNoiseSampler : register(s6)
{
    Filter = Linear;
    AddressU = Wrap;
    AddressV = Wrap;
};
#else
Texture2D WorldNoiseTexture;
sampler WorldNoiseSampler = sampler_state
{
    Texture = <WorldNoiseTexture>;
    AddressU = Wrap;
    AddressV = Wrap;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = Point;
};
#endif

float WorldNoise(float2 p)
{
    float2 f = frac(p);
    float2 uv = (floor(p) + f * f * (3.0 - 2.0 * f) + 0.5) * (1.0 / 512.0);
#if SM6
    float2 value = WorldNoiseTexture.SampleLevel(WorldNoiseSampler, uv, 0).rg;
#else
    float2 value = tex2Dlod(WorldNoiseSampler, float4(uv, 0.0, 0.0)).rg;
#endif
    return value.x + value.y * (1.0 / 255.0);
}
