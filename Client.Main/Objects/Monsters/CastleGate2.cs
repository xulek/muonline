using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(525, "Lion Gate")]
    public class CastleGate2 : ImperialGuardianGate
    {
        public CastleGate2()
        {
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster185.bmd");
            await base.Load();
        }
    }
}
