using System.Collections.Generic;
using Client.Main.Content;
using Client.Main.Graphics;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Controllers
{
    public class GraphicsManager : IDisposable
    {
        private GraphicsDevice _graphicsDevice;
        private ContentManager _contentManager;

        public static GraphicsManager Instance { get; private set; } = new GraphicsManager();

        public GraphicsDevice GraphicsDevice => _graphicsDevice;

        public bool IsFXAAEnabled { get; set; } = false;
        public bool IsAlphaRGBEnabled { get; set; } = false;

        public SpriteBatch Sprite { get; private set; }
        public SpriteFont Font { get; private set; }
        public SpriteFont SmallFont { get; private set; }
        public Texture2D Pixel { get; private set; }
        public Texture2D BlackPixel { get; private set; }
        public Texture2D ItemChrome02Texture { get; private set; }
        public Texture2D ItemShiny01Texture { get; private set; }
        public Texture2D ItemChrome01Texture { get; private set; }
        public bool HasItemUpgradeTextures =>
            ItemChrome02Texture != null &&
            ItemShiny01Texture != null &&
            ItemChrome01Texture != null;
        public AlphaTestEffect AlphaTestEffectUI { get; private set; }
        public AlphaTestEffect AlphaTestEffect3D { get; private set; }
        public BasicEffect BasicEffect3D { get; private set; }
        public BasicEffect BoundingBoxEffect3D { get; private set; }
        public Effect AlphaRGBEffect { get; set; }
        /// <summary>Liquid orb of the Modern HUD (HudOrb.fx); null where the effect could not be loaded.</summary>
        public Effect HudOrbEffect { get; private set; }
        public Effect SceneBloomEffect { get; private set; }
        public Effect SceneWaterEffect { get; private set; }
        private Texture2D _worldNoise;
        /// <summary>Terrain grass with the ground shadow mask (GrassShadow.fx); null where it could not be loaded.</summary>
        public Effect GrassShadowEffect { get; private set; }
        public Effect FXAAEffect { get; private set; }
        public Effect GammaCorrectionEffect { get; private set; }

        public RenderTarget2D MainRenderTarget { get; private set; }
        public RenderTarget2D RecoveryRenderTarget { get; private set; }
        public bool HasRecoveryFrame { get; private set; }
        public RenderTarget2D TempTarget1 { get; private set; }
        public RenderTarget2D TempTarget2 { get; private set; }
        private SurfaceFormat _mainRenderTargetFormat;
        private int _mainRenderTargetSampleCount = -1;

        public Effect ShadowEffect { get; private set; }
        public Effect ItemMaterialEffect { get; private set; }
        public Effect MonsterMaterialEffect { get; private set; }
        public Effect DynamicLightingEffect { get; private set; }
        public ShadowMapRenderer ShadowMapRenderer { get; private set; }
        
        private static readonly SamplerState HighQualityClampSampler = new()
        {
            Filter = TextureFilter.Anisotropic,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaxAnisotropy = 8
        };

        private static readonly SamplerState HighQualityWrapSampler = new()
        {
            Filter = TextureFilter.Anisotropic,
            AddressU = TextureAddressMode.Wrap,
            AddressV = TextureAddressMode.Wrap,
            AddressW = TextureAddressMode.Wrap,
            MaxAnisotropy = 8
        };

        // RasterizerState cache to avoid per-mesh allocations
        private static readonly Dictionary<(float bias, CullMode cull), RasterizerState> _rasterizerCache = new();
        
        // Cached DepthStencilState for highlight rendering to avoid allocations
        // Same state as DepthStencilState.DepthRead (depth test, no writes). Sharing the instance lets the device
        // skip the switch between blend meshes and the depth-read passes and batches that use the built-in one.
        public static readonly DepthStencilState ReadOnlyDepth = DepthStencilState.DepthRead;

        public void Init(GraphicsDevice graphicsDevice, ContentManager content)
        {
            _graphicsDevice = graphicsDevice;
            _contentManager = content;

            // Initialize resources needed for the game
            BMDLoader.Instance.SetGraphicsDevice(_graphicsDevice);
            TextureLoader.Instance.SetGraphicsDevice(_graphicsDevice);
            DynamicBufferPool.SetGraphicsDevice(_graphicsDevice);

            Pixel = new Texture2D(_graphicsDevice, 1, 1);
            Pixel.SetData(new[] { Color.White });

            BlackPixel = new Texture2D(_graphicsDevice, 1, 1);
            BlackPixel.SetData(new[] { Color.Transparent });

            InitializeItemUpgradeTextures();

            // Full-screen render targets are allocated lazily only when resolution
            // scaling, MSAA or post-processing actually needs them.

            AlphaRGBEffect = LoadEffect("AlphaRGB");
            FXAAEffect = LoadEffect("FXAA");
            ShadowEffect = LoadEffect("Shadow");
            GammaCorrectionEffect = LoadEffect("GammaCorrection");
            HudOrbEffect = LoadEffect("HudOrb");
            SceneBloomEffect = LoadEffect("SceneBloom");
            SceneWaterEffect = LoadEffect("SceneWater");
            GrassShadowEffect = LoadEffect("GrassShadow");
            _itemTime = _monsterTime = float.NaN;
            ItemMaterialEffect = LoadEffect("ItemMaterial");
            ItemMaterialEffect?.Parameters["GlowColor"]?.SetValue(new Vector3(0.6f, 0.5f, 0.0f));
            MonsterMaterialEffect = LoadEffect("MonsterMaterial");
            DynamicLightingEffect = LoadEffect("DynamicLighting");
            BindWorldNoise(DynamicLightingEffect);
            BindWorldNoise(SceneWaterEffect);
            DynamicLightingEffect?.Parameters["MaterialTint"]?.SetValue(Vector3.One);
            ShadowMapRenderer = new ShadowMapRenderer(_graphicsDevice);

            InitializeFXAAEffect();

            AlphaTestEffectUI = new AlphaTestEffect(_graphicsDevice)
            {
                VertexColorEnabled = true,
                Projection = Matrix.CreateOrthographicOffCenter(0, _graphicsDevice.Viewport.Width, _graphicsDevice.Viewport.Height, 0, 0, 1),
                View = Matrix.Identity,
                World = Matrix.Identity,
                ReferenceAlpha = (int)(255 * 0.25f)
            };

            AlphaTestEffect3D = new AlphaTestEffect(_graphicsDevice)
            {
                VertexColorEnabled = true,
                World = Matrix.Identity,
                AlphaFunction = CompareFunction.Greater,
                ReferenceAlpha = (int)(255 * 0.01f)
            };

            BasicEffect3D = new BasicEffect(_graphicsDevice)
            {
                TextureEnabled = true,
                VertexColorEnabled = true,
                World = Matrix.Identity
            };

            BoundingBoxEffect3D = new BasicEffect(_graphicsDevice)
            {
                VertexColorEnabled = true,
                View = Camera.Instance.View,
                Projection = Camera.Instance.Projection,
                World = Matrix.Identity
            };

            Sprite = new SpriteBatch(_graphicsDevice);
            Font = _contentManager.Load<SpriteFont>(Constants.FONT_NAME);
            SmallFont = string.Equals(Constants.FONT_NAME, "Arial", StringComparison.OrdinalIgnoreCase)
                ? _contentManager.Load<SpriteFont>("ArialSmall")
                : null;
            LoadUiFonts();
        }

        // UI fonts rasterised at several pixel sizes (ArialUi*.spritefont): text is drawn from the one closest to its
        // size on screen, so glyphs are scaled by almost 1 instead of shrinking or stretching one bitmap.
        private static readonly int[] UiFontSizes = { 9, 10, 11, 13, 15, 17, 19, 22, 26, 30, 35, 42 };
        private SpriteFont[] _uiFonts;

        private void LoadUiFonts()
        {
            if (!string.Equals(Constants.FONT_NAME, "Arial", StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                var fonts = new SpriteFont[UiFontSizes.Length];
                for (int i = 0; i < UiFontSizes.Length; i++)
                    fonts[i] = _contentManager.Load<SpriteFont>("ArialUi" + UiFontSizes[i]);
                _uiFonts = fonts;
            }
            catch (Exception ex)
            {
                MuGame.AppLoggerFactory?.CreateLogger<GraphicsManager>().LogWarning(ex, "UI font sizes unavailable; using the base font.");
                _uiFonts = null;
            }
        }

        /// <summary>
        /// Font for text of <paramref name="desiredSize"/> (virtual UI units) and the scale to draw it with. The font is
        /// the rasterised size nearest to the text's size in screen pixels (the UI transform scales virtual units).
        /// </summary>
        public static SpriteFont GetUiFont(float desiredSize, out float scale)
        {
            const float smallFontSize = 14f;
            GraphicsManager manager = Instance;

            if (manager?._uiFonts != null)
            {
                SpriteFont font = GetScreenFont(desiredSize * MathF.Max(0.01f, UiScaler.Scale), out float pixelScale);
                scale = pixelScale / MathF.Max(0.01f, UiScaler.Scale);
                return font;
            }

            if (desiredSize <= smallFontSize && manager?.SmallFont != null)
            {
                scale = desiredSize / smallFontSize;
                return manager.SmallFont;
            }

            scale = desiredSize / Constants.BASE_FONT_SIZE;
            return manager?.Font;
        }

        /// <summary>
        /// Font for text <paramref name="pixels"/> high on screen, drawn without a UI transform (world nameplates,
        /// labels over characters), and the scale to draw it with.
        /// </summary>
        public static SpriteFont GetScreenFont(float pixels, out float scale)
        {
            GraphicsManager manager = Instance;
            if (manager?._uiFonts is { } fonts)
            {
                int best = 0;
                float bestError = float.MaxValue;
                for (int i = 0; i < UiFontSizes.Length; i++)
                {
                    // Prefer shrinking slightly over enlarging (enlarged glyphs go soft).
                    float ratio = pixels / UiFontSizes[i];
                    float error = ratio > 1f ? (ratio - 1f) * 1.6f : 1f - ratio;
                    if (error < bestError)
                    {
                        bestError = error;
                        best = i;
                    }
                }
                scale = pixels / UiFontSizes[best];
                return fonts[best];
            }

            scale = pixels / Constants.BASE_FONT_SIZE;
            return manager?.Font;
        }

        private void BindWorldNoise(Effect effect)
        {
            var parameter = effect?.Parameters["WorldNoiseTexture"] ?? effect?.Parameters["WorldNoiseSampler"];
            if (parameter == null)
                return;

            if (_worldNoise == null || _worldNoise.IsDisposed || _worldNoise.GraphicsDevice != _graphicsDevice)
            {
                _worldNoise?.Dispose();
                // Covers the entire terrain at the highest frequency (0.011 * 25600 + 7.3).
                // Pack the fractional hash into RG to retain precision under bilinear filtering.
                const int size = 512;
                var data = new Color[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float hash = MathF.Sin(x * 127.1f + y * 311.7f) * 43758.5453f;
                    int packed = (int)MathF.Round((hash - MathF.Floor(hash)) * 65025f);
                    data[y * size + x] = new Color(packed / 255, packed % 255, 0, 255);
                }
                _worldNoise = new Texture2D(_graphicsDevice, size, size);
                _worldNoise.SetData(data);
            }

            parameter.SetValue(_worldNoise);
        }

        // Previews and instanced batches share the world effects. Only update when the
        // animation timestamp changes, including when a preview supplies its own time.
        private float _itemTime = float.NaN;
        private float _monsterTime = float.NaN;

        internal void SetItemAnimation(float time)
        {
            if (_itemTime == time)
                return;

            var parameters = ItemMaterialEffect.Parameters;
            parameters["Time"]?.SetValue(time); // Android and prebuilt effects
            if (parameters["ItemMotion"] is { } motion)
            {
                float wave = time * 0.1f;
                float wave2 = time * 0.2f;
                float sin2 = MathF.Sin(time * 2f);
                motion.SetValue(new Vector4(wave - MathF.Floor(wave), (wave2 - MathF.Floor(wave2)) * 1.2f - 0.4f,
                                            MathF.Cos(time), sin2));
                parameters["ItemPulse"].SetValue(new Vector3(
                    MathF.Sin(time * 4f) * 0.15f + 0.6f, sin2 * 0.5f + 0.5f, MathF.Max(0f, MathF.Sin(time) * 0.5f + 0.4f)));
            }
            _itemTime = time;
        }

        internal void SetMonsterAnimation(float time)
        {
            if (_monsterTime == time)
                return;

            var parameters = MonsterMaterialEffect.Parameters;
            parameters["Time"]?.SetValue(time);
            if (parameters["GlowMotion"] is { } motion)
            {
                float sin4 = MathF.Sin(time * 4f);
                motion.SetValue(new Vector3((1f + MathF.Sin(time * 1.5f)) * 0.03f + 0.97f, time * 20f,
                                            (1f + sin4) * 0.1f + 0.8f));
                parameters["GhostOffsets12"].SetValue(new Vector4(
                    sin4 * 0.035f, MathF.Cos(time * 3.5f) * 0.035f,
                    MathF.Sin(time * 5.5f + 2.1f) * 0.025f, MathF.Cos(time * 4.8f + 1.8f) * 0.025f));
                parameters["GhostOffsets34"].SetValue(new Vector4(
                    MathF.Sin(time * 6.2f + 4.2f) * 0.02f, MathF.Cos(time * 5.9f + 3.7f) * 0.02f,
                    MathF.Sin(time * 3.3f + 1.1f) * 0.015f, MathF.Cos(time * 6.7f + 2.3f) * 0.015f));
            }
            _monsterTime = time;
        }

        private void InitializeFXAAEffect()
        {
            FXAAEffect?.Parameters["Resolution"]?.SetValue(new Vector2(_graphicsDevice.Viewport.Width, _graphicsDevice.Viewport.Height));
        }


        public void UpdateRenderScale()
        {
            DisposeRenderTargets();

            // Targets are recreated lazily on the next frame if required.

            // Update UiScaler with new render scale (not yet when settings are restored before the device exists:
            // the scale is picked up when the targets are first created).
            var settings = MuGame.AppSettings?.Graphics;
            if (settings != null && _graphicsDevice != null)
            {
                int actualWidth = Math.Max(1, _graphicsDevice.PresentationParameters.BackBufferWidth);
                int actualHeight = Math.Max(1, _graphicsDevice.PresentationParameters.BackBufferHeight);
                // Keep the current mode: Android configures Stretch at startup, and resetting it to the
                // default Uniform here letterboxed the UI after every quality/scale change.
                UiScaler.Configure(
                    actualWidth,
                    actualHeight,
                    settings.UiVirtualWidth,
                    settings.UiVirtualHeight,
                    UiScaler.Mode);
            }
        }

        /// <summary>
        /// Gets the appropriate SamplerState based on quality settings.
        /// </summary>
        public static SamplerState GetQualitySamplerState()
        {
            if (Constants.HIGH_QUALITY_TEXTURES)
            {
                return HighQualityClampSampler;
            }
            return SamplerState.PointClamp;
        }

        /// <summary>
        /// Gets the appropriate SamplerState for linear sampling based on quality settings.
        /// </summary>
        public static SamplerState GetQualityLinearSamplerState()
        {
            if (Constants.HIGH_QUALITY_TEXTURES)
            {
                return HighQualityClampSampler;
            }
            return SamplerState.LinearClamp;
        }

        public static SamplerState GetQualityLinearWrapSamplerState()
        {
            if (Constants.HIGH_QUALITY_TEXTURES)
            {
                return HighQualityWrapSampler;
            }
            return SamplerState.LinearWrap;
        }

        public void EnsureRenderTargets(bool requireTempTarget1, bool requireTempTarget2, bool requireRecoveryTarget = false,
            bool worldGlowHandlesMsaa = false)
        {
            PresentationParameters pp = _graphicsDevice.PresentationParameters;
            int backBufferWidth = Math.Max(1, pp.BackBufferWidth);
            int backBufferHeight = Math.Max(1, pp.BackBufferHeight);
            int targetWidth = Math.Max(1, (int)MathF.Round(backBufferWidth * Constants.RENDER_SCALE));
            int targetHeight = Math.Max(1, (int)MathF.Round(backBufferHeight * Constants.RENDER_SCALE));
            SurfaceFormat renderTargetFormat = Constants.MSAA_ENABLED ? SurfaceFormat.Color : pp.BackBufferFormat;
            // World glow resolves its own geometry target before writing the colour image here.
            bool glowCanRender = worldGlowHandlesMsaa && targetWidth >= SceneBloom.MinimumSceneDimension &&
                                 targetHeight >= SceneBloom.MinimumSceneDimension;
            int sampleCount = Constants.MSAA_ENABLED && !glowCanRender ? Constants.MSAA_SAMPLES : 0;

            bool recreateMain = !IsTargetValid(MainRenderTarget, targetWidth, targetHeight) ||
                                (requireRecoveryTarget && !IsTargetValid(RecoveryRenderTarget, targetWidth, targetHeight)) ||
                                _mainRenderTargetFormat != renderTargetFormat ||
                                _mainRenderTargetSampleCount != sampleCount;
            if (recreateMain)
            {
                DisposeRenderTargets();
                MainRenderTarget = CreateSceneRenderTarget(
                    targetWidth,
                    targetHeight,
                    renderTargetFormat,
                    sampleCount);

                if (requireRecoveryTarget)
                {
                    RecoveryRenderTarget = CreateSceneRenderTarget(
                        targetWidth,
                        targetHeight,
                        renderTargetFormat,
                        sampleCount);
                }

                InitializeSceneTarget(MainRenderTarget, targetWidth, targetHeight);
                if (RecoveryRenderTarget != null)
                    InitializeSceneTarget(RecoveryRenderTarget, targetWidth, targetHeight);

                HasRecoveryFrame = false;
                _mainRenderTargetFormat = renderTargetFormat;
                _mainRenderTargetSampleCount = sampleCount;
            }

            if (requireTempTarget1 && !IsTargetValid(TempTarget1, targetWidth, targetHeight))
            {
                TempTarget1?.Dispose();
                TempTarget1 = new RenderTarget2D(
                    _graphicsDevice, targetWidth, targetHeight, false, SurfaceFormat.Color, DepthFormat.None);
            }

            if (requireTempTarget2 && !IsTargetValid(TempTarget2, targetWidth, targetHeight))
            {
                TempTarget2?.Dispose();
                TempTarget2 = new RenderTarget2D(
                    _graphicsDevice, targetWidth, targetHeight, false, SurfaceFormat.Color, DepthFormat.None);
            }
        }


        private RenderTarget2D CreateSceneRenderTarget(
            int width,
            int height,
            SurfaceFormat format,
            int sampleCount)
        {
            return new RenderTarget2D(
                _graphicsDevice,
                width,
                height,
                false,
                format,
                DepthFormat.Depth24,
                sampleCount,
                RenderTargetUsage.PreserveContents);
        }

        private void InitializeSceneTarget(RenderTarget2D target, int width, int height)
        {
            if (target == null)
                return;

            RenderTargetBinding[] previousTargets = _graphicsDevice.GetRenderTargets();
            Viewport previousViewport = _graphicsDevice.Viewport;
            _graphicsDevice.SetRenderTarget(target);
            _graphicsDevice.Viewport = new Viewport(0, 0, width, height);
            _graphicsDevice.Clear(new Color(12, 12, 20));
            if (previousTargets == null || previousTargets.Length == 0)
                _graphicsDevice.SetRenderTarget(null);
            else
                _graphicsDevice.SetRenderTargets(previousTargets);
            _graphicsDevice.Viewport = previousViewport;
        }

        public void CommitSceneFrame()
        {
            if (MainRenderTarget == null || RecoveryRenderTarget == null)
                return;

            RenderTarget2D completedFrame = MainRenderTarget;
            MainRenderTarget = RecoveryRenderTarget;
            RecoveryRenderTarget = completedFrame;
            HasRecoveryFrame = true;
        }

        private static bool IsTargetValid(RenderTarget2D target, int width, int height)
            => target != null && !target.IsDisposed && target.Width == width && target.Height == height;

        private void DisposeRenderTargets()
        {
            MainRenderTarget?.Dispose();
            RecoveryRenderTarget?.Dispose();
            TempTarget1?.Dispose();
            TempTarget2?.Dispose();
            MainRenderTarget = null;
            RecoveryRenderTarget = null;
            HasRecoveryFrame = false;
            TempTarget1 = null;
            TempTarget2 = null;
            _mainRenderTargetFormat = default;
            _mainRenderTargetSampleCount = -1;
        }

        /// <summary>Effects that failed to load, with the error (also shown by the stress harness).</summary>
        public Dictionary<string, string> EffectLoadErrors { get; } = new();

        private Effect LoadEffect(string effectName)
        {
            try
            {
#if ANDROID
                if (effectName is "DynamicLighting" or "ItemMaterial" or "MonsterMaterial")
                    return AndroidEffectLoader.Load(_contentManager, effectName);
#endif
                return _contentManager.Load<Effect>(effectName);
            }
            catch (Exception ex)
            {
                EffectLoadErrors[effectName] = ex.GetBaseException().Message;
                MuGame.AppLoggerFactory?.CreateLogger<GraphicsManager>().LogWarning(
                    ex, "Could not load effect {EffectName}", effectName);
                return null;
            }
        }

        private void InitializeItemUpgradeTextures()
        {
            ItemChrome02Texture = LoadRuntimeTexture("Effect/Chrome02.jpg");
            ItemShiny01Texture = LoadRuntimeTexture("Effect/Shiny01.jpg");
            ItemChrome01Texture = LoadRuntimeTexture("Effect/Chrome01.jpg");
        }

        private static Texture2D LoadRuntimeTexture(string path)
        {
            try
            {
                TextureLoader.Instance.Prepare(path).GetAwaiter().GetResult();
                return TextureLoader.Instance.GetTexture2D(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Item material texture {path} could not be loaded: {ex.Message}");
                return null;
            }
        }

        public void SwapTargets(ref RenderTarget2D source, ref RenderTarget2D destination)
        {
            source = destination;
            destination = (destination == TempTarget1) ? TempTarget2 : TempTarget1;
        }

        public void Dispose()
        {
            Objects.ModelObject.DisposeEquipmentInstancing();
            DisposeRenderTargets();
            Pixel?.Dispose();
            BlackPixel?.Dispose();
            _worldNoise?.Dispose();
            _worldNoise = null;
            ShadowMapRenderer?.Dispose();

            AlphaRGBEffect?.Dispose();
            FXAAEffect?.Dispose();
            ShadowEffect?.Dispose();
            DynamicLightingEffect?.Dispose();
            ItemMaterialEffect?.Dispose();
            MonsterMaterialEffect?.Dispose();
            AlphaTestEffect3D?.Dispose();
            BoundingBoxEffect3D?.Dispose();
            BasicEffect3D?.Dispose();
            
            // Dispose cached rasterizer states
            foreach (var state in _rasterizerCache.Values)
                state.Dispose();
            _rasterizerCache.Clear();
        }
        
        /// <summary>
        /// Gets a cached RasterizerState with the specified depth bias and cull mode to avoid per-mesh allocations.
        /// PERFORMANCE: This eliminates expensive RasterizerState creation during rendering.
        /// </summary>
        public static RasterizerState GetCachedRasterizerState(float depthBias, CullMode cullMode, RasterizerState template = null)
        {
            // Normalize depth bias to common values to improve cache hit rate
            float normalizedBias = depthBias == 0f ? 0f : 
                                 Math.Abs(depthBias) < 0.00001f ? -0.00002f : depthBias;
            
            var key = (normalizedBias, cullMode);
            
            if (_rasterizerCache.TryGetValue(key, out var cachedState))
                return cachedState;

            // Create new state and cache it
            var newState = new RasterizerState
            {
                CullMode = cullMode,
                FillMode = template?.FillMode ?? FillMode.Solid,
                DepthBias = normalizedBias,
                SlopeScaleDepthBias = normalizedBias * 0.1f
            };
            
            _rasterizerCache[key] = newState;
            return newState;
        }
    }
}
