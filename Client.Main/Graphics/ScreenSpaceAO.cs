#nullable enable
using System;
using System.Diagnostics;
using Client.Main.Controllers;
using Client.Main.Controls;
using Client.Main.Helpers;
using Client.Main.Models;
using Client.Main.Objects;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Graphics
{
    /// <summary>
    /// Half-resolution screen-space ambient occlusion for gameplay worlds.
    /// The scene has no readable depth buffer, so a depth pre-pass draws terrain and the nearby visible objects
    /// from the camera (TerrainDepth for solid terrain, ShadowCaster* for alpha-tested models and instanced
    /// map objects). SceneBloom.fx "Ssao" turns that linear depth into occlusion,
    /// "AoFilteredTemporal" filters it, and the SceneBloom combine pass multiplies the scene by it.
    /// </summary>
    internal sealed class ScreenSpaceAO : IDisposable
    {
        private const float CasterDistance = 3200f;
        private const int MaxReuseFrames = 2;
        private const double MaxReuseMilliseconds = 50d;

        private readonly List<ModelObject> _instancedCasters = new();
        private Texture2D? _rotations;
        private float _lastFar;
        private RenderTarget2D? _depth;
        private RenderTarget2D? _prevDepth;
        private RenderTarget2D? _ao;
        private RenderTarget2D? _history;
        private RenderTarget2D? _historyNext;
        private Matrix _prevViewProjection;
        private bool _historyValid;
        private int _lastRenderedFrame = int.MinValue;
        private int _frame = int.MinValue;
        private long _lastSampleTimestamp;
        private long _lastWorldId;
        private long _lastVisibleModels;
        private int _lastTerrainVersion;
        private float _lastIntensity;
        private float _lastRadius;
        private bool _lastCrowdDetail;

        /// <summary>Share of last frame's occlusion kept per frame (temporal smoothing).</summary>
        public float HistoryWeight { get; set; } = 0.85f;

        public float Radius { get; set; } = 70f;
        public float Intensity { get; set; } = 1.4f;
        public float Strength { get; set; } = 0.75f;

        /// <summary>Strength after the user's SSAO slider (<see cref="Constants.SSAO_STRENGTH"/>).</summary>
        public float EffectiveStrength => Math.Clamp(Strength * Constants.SSAO_STRENGTH, 0f, 1f);

        private float EffectiveIntensity => Intensity * Math.Clamp(Constants.SSAO_STRENGTH, 0f, 2f);

        /// <summary>Linear camera depth as a fraction of the projection's far plane.</summary>
        public Texture2D? Depth => _frame == MuGame.FrameIndex ? _depth : null;
        public float DepthRange => _lastFar;

        /// <summary>Blurred occlusion of the current frame (white = open), or null when not rendered.</summary>
        public Texture2D? Texture => _frame == MuGame.FrameIndex && _lastIntensity > 0f ? _history : null;

        /// <summary>Renders camera depth once for focus and optional SSAO, before the scene target is bound.</summary>
        public bool Render(WorldControl world, int sceneWidth, int sceneHeight, bool occlusion)
        {
            GraphicsDevice? device = GraphicsManager.Instance?.GraphicsDevice;
            Effect? lighting = GraphicsManager.Instance?.DynamicLightingEffect;
            Effect? post = GraphicsManager.Instance?.SceneBloomEffect;
            Camera? camera = Camera.Instance;
            if (device == null || lighting == null || post == null || camera == null || world?.Terrain == null)
                return false;

            EffectTechnique? casterTechnique = lighting.Techniques["ShadowCaster"];
            EffectTechnique? aoTechnique = post.Techniques["Ssao"];
            EffectTechnique? temporalTechnique = post.Techniques["AoFilteredTemporal"];
            if (casterTechnique == null || lighting.Parameters["AoDepthScale"] == null ||
                (occlusion && (aoTechnique == null || temporalTechnique == null || post.Parameters["AoFar"] == null)))
                return false;

            int width = Math.Max(16, sceneWidth / 2);
            int height = Math.Max(16, sceneHeight / 2);
            EnsureTargets(device, width, height, occlusion);

            int frame = MuGame.FrameIndex;
            int sampleAge = frame - _lastRenderedFrame;
            // A depth-only sample can be reused for focus, but never as AO history.
            float intensity = occlusion ? EffectiveIntensity : 0f;
            Matrix viewProjection = camera.ViewProjection;
            Matrix projection = camera.Projection;
            // Clip W is positive view distance. Use the actual limited far plane, not Camera.ViewFar.
            float far = projection.M43 / (1f + projection.M33);
            bool historyUsable = _historyValid && far == _lastFar && _frame == frame - 1 &&
                world.WorldInstanceId == _lastWorldId && world.Terrain.GeometryVersion == _lastTerrainVersion &&
                intensity == _lastIntensity && Radius == _lastRadius && world.HasCrowdedPlayers == _lastCrowdDetail;
            if (Constants.ENABLE_SSAO_FRAME_REUSE && historyUsable && sampleAge <= MaxReuseFrames &&
                viewProjection == _prevViewProjection && world.VisibleModelSignature == _lastVisibleModels &&
                Stopwatch.GetElapsedTime(_lastSampleTimestamp).TotalMilliseconds <= MaxReuseMilliseconds)
            {
                _frame = frame;
                return true;
            }

            // Reused frames leave the depth textures in place, so the two textures still refer to real samples.
            if (occlusion)
                (_depth, _prevDepth) = (_prevDepth, _depth);

            RenderTargetBinding[] previousTargets = device.GetRenderTargets();
            Viewport previousViewport = device.Viewport;
            BlendState previousBlend = device.BlendState;
            DepthStencilState previousDepth = device.DepthStencilState;
            RasterizerState previousRaster = device.RasterizerState;
            EffectTechnique previousTechnique = lighting.CurrentTechnique;

            try
            {
                // --- linear camera depth, cleared to the far plane ---
                device.SetRenderTarget(_depth);
                device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.White, 1f, 0);
                device.BlendState = BlendState.Opaque;
                device.DepthStencilState = DepthStencilState.Default;
                device.RasterizerState = RasterizerState.CullNone;

                lighting.CurrentTechnique = casterTechnique;
                lighting.Parameters["AoDepthScale"]?.SetValue(1f / far);
                lighting.Parameters["LightViewProjection"]?.SetValue(viewProjection);
                // Terrain is solid for occlusion: no alpha-test holes through blended tile layers.
                lighting.Parameters["ShadowOpaqueCaster"]?.SetValue(1f);
                world.Terrain.RenderShadowMap(lighting, viewProjection, ambientOcclusion: true);
                lighting.Parameters["ShadowOpaqueCaster"]?.SetValue(0f);
                unchecked { ModelObject.AmbientOcclusionPass++; }
                ModelObject.AmbientOcclusionDepthPass = true;
                try
                {
                    DrawCasters(world, lighting, viewProjection, camera.Target);
                }
                finally
                {
                    ModelObject.AmbientOcclusionDepthPass = false;
                }

                if (!occlusion)
                    return FinishSample();

                // --- occlusion at half size ---
                SpriteBatchScope.ForceReset();
                SpriteBatch sprite = GraphicsManager.Instance!.Sprite;

                device.SetRenderTarget(_ao);
                post.CurrentTechnique = aoTechnique;
                post.Parameters["TexelStep"]?.SetValue(new Vector2(1f / width, 1f / height));
                post.Parameters["ProjScale"]?.SetValue(new Vector2(1f / projection.M11, 1f / projection.M22));
                post.Parameters["AoFar"]?.SetValue(far);
                post.Parameters["AoSkyDepth"]?.SetValue(new Vector2(
                    projection.M43 / (0.99999f + projection.M33) / far,
                    projection.M43 / (0.99998f + projection.M33) / far));
                post.Parameters["InvRadiusSq"]?.SetValue(1f / MathF.Max(4f * Radius * Radius, 1e-6f));
                post.Parameters["AoIntensity"]?.SetValue(intensity);
                post.Parameters["AoProjRadius"]?.SetValue(new Vector2(projection.M11, projection.M22) * (Radius * 0.5f));
                post.Parameters["RotationScale"]?.SetValue(new Vector2(width * 0.25f, height * 0.25f));
                SetTexture(post, "BloomTexture", "BloomSampler", _rotations);
                device.SamplerStates[1] = SamplerState.PointWrap;
                sprite.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone, post);
                sprite.Draw(_depth, new Rectangle(0, 0, width, height), Color.White);
                sprite.End();

                // Filter raw AO and reproject the history in one pass.
                device.SetRenderTarget(_historyNext);
                post.CurrentTechnique = temporalTechnique;
                post.Parameters["HistoryWeight"]?.SetValue(historyUsable ? MathF.Pow(HistoryWeight, sampleAge) : 0f);
                if (historyUsable)
                {
                    Matrix viewToPreviousClip = Matrix.Invert(camera.View) * _prevViewProjection;
                    // Only the columns read by the shader are uploaded. This also keeps the
                    // ps_3_0 uniform registers consecutive when the OpenGL shader is translated.
                    post.Parameters["ViewToPreviousClipX"]?.SetValue(new Vector4(
                        viewToPreviousClip.M11, viewToPreviousClip.M21, viewToPreviousClip.M31, viewToPreviousClip.M41));
                    post.Parameters["ViewToPreviousClipY"]?.SetValue(new Vector4(
                        viewToPreviousClip.M12, viewToPreviousClip.M22, viewToPreviousClip.M32, viewToPreviousClip.M42));
                    post.Parameters["ViewToPreviousClipW"]?.SetValue(new Vector4(
                        viewToPreviousClip.M14, viewToPreviousClip.M24, viewToPreviousClip.M34, viewToPreviousClip.M44));
                }
                SetTexture(post, "BloomTexture", "BloomSampler", _history);
                SetTexture(post, "AoTexture", "AoSampler", _depth);
                SetTexture(post, "HistoryDepthTexture", "HistoryDepthSampler", _prevDepth);
                device.SamplerStates[1] = SamplerState.LinearClamp;
                device.SamplerStates[2] = SamplerState.PointClamp;
                device.SamplerStates[3] = SamplerState.PointClamp;
                sprite.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone, post);
                sprite.Draw(_ao, new Rectangle(0, 0, width, height), Color.White);
                sprite.End();
                SetTexture(post, "BloomTexture", "BloomSampler", null);
                SetTexture(post, "AoTexture", "AoSampler", null);
                SetTexture(post, "HistoryDepthTexture", "HistoryDepthSampler", null);
                device.Textures[1] = null;
                device.Textures[2] = null;
                device.Textures[3] = null;
                (_history, _historyNext) = (_historyNext, _history);

                return FinishSample();
            }
            catch
            {
                _historyValid = false;
                throw;
            }
            finally
            {
                lighting.Parameters["AoDepthScale"]?.SetValue(0f);
                lighting.Parameters["ShadowOpaqueCaster"]?.SetValue(0f);
                lighting.CurrentTechnique = previousTechnique;
                device.SetRenderTargets(previousTargets);
                device.Viewport = previousViewport;
                device.BlendState = previousBlend;
                device.DepthStencilState = previousDepth;
                device.RasterizerState = previousRaster;
                // The pre-pass reused LightViewProjection; give the main pass its shadow matrix back.
                GraphicsManager.Instance?.ShadowMapRenderer?.ApplyShadowParameters(lighting, force: true);
            }

            bool FinishSample()
            {
                _prevViewProjection = viewProjection;
                _historyValid = true;
                _lastRenderedFrame = frame;
                _lastSampleTimestamp = Stopwatch.GetTimestamp();
                _lastWorldId = world.WorldInstanceId;
                _lastVisibleModels = world.VisibleModelSignature;
                _lastTerrainVersion = world.Terrain.GeometryVersion;
                _lastIntensity = intensity;
                _lastRadius = Radius;
                _lastFar = far;
                _lastCrowdDetail = world.HasCrowdedPlayers;
                _frame = frame;
                return true;
            }
        }

        private static void SetTexture(Effect effect, string textureName, string samplerName, Texture2D? texture)
        {
            EffectParameter? parameter = effect.Parameters[textureName] ?? effect.Parameters[samplerName];
            parameter?.SetValue(texture);
        }

        private void DrawCasters(WorldControl world, Effect lighting, Matrix viewProjection, Vector3 focus)
        {
            var terrain = world.Terrain;
            if (terrain == null)
                return;

            var objects = world.VisibleObjects;
            float maxDistSq = CasterDistance * CasterDistance;

            try
            {
                for (int i = 0; i < objects.Count; i++)
                {
                    if (objects[i] is not ModelObject model || model.Status != GameControlStatus.Ready || !model.Visible || model.Hidden)
                        continue;

                    Vector3 p = model.WorldPosition.Translation;
                    float dx = p.X - focus.X;
                    float dy = p.Y - focus.Y;
                    if (dx * dx + dy * dy > maxDistSq)
                        continue;

                    // Leftover map placements buried under the ground must not darken the terrain above them.
                    BoundingBox bounds = model.BoundingBoxWorld;
                    Vector3 center = (bounds.Min + bounds.Max) * 0.5f;
                    if (bounds.Max.Z < terrain.RequestTerrainHeight(center.X, center.Y) - 5f)
                        continue;

                    if (ModelObject.TryQueueStaticMapShadowCaster(model))
                        _instancedCasters.Add(model);
                    else
                        model.DrawShadowCaster(lighting, viewProjection);
                }

                if (_instancedCasters.Count > 0 &&
                    !ModelObject.FlushStaticMapShadowInstancingBatches(lighting, viewProjection, world))
                {
                    foreach (var model in _instancedCasters)
                        model.DrawShadowCaster(lighting, viewProjection);
                }
            }
            finally
            {
                ModelObject.ClearStaticMapShadowInstancingQueues();
                _instancedCasters.Clear();
            }
        }

        private void EnsureTargets(GraphicsDevice device, int width, int height, bool occlusion)
        {
            if (_depth == null || _depth.IsDisposed || _depth.Width != width || _depth.Height != height)
            {
                DisposeTargets();
                _depth = new RenderTarget2D(device, width, height, false, SurfaceFormat.Single, DepthFormat.Depth24, 0, RenderTargetUsage.DiscardContents);
            }
            if (!occlusion || _prevDepth != null)
                return;

            _rotations ??= CreateRotations(device);
            _prevDepth = new RenderTarget2D(device, width, height, false, SurfaceFormat.Single, DepthFormat.Depth24, 0, RenderTargetUsage.DiscardContents);
            _ao = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
            _history = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
            _historyNext = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
            _historyValid = false;
        }

        private void DisposeTargets()
        {
            _depth?.Dispose();
            _prevDepth?.Dispose();
            _ao?.Dispose();
            _history?.Dispose();
            _historyNext?.Dispose();
            _depth = _prevDepth = _ao = _history = _historyNext = null;
            _historyValid = false;
        }

        // Preserve the interleaved angles and phase of the original 4x4 filter. All
        // angles are in the first quadrant, so two UNorm8 channels suffice per component.
        private static Texture2D CreateRotations(GraphicsDevice device)
        {
            var texels = new Color[16];
            for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                float angle = (x * 4 + y) * (MathF.Tau / 128f) + ((x + 2 * y) % 4) * (MathF.Tau / 32f);
                int sin = (int)MathF.Round(MathF.Sin(angle) * 65025f);
                int cos = (int)MathF.Round(MathF.Cos(angle) * 65025f);
                texels[y * 4 + x] = new Color(sin / 255, sin % 255, cos / 255, cos % 255);
            }

            var texture = new Texture2D(device, 4, 4);
            texture.SetData(texels);
            return texture;
        }

        public void Dispose()
        {
            _rotations?.Dispose();
            _rotations = null;
            DisposeTargets();
        }
    }
}
