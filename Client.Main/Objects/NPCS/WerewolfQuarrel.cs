using Client.Main.Content;
using Client.Main.Controls.UI;
using MUnique.OpenMU.Network.Packets;
using System.Threading.Tasks;

namespace Client.Main.Objects.NPCS
{
    [NpcInfo(407, "Werewolf Quarrel")]
    public class WerewolfQuarrel : NPCObject
    {
        private const uint EntranceFee = 3_000_000;

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare("NPC/WereQuarrel.bmd", "Monster");
            await base.Load();
        }
        protected override void HandleClick()
        {
            var svc = MuGame.Network?.GetCharacterService();
            var state = MuGame.Network?.GetCharacterState();
            if (svc == null)
            {
                return;
            }

            if (state == null)
            {
                RequestDialog.ShowInfo("Character state is not available.");
                return;
            }

            // OpenMU accepts either of the last two steps of Devin's quest.
            if (state.GetLegacyQuestState(5) != LegacyQuestState.Active &&
                state.GetLegacyQuestState(6) != LegacyQuestState.Active)
            {
                RequestDialog.ShowInfo("Devin's third-class quest part 2 or 3 must be active.");
                return;
            }

            if (state.InventoryZen < EntranceFee)
            {
                RequestDialog.ShowInfo("3,000,000 Zen is required.");
                return;
            }

            RequestDialog.Show(
                "Enter Barracks of Balgass for 3,000,000 Zen?",
                onAccept: () => _ = svc.SendEnterOnWerewolfRequestAsync(NetworkId),
                onReject: () => { },
                acceptText: "Enter",
                rejectText: "Cancel");
        }
    }
}
