using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(528, "Rush Gate")]
    public class CastleGate4 : ImperialGuardianGate
    {
        public CastleGate4()
        {
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster188.bmd");
            await base.Load();
        }
    }
}
