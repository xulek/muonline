using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(550, "Bloody Death Rider")]
    public class BloodyDeathRider : MonsterObject
    {
        public BloodyDeathRider()
        {
            Scale = 1.2f;
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster195.bmd");
            await base.Load();
        }
    }
}
