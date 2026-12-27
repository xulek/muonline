#nullable enable
using System;
using System.Threading.Tasks;
using Client.Main.Content;
using Client.Main.Controllers;
using Client.Main.Graphics;
using Client.Main.Objects.Effects.Joints;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Objects.Worlds.Karutan
{
    // GMKarutan1::MoveObject hides the emitter meshes. Keep the actual placements
    // for frustum culling, without loading or drawing the invisible BMDs.
    internal sealed class KarutanEmitter : WorldObject
    {
        private struct Puff
        {
            public Vector3 Position;
            public float Rotation, Scale, Speed, Life;
            public bool Ember;
        }

        private Puff[] _puffs = Array.Empty<Puff>();
        private int _next;

        public KarutanEmitter()
        {
            BoundingBoxLocal = new BoundingBox(new Vector3(-400f), new Vector3(400f));
        }

        public override Task LoadContent()
        {
            // Clouds persist while the anchor is visible. Scatter once, not every frame.
            _puffs = new Puff[Type switch { 115 => 20, 118 => 4, 114 => 30, _ => 60 }];
            if (Type is 115 or 118)
            {
                var random = new Random(HashCode.Combine(Position, Type));
                foreach (ref var p in _puffs.AsSpan())
                {
                    p.Position = Position + new Vector3(random.Next(-250, 250), random.Next(-250, 250), random.Next(20, 40));
                    p.Scale = random.Next(180, 200) * 0.01f;
                    p.Speed = random.Next(1000);
                }
            }
            return base.LoadContent();
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (!Visible || Type is 115 or 118)
                return;

            var fps = FPSCounter.Instance;
            float step = fps.FPS_ANIMATION_FACTOR;
            foreach (ref var p in _puffs.AsSpan())
            {
                if (p.Life <= 0f)
                    continue;
                p.Life -= step;
                if (p.Ember)
                {
                    p.Scale += 0.09f * step;
                    continue;
                }
                p.Speed -= (Type == 114 ? 0.1f : 0.04f) * step;
                p.Position.Z += p.Speed * step;
                p.Scale += (Type == 114 ? -0.005f : 0.04f) * step;
                if (Type == 116)
                    p.Position.X += p.Speed * MathF.Sin((float)fps.WorldTime) * 0.05f * step;
            }

            if (fps.RandFPSCheck(Type == 114 ? 3 : 8))
            {
                Spawn(false);
                if (Type == 116)
                    Spawn(true);
            }
        }

        private void Spawn(bool ember)
        {
            ref Puff p = ref _puffs[_next];
            _next = (_next + 1) % _puffs.Length;
            p.Position = Position;
            p.Rotation = MuGame.Random.Next(360);
            p.Ember = ember;
            p.Life = Type == 114 ? 30f : ember ? 20f : 60f;
            p.Scale = Type == 114 ? Scale + 0.6f : MuGame.Random.Next(64, 128) * (ember ? 0.01f : 0.005f * Scale);
            p.Speed = Type == 114 ? MuGame.Random.Next(5, 8) : MuGame.Random.Next(30, 46) * 0.1f;
        }

        internal void DrawPuffs(SourceQuadBatch batch, float time)
        {
            foreach (ref readonly var p in _puffs.AsSpan())
            {
                if (Type is 115 or 118)
                {
                    var tint = Type == 115 ? new Vector3(0.04f) : new Vector3(0.27f, 0.2f, 0.1f);
                    batch.AddSprite(p.Position + Vector3.UnitZ * (20f * MathF.Sin((time + p.Speed) / 5000f)), p.Scale, tint);
                }
                else if (p.Life > 0f)
                {
                    Vector3 tint;
                    if (Type == 114)
                    {
                        float glow = 0.2f * MathF.Pow(1.1f, MathF.Min(10f, 30f - p.Life));
                        tint = new Vector3(glow * MathF.Pow(1.2f, MathF.Min(0f, p.Life - 8f)));
                    }
                    else
                    {
                        tint = p.Ember ? new Vector3(1f, 0.5f, 0.1f) * (p.Life / 20f)
                                       : new Vector3(0.5f, 0.9f, 0.5f) * (p.Life / 50f);
                    }
                    batch.AddSprite(p.Position, p.Scale, tint, p.Rotation);
                }
            }
        }
    }

    // Both Karutan worlds share GMKarutan1::UpdateObjectEffects. Use one batch
    // per world and resolve glints from the animated bones after their update.
    internal sealed class KarutanEffects : EffectObject
    {
        private readonly SourceQuadBatch _batch = new(128);
        private Texture2D? _shiny, _light, _spark, _waterfall, _cloud, _smoke;

        public KarutanEffects() => IsTransparent = true;

        public static void Register(Type[] tiles)
        {
            tiles[114] = tiles[115] = tiles[116] = tiles[118] = typeof(KarutanEmitter);
        }

        public override async Task LoadContent()
        {
            await base.LoadContent();
            _batch.Initialize(GraphicsDevice);
            var loader = TextureLoader.Instance;
            _shiny = await loader.PrepareAndGetTexture("Effect/shiny05.jpg");
            _light = await loader.PrepareAndGetTexture("Effect/flare01.jpg");
            _spark = await loader.PrepareAndGetTexture("Effect/Spark03.jpg");
            _waterfall = await loader.PrepareAndGetTexture("Effect/waterFall3.jpg");
            _cloud = await loader.PrepareAndGetTexture("Effect/clouds.jpg");
            _smoke = await loader.PrepareAndGetTexture("Effect/smoke01.jpg");
        }

        public override void DrawAfter(GameTime gameTime)
        {
            base.DrawAfter(gameTime);
            if (!Visible || World == null)
                return;

            float time = (float)gameTime.TotalGameTime.TotalMilliseconds;
            float pulse = MathF.Abs(MathF.Sin(time * 0.0004f)) * 0.4f;
            var visible = World.VisibleObjects;
            Texture2D? active = null;
            for (int i = 0; i < visible.Count; i++)
            {
                var obj = visible[i];
                if (!obj.IsMapPlacementObject || !obj.Visible)
                    continue;
                if (obj is KarutanEmitter emitter)
                {
                    if (Use(obj.Type switch { 114 => _waterfall, 116 => _smoke, _ => _cloud }))
                        emitter.DrawPuffs(_batch, time);
                }
                else if (obj is MapTileObject model && obj.Type is 66 or 72)
                {
                    var bones = model.GetBoneTransforms();
                    if (obj.Type == 66 && bones is { Length: > 14 } && Use(_shiny))
                    {
                        var tint = new Vector3(1.9f, 1.1f, 1.1f) * pulse;
                        _batch.AddSprite(Vector3.Transform(new Vector3(10, 0, -6), bones[13] * obj.WorldPosition), 1.2f, tint);
                        _batch.AddSprite(Vector3.Transform(new Vector3(10, 0, 6), bones[14] * obj.WorldPosition), 1.2f, tint);
                    }
                    else if (obj.Type == 72 && bones is { Length: > 11 })
                    {
                        var tint = new Vector3(1.3f, 1.3f, 1.9f) * pulse;
                        var a = Vector3.Transform(new Vector3(20, 0, 0), bones[11] * obj.WorldPosition);
                        var b = Vector3.Transform(new Vector3(20, 0, 0), bones[7] * obj.WorldPosition);
                        if (Use(_light))
                            _batch.AddSprite(a, 2f, tint);
                        if (Use(_spark))
                        {
                            _batch.AddSprite(a, 1.5f, new Vector3(0.15f));
                            _batch.AddSprite(b, 4f, tint);
                            _batch.AddSprite(b, 1.5f, new Vector3(0.15f));
                        }
                    }
                }
            }
            if (active != null)
                _batch.End();

            bool Use(Texture2D? texture)
            {
                if (texture == null || texture.IsDisposed)
                    return false;
                if (active == texture)
                    return true;
                if (active != null)
                    _batch.End();
                active = _batch.Begin(texture, Blendings.OneOneAdditive, DepthStencilState.DepthRead, SamplerState.LinearClamp)
                    ? texture : null;
                return active != null;
            }
        }

        public override void Dispose()
        {
            _batch.Dispose();
            base.Dispose();
        }
    }
}
