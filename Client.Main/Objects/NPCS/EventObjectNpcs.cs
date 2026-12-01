using System.Threading.Tasks;
using Client.Main.Content;
using Microsoft.Xna.Framework;

namespace Client.Main.Objects.NPCS
{
    public abstract class SiegePositionNpc : NPCObject
    {
        protected abstract string ModelPath { get; }
        internal override float InteractionRangeTiles => 1f;

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare(ModelPath);
            await base.Load();
        }

        // OpenMU tracks players standing next to the crown and switches.
        protected override void HandleClick() { }
    }

    [NpcInfo(216, "Crown")]
    public sealed class SiegeCrown : SiegePositionNpc
    {
        protected override string ModelPath => "NPC/NpcCrown.bmd";
    }

    [NpcInfo(217, "Crown Switch 2")]
    public class SiegeCrownSwitch : SiegePositionNpc
    {
        protected override string ModelPath => "NPC/NpcCheckFloor.bmd";
    }

    [NpcInfo(218, "Crown Switch 1")]
    public sealed class SiegeCrownSwitch1 : SiegeCrownSwitch { }

    [NpcInfo(204, "Wolf Statue")]
    public sealed class WolfStatue : NPCObject
    {
        public WolfStatue() => Interactive = false;
        protected override void HandleClick() { }
    }

    public abstract class WolfAltar : NPCObject
    {
        protected WolfAltar()
        {
            // The Crywolf terrain already supplies the altar object.
            BoundingBoxLocal = new BoundingBox(new Vector3(-45, -45, 0), new Vector3(45, 45, 80));
        }

        internal override float InteractionRangeTiles => 0f;
        protected override void HandleClick() =>
            _ = MuGame.Network?.GetCharacterService()?.SendCrywolfContractRequestAsync(NetworkId);
    }

    [NpcInfo(205, "Wolf Altar 1")] public sealed class WolfAltar1 : WolfAltar { }
    [NpcInfo(206, "Wolf Altar 2")] public sealed class WolfAltar2 : WolfAltar { }
    [NpcInfo(207, "Wolf Altar 3")] public sealed class WolfAltar3 : WolfAltar { }
    [NpcInfo(208, "Wolf Altar 4")] public sealed class WolfAltar4 : WolfAltar { }
    [NpcInfo(209, "Wolf Altar 5")] public sealed class WolfAltar5 : WolfAltar { }
}
