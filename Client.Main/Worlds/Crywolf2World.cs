using Client.Main.Core.Utilities;
using Client.Main.Objects.Worlds.Crywolf;
using System.Threading.Tasks;

namespace Client.Main.Worlds
{
    [WorldInfo(35, "Crywolf 2")]
    public class Crywolf2World : S6EventWorldBase
    {
        internal readonly CrywolfSmoke Smoke = new("Effect/smoke01.jpg");
        internal readonly CrywolfSmoke Plume = new("Effect/fi01.jpg");
        internal readonly CrywolfSmoke Sparks = new("Effect/fi02.tga");
        internal readonly CrywolfSmoke Clouds = new("Effect/clouds.jpg");

        public Crywolf2World() : base(worldIndex: 36, name: "Crywolf 2")
        {
        }

        protected override void CreateMapTileObjects()
        {
            base.CreateMapTileObjects();
            MapTileObjects[2] = MapTileObjects[5] = MapTileObjects[6] = typeof(CrywolfSmokeAnchor);
        }

        public override Task Load()
        {
            Objects.Add(Smoke);
            Objects.Add(Plume);
            Objects.Add(Sparks);
            Objects.Add(Clouds);
            return base.Load();
        }
    }
}
