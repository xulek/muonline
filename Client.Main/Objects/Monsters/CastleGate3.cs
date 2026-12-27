using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(527, "Star Gate")]
    public class CastleGate3 : ImperialGuardianGate
    {
        public CastleGate3()
        {
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster187.bmd");
            await base.Load();
        }
    }
}
