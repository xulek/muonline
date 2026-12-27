using Client.Main.Controls;
using Client.Main.Core.Utilities;
using Client.Main.Objects.Worlds.Events;
using Client.Main.Objects.Worlds.Karutan;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Worlds
{
    [WorldInfo(80, "Karutan")]
    public class Karutan1World : WalkableWorldControl
    {
        private ScrollingSmokeOverlay _sandOverlay;
        private ObjectAmbientSoundSystem _ambientSoundSystem;

        public Karutan1World() : base(worldIndex: 81) // KARUTAN
        {

        }

        protected override void CreateMapTileObjects()
        {
            base.CreateMapTileObjects();
            KarutanEffects.Register(MapTileObjects);
        }

        public override async Task Load()
        {
            // SourceMain RenderOutSides WD_80/81KARUTAN: single sand02.jpg layer,
            // tint 0.3/0.3/0.25, fastest scroll (WorldTime%100000 * 0.004f), tile 3x2
            _sandOverlay = new ScrollingSmokeOverlay(
                new ScrollingSmokeOverlay.Layer
                {
                    TexturePath = "Object9/sand02.jpg",
                    Tint = new Color(0.3f, 0.3f, 0.25f),
                    USpeed = 0.004f,
                    TileU = 3f,
                    TileV = 2f,
                    Blend = ScrollingSmokeOverlay.LayerBlend.Additive
                });
            await _sandOverlay.Load();

            _ambientSoundSystem = new ObjectAmbientSoundSystem(
                this,
                new Dictionary<int, string>
                {
                    [58] = "Sound/Karutan/Karutan_insect_env.wav",
                    [66] = "Sound/Karutan/Karutan_insect_env.wav"
                },
                maxDistance: 700f,
                intervalMs: 2000.0);
            Objects.Add(_ambientSoundSystem);
            Objects.Add(new KarutanEffects());

            await base.Load();
        }

        public override void AfterLoad()
        {
            Vector2 defaultSpawn = new Vector2(40, 88);
            Walker.Reset();
            bool shouldUseDefaultSpawn = false;
            if (MuGame.Network == null ||
                MuGame.Network.CurrentState == Core.Client.ClientConnectionState.Initial ||
                MuGame.Network.CurrentState == Core.Client.ClientConnectionState.Disconnected)
            {
                shouldUseDefaultSpawn = true;
            }
            else if (Walker.Location == Vector2.Zero)
            {
                shouldUseDefaultSpawn = true;
            }
            if (shouldUseDefaultSpawn)
            {
                Walker.Location = defaultSpawn;
            }
            Walker.MoveTargetPosition = Walker.TargetPosition;
            Walker.Position = Walker.TargetPosition;

            base.AfterLoad();
        }

        public override void DrawAfter(GameTime time)
        {
            base.DrawAfter(time);
            _sandOverlay?.DrawOverlay(time);
        }

        public override void Dispose()
        {
            _sandOverlay?.Dispose();
            _sandOverlay = null;
            if (_ambientSoundSystem != null) { Objects.Remove(_ambientSoundSystem); _ambientSoundSystem.Dispose(); _ambientSoundSystem = null; }
            base.Dispose();
        }
    }
}
