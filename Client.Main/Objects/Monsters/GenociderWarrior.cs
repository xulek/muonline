using Client.Main.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(556, "Genocider Warrior")]
    public class GenociderWarrior : MonsterObject
    {
        public GenociderWarrior()
        {
            Scale = 1.35f;
        }

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare($"Monster/Monster201.bmd");
            await base.Load();
        }
    }
}
