using System;
using System.Threading.Tasks;
using Client.Main.Controllers;
using Client.Main.Controls.UI.Ornate;
using Client.Main.Models;
using Client.Main.Scenes;
using Microsoft.Xna.Framework;

namespace Client.Main.Controls.UI.Game.Hud
{
    /// <summary>Compact Classic shortcuts. The full directory is shared with the Modern HUD.</summary>
    public sealed class TouchMenuControl : UIControl
    {
        private const int Cell = 68;
        private static readonly string[] Labels = { "Hero", "Menu", "Chat", "Bag" };
        private static readonly string[] Icons = { "character", "settings", "friends", "inventory" };
        private readonly ClickTracker _clicks = new();

        public SkillImprintControl ImprintPanel { get; set; }
        public PotionImprintControl PotionPanel { get; set; }
        public TouchActionButtonsControl HotbarToHide { get; set; }

        public TouchMenuControl()
        {
            Interactive = true;
            AutoViewSize = false;
            ControlSize = ViewSize = new Point(Cell * 2, Cell * 2);
            Align = ControlAlign.Top | ControlAlign.Right;
            Margin = new Margin { Top = 12, Right = 12 };
        }

        public override async Task Load()
        {
            await base.Load();
            await OrnateAssets.PreloadAsync(Array.ConvertAll(Icons, icon => "Icons/" + icon));
        }

        private Rectangle Bounds(int index) => new(DisplayRectangle.X + index % 2 * Cell,
            DisplayRectangle.Y + index / 2 * Cell, Cell, Cell);

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (!Visible || Scene is not GameScene game)
                return;

            if (HotbarToHide != null)
            {
                float target = ImprintPanel?.Visible == true || PotionPanel?.Visible == true ? 0f : 1f;
                float k = MathHelper.Clamp((float)gameTime.ElapsedGameTime.TotalSeconds * 12f, 0f, 1f);
                HotbarToHide.MasterAlpha = MathHelper.Lerp(HotbarToHide.MasterAlpha, target, k);
                if (MathF.Abs(HotbarToHide.MasterAlpha - target) < 0.01f)
                    HotbarToHide.MasterAlpha = target;
            }

            var pointer = OrnatePointer.Capture();
            int hit = ClickTracker.None;
            if (Interactive && !IsCoveredByOtherUi())
                for (int i = 0; i < Labels.Length; i++)
                    if (Bounds(i).Contains(pointer.Position))
                        hit = i + 1;

            int clicked = _clicks.Update(hit, pointer);
            if (clicked == ClickTracker.None) return;
            game.SetMouseInputConsumed();
            SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
            switch (clicked)
            {
                case 1:
                    if (game.CharacterWindow.Visible) game.CharacterWindow.HideWindow();
                    else game.CharacterWindow.ShowWindow();
                    break;
                case 2: game.PauseMenu.OpenMenu(); break;
                case 3: game.OpenChat(); break;
                case 4:
                    if (game.InventoryControl.Visible) game.InventoryControl.Hide();
                    else game.InventoryControl.Show();
                    break;
            }
        }

        public override void Draw(GameTime gameTime)
        {
            if (!Visible || Status != GameControlStatus.Ready) return;
            var sb = GraphicsManager.Instance.Sprite;
            for (int i = 0; i < Labels.Length; i++)
            {
                Rectangle cell = Bounds(i);
                bool highlight = _clicks.IsHover(i + 1);
                int size = _clicks.IsPressed(i + 1) ? 44 : 48;
                OrnateDraw.Icon(sb, Icons[i], new Rectangle(cell.Center.X - size / 2, cell.Y + 1, size, size), Alpha);
                var label = new Rectangle(cell.X + 4, cell.Bottom - 19, cell.Width - 8, 18);
                sb.Draw(GraphicsManager.Instance.Pixel, label, Color.Black * (0.72f * Alpha));
                OrnateDraw.TextCentered(sb, Labels[i], label, 13f, highlight ? Color.White : OrnateStyle.Gold, Alpha, bold: true);
            }
        }
    }
}
