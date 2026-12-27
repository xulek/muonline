#nullable enable
using System;
using System.Threading.Tasks;
using Client.Main.Content;
using Client.Main.Objects.Effects.Particles;
using Client.Main.Worlds;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Objects.Worlds.Crywolf
{
    // GMCryingWolf2nd uses hidden meshes as emitters. Let placement culling
    // govern emission, and batch all visible anchors into one pool per texture.
    internal sealed class CrywolfSmokeAnchor : WorldObject
    {
        private double _ticks;
        private int _phase;

        public CrywolfSmokeAnchor()
        {
            BoundingBoxLocal = new BoundingBox(new Vector3(-400f), new Vector3(400f));
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (!Visible || World is not Crywolf2World world)
                return;

            _ticks += Math.Min(0.1, gameTime.ElapsedGameTime.TotalSeconds) * 25;
            while (_ticks >= 1)
            {
                _ticks--;
                if (Type == 2)
                {
                    if (MuGame.Random.Next(3) == 0)
                        world.Smoke.CreateParticle(2, Position, Angle, Vector3.One, 21, Scale);
                }
                else if (Type == 5)
                {
                    if (MuGame.Random.Next(2) == 0 && (++_phase & 3) == 2)
                    {
                        world.Sparks.CreateParticle(5, Position, Angle, Vector3.One, 2);
                        world.Plume.CreateParticle(5, Position, Angle, Vector3.One);
                    }
                    if (MuGame.Random.Next(2) == 0 && (++_phase & 3) == 0)
                    {
                        world.Clouds.CreateParticle(5, Position, Angle, Vector3.One, 6);
                        world.Plume.CreateParticle(5, Position, Angle, Vector3.One, 1);
                    }
                }
                else if (_phase-- <= 0)
                {
                    for (int i = 1; i <= 4; i++)
                        world.Clouds.CreateParticle(6, Position, Angle, new Vector3(0.2f), i, Scale);
                    _phase = 29;
                }
            }
        }
    }

    internal sealed class CrywolfSmoke : SourceParticleSystem
    {
        private readonly string _path;
        private Texture2D? _texture;
        private Vector2 _center;

        public CrywolfSmoke(string path) : base(256)
        {
            _path = path;
            MaxDistance = 3500f;
            ScaleGrowth = 0f;
        }

        protected override Texture2D? ParticleTexture => _texture;
        protected override Vector2 ParticleTextureCenter => _center;

        public override async Task LoadContent()
        {
            _texture = await TextureLoader.Instance.PrepareAndGetTexture(_path);
            if (_texture != null)
                _center = new Vector2(_texture.Width, _texture.Height) * 0.5f;
        }

        protected override void OnParticleCreated(ref SourceParticle p)
        {
            var random = MuGame.Random;
            p.Rotation = RandomRange(0f, MathHelper.TwoPi);
            if (p.Type == 2)
            {
                p.LifeTime = 80f / 25f;
                p.Scale *= random.Next(64, 128) * 0.005f;
                p.Gravity = random.Next(60, 92) * 0.1f;
            }
            else if (p.Type == 6)
            {
                p.LifeTime = 30f / 25f;
                p.Position += new Vector3(random.Next(-250, 250), random.Next(-250, 250), random.Next(20, 40));
                p.Scale = random.Next(180, 200) * 0.01f;
            }
            else
            {
                p.LifeTime = random.Next(20, 25) / 25f;
                p.Velocity = new Vector3(random.Next(5, 15) * 0.4f, random.Next(-5, 5) * 0.4f, random.Next(5, 15) * 0.2f);
                p.Scale = RandomRange(0.5f, 0.68f);
                if (p.SubType == 1)
                {
                    p.Scale = RandomRange(1f, 1.9f);
                    p.Velocity *= 0.5f;
                }
                else if (p.SubType is 2 or 6)
                {
                    p.LifeTime = random.Next(25, 30) / 25f;
                    p.Scale = p.SubType == 6 ? 0.2f : 0.5f;
                    p.Velocity.Y = 0f;
                }
            }
            p.MaxLifeTime = p.LifeTime;
        }

        protected override void UpdateLiveParticle(ref SourceParticle p, float dt)
        {
            float step = dt * 25f;
            if (p.Type == 2)
            {
                p.Gravity -= 0.1f * step;
                p.Position += new Vector3(-0.2f, 0f, 1f) * (p.Gravity * step);
                p.Scale -= 0.01f * step;
                if (p.Scale <= 0f)
                    p.Live = false;
            }
            else if (p.Type == 5)
            {
                p.Position += p.Velocity * step;
                if (p.SubType is 2 or 6)
                {
                    p.Velocity.X *= MathF.Pow(0.95f, step);
                    p.Velocity.Z += 0.6f * step;
                    p.Scale += 0.05f * step;
                }
                else
                {
                    p.Velocity.Z += 0.3f * step;
                    p.Scale += (p.SubType == 0 ? 0.07f : 0.09f) * step;
                }
            }
        }

        protected override Color GetParticleColor(in SourceParticle p, float lifeRatio)
        {
            float alpha = p.Type == 6 ? MathF.Sin(MathHelper.Pi * lifeRatio) : lifeRatio;
            return new Color(p.Light.X, p.Light.Y, p.Light.Z, alpha);
        }
    }
}
