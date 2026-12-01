using System.Threading.Tasks;
using Client.Main.Content;
using Client.Main.Models;

namespace Client.Main.Objects.Monsters
{
    [NpcInfo(200, "Soccer Ball")]
    public sealed class SoccerBall : MonsterObject
    {
        public SoccerBall() => Scale = 1.8f;

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare("Skill/Ball01.bmd");
            await base.Load();
            SetActionSpeed(MonsterActionType.Stop1, 0.5f);
        }
    }
}
