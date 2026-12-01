using System.Threading.Tasks;
using Client.Main.Content;
using Client.Main.Core.Utilities;
using Client.Main.Models;
using Client.Main.Objects.Player;

namespace Client.Main.Objects.Monsters
{
    public abstract class ChaosCastleMonster : SoundMonsterObject
    {
        private readonly bool _wizard;
        public string ModelPath { get; }

        protected ChaosCastleMonster(bool ranged)
        {
            // SourceMain5.2 uses the same warrior model, and a choice of elf or wizard, for each tier.
            _wizard = ranged && MuGame.Random.Next(2) == 0;
            ModelPath = ranged
                ? (_wizard ? "Monster/Monster73.bmd" : "Monster/Monster72.bmd")
                : "Monster/Monster71.bmd";
            RenderShadow = true;

            if (!ranged)
            {
                AddWeapon(0, 16, 33);
                AddWeapon(0, 16, 42);
            }
            else if (_wizard)
            {
                AddWeapon(5, 5, 33);
            }
            else
            {
                AddWeapon(4, 19, 33);
            }
        }

        private void AddWeapon(byte group, short number, int bone)
        {
            Children.Add(new WeaponObject
            {
                ParentBoneLink = bone,
                LinkParentAnimation = false,
                IsRightHand = bone == 33,
                MaterialItemGroup = group,
                MaterialItemIndex = number
            });
        }

        protected override string AttackSoundPath =>
            _wizard ? "Sound/mOrcArcherAttack1.wav" : "Sound/mOrcCapAttack1.wav";

        protected override string DamageSoundPath => AttackSoundPath;

        public override async Task Load()
        {
            Model = await BMDLoader.Instance.Prepare(ModelPath);
            foreach (WeaponObject weapon in Children)
            {
                var item = ItemDatabase.GetItemDefinition((byte)weapon.MaterialItemGroup, (short)weapon.MaterialItemIndex);
                if (!string.IsNullOrEmpty(item?.TexturePath))
                    weapon.Model = await BMDLoader.Instance.Prepare(item.TexturePath);
            }

            await base.Load();
            SetActionSpeed(MonsterActionType.Walk, 0.3f);
            SetActionSpeed(MonsterActionType.Attack1, _wizard ? 0.4f : 0.5f);
            SetActionSpeed(MonsterActionType.Attack2, _wizard ? 0.4f : 0.5f);
        }
    }

    [NpcInfo(162, "Chaos Castle 1")] internal sealed class ChaosCastleMonster162 : ChaosCastleMonster { public ChaosCastleMonster162() : base(false) { } }
    [NpcInfo(163, "Chaos Castle 2")] internal sealed class ChaosCastleMonster163 : ChaosCastleMonster { public ChaosCastleMonster163() : base(true) { } }
    [NpcInfo(164, "Chaos Castle 3")] internal sealed class ChaosCastleMonster164 : ChaosCastleMonster { public ChaosCastleMonster164() : base(false) { } }
    [NpcInfo(165, "Chaos Castle 4")] internal sealed class ChaosCastleMonster165 : ChaosCastleMonster { public ChaosCastleMonster165() : base(true) { } }
    [NpcInfo(166, "Chaos Castle 5")] internal sealed class ChaosCastleMonster166 : ChaosCastleMonster { public ChaosCastleMonster166() : base(false) { } }
    [NpcInfo(167, "Chaos Castle 6")] internal sealed class ChaosCastleMonster167 : ChaosCastleMonster { public ChaosCastleMonster167() : base(true) { } }
    [NpcInfo(168, "Chaos Castle 7")] internal sealed class ChaosCastleMonster168 : ChaosCastleMonster { public ChaosCastleMonster168() : base(false) { } }
    [NpcInfo(169, "Chaos Castle 8")] internal sealed class ChaosCastleMonster169 : ChaosCastleMonster { public ChaosCastleMonster169() : base(true) { } }
    [NpcInfo(170, "Chaos Castle 9")] internal sealed class ChaosCastleMonster170 : ChaosCastleMonster { public ChaosCastleMonster170() : base(false) { } }
    [NpcInfo(171, "Chaos Castle 10")] internal sealed class ChaosCastleMonster171 : ChaosCastleMonster { public ChaosCastleMonster171() : base(true) { } }
    [NpcInfo(172, "Chaos Castle 11")] internal sealed class ChaosCastleMonster172 : ChaosCastleMonster { public ChaosCastleMonster172() : base(false) { } }
    [NpcInfo(173, "Chaos Castle 12")] internal sealed class ChaosCastleMonster173 : ChaosCastleMonster { public ChaosCastleMonster173() : base(true) { } }
    [NpcInfo(426, "Chaos Castle 13")] internal sealed class ChaosCastleMonster426 : ChaosCastleMonster { public ChaosCastleMonster426() : base(false) { } }
    [NpcInfo(427, "Chaos Castle 14")] internal sealed class ChaosCastleMonster427 : ChaosCastleMonster { public ChaosCastleMonster427() : base(true) { } }
}
