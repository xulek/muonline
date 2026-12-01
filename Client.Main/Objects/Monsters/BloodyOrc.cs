using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(549, "Bloody Orc")]
    public class BloodyOrc : MonsterObject
    {
        public BloodyOrc()
        {
            Scale = 1.35f;
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster194.bmd");
            await base.Load();
        }
    }
}
