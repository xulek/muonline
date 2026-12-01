using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(554, "Kentauros Warrior")]
    public class KentaurosWarrior : MonsterObject
    {
        public KentaurosWarrior()
        {
            Scale = 1.3f;
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster199.bmd");
            await base.Load();
        }
    }
}
