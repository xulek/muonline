using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(524, "Evil Gate")]
    public class CastleGate1 : ImperialGuardianGate
    {
        public CastleGate1()
        {
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster184.bmd");
            await base.Load();
        }
    }
}
