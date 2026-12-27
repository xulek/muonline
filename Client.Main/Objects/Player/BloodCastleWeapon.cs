using System;
using System.Threading.Tasks;
using Client.Main.Content;

namespace Client.Main.Objects.Player
{
    // RenderCharacterBackItem links the Archangel weapon independently of equipped wings.
    internal sealed class BloodCastleWeapon : WeaponObject
    {
        private readonly string _modelPath;
        public byte Weapon { get; }

        public BloodCastleWeapon(byte weapon) : base(monsterBlur: false)
        {
            Weapon = weapon;
            (int group, int index, string path) = weapon switch
            {
                1 => (5, 10, "Item/Staff11.bmd"),
                2 => (0, 19, "Item/Sword20.bmd"),
                3 => (4, 18, "Item/Bow19.bmd"),
                _ => throw new ArgumentOutOfRangeException(nameof(weapon))
            };
            _modelPath = path;
            MaterialItemGroup = group;
            MaterialItemIndex = index;
            LinkParentAnimation = false;
            RenderShadow = false;
            BackItemPlacement.Get(group, index, rightHandItem: true, out var position, out var angle);
            Position = position;
            Angle = angle;
        }

        public override async Task LoadContent()
        {
            var model = await BMDLoader.Instance.Prepare(_modelPath);
            if (IsDisposeRequested)
                return;

            Model = model;
            await base.LoadContent();
        }
    }
}
