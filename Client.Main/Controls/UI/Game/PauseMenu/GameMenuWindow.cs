using System;
using System.Collections.Generic;
using System.Linq;
using Client.Main.Controls.UI.Ornate;
using Client.Main.Scenes;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Controls.UI.Game.PauseMenu
{
    /// <summary>Shared mouse, keyboard and touch entry points for both HUD themes.</summary>
    internal sealed class GameMenuWindow : OrnateWindowControl
    {
        private sealed record Shortcut(string Label, string Key, Action<GameScene> Open, bool Season6 = false)
        {
            public bool Available(GameScene game) => !Season6 || game.QuestJournal != null;
        }

        private static readonly (string Title, string Icon, Shortcut[] Items)[] Sections =
        {
            ("Character", "character", new Shortcut[]
            {
                new("Attributes", "C", scene => scene.CharacterWindow.ShowWindow()),
                new("Inventory", "I / V", scene => scene.InventoryControl.Show()),
                new("Skills", "", scene => scene.OpenSkillAssignment()),
                new("Potions", "", scene => scene.OpenPotionAssignment()),
                new("Mastery", "", scene => scene.OpenMastery(), Season6: true),
                new("Personal shop", "", scene => scene.OpenPersonalShop(), Season6: true),
            }),
            ("World", "server", new Shortcut[]
            {
                new("Map", "Tab", scene => scene.MapWindow.Show()),
                new("Warp", "M", scene => scene.OpenWarp()),
                new("Quests", "T", scene => scene.QuestJournal.Show(), Season6: true),
                new("MU Helper", "Home", scene => scene.OpenHelper(), Season6: true),
                new("Cash shop", "X", scene => scene.CashShopWindow.ToggleShop(), Season6: true),
                new("Pick up item", "Space", scene => scene.PickupNearestItem()),
            }),
            ("Community", "friends", new Shortcut[]
            {
                new("Party", "", scene => scene.TogglePartyPanel()),
                new("Guild", "G", scene => scene.GuildInfo.Show()),
                new("Gens", "N", scene => scene.GensInfo.Toggle(), Season6: true),
                new("Friends", "F", scene => scene.FriendList.ShowFriends()),
                new("Letters", "", scene => scene.FriendList.ShowLetters()),
                new("Chat", "Enter", scene => scene.OpenChat()),
            }),
        };

        private const int FooterId = FirstHitId + 100;
        private const int ResumeIndex = 3;
        private readonly PauseMenuControl _host;
        private readonly Func<string> _info;
        private readonly OrnateMenuEntry[] _footer;
        public bool Busy { get; set; }
        protected override bool InputEnabled => !Busy;
        protected override IEnumerable<string> PreloadPaths =>
            Sections.Select(section => "Icons/" + section.Icon).Concat(_footer.Select(item => "Icons/" + item.Icon));

        public GameMenuWindow(PauseMenuControl host, Func<string> info, OrnateMenuEntry[] footer)
            : base(new Point(800, 562))
        {
            _host = host;
            _info = info;
            _footer = footer;
            Title = "GAME MENU";
            ShowCloseButton = true;
        }

        private Rectangle Row(int column, int row) => At(34 + column * 248, 114 + row * 46, 236, 45);

        private Rectangle Footer(int index) => index <= ResumeIndex
            ? At(32 + index * 186, 416, 178, 46)
            : At(34 + (index - ResumeIndex - 1) * 248, 488, 236, 42);

        protected override int HitTest(Point position)
        {
            int id = FirstHitId;
            for (int c = 0; c < Sections.Length; c++)
                for (int r = 0; r < Sections[c].Items.Length; r++, id++)
                    if (Row(c, r).Contains(position) && Scene is GameScene game && Sections[c].Items[r].Available(game))
                        return id;
            for (int i = 0; i < _footer.Length; i++)
                if (Footer(i).Contains(position))
                    return FooterId + i;
            return HitNone;
        }

        protected override void OnActivate(int hit)
        {
            PlayClickSound();
            if (hit >= FooterId)
            {
                _footer[hit - FooterId].OnClick();
                return;
            }

            int index = hit - FirstHitId;
            foreach (var section in Sections)
            {
                if (index < section.Items.Length)
                {
                    if (Scene is GameScene game)
                    {
                        _host.ResumeGame();
                        section.Items[index].Open(game);
                    }
                    return;
                }
                index -= section.Items.Length;
            }
        }

        protected override void DrawContent(SpriteBatch sb, float alpha)
        {
            string info = Busy ? "Please wait..." : _info();
            if (!string.IsNullOrEmpty(info))
                OrnateDraw.TextCentered(sb, info, At(64, 34, 672, 26), 14f, OrnateStyle.TextLight, alpha);
            float a = Busy ? alpha * 0.55f : alpha;
            int id = FirstHitId;
            for (int c = 0; c < Sections.Length; c++)
            {
                var section = Sections[c];
                int x = 34 + c * 248;
                OrnateDraw.Inset(sb, At(x - 4, 66, 244, 328), a);
                OrnateDraw.Icon(sb, section.Icon, At(x + 8, 70, 38, 38), a);
                OrnateDraw.TextLeft(sb, section.Title, At(x + 56, 68, 176, 42), 18f, OrnateStyle.Gold, a, bold: true);
                for (int r = 0; r < section.Items.Length; r++, id++)
                {
                    var item = section.Items[r];
                    var rect = Row(c, r);
                    bool enabled = Scene is GameScene game && item.Available(game);
                    bool hover = enabled && Clicks.IsHover(id);
                    OrnateWidgets.RowBackground(sb, rect, r, hover, a);
                    rect.Inflate(-14, 0);
                    if (Clicks.IsPressed(id)) rect.Y++;
                    if (!enabled)
                    {
                        OrnateDraw.TextLeft(sb, item.Label, rect, 16f, OrnateStyle.TextMuted, a);
                        OrnateDraw.TextRight(sb, "Season 6", rect, 13f, OrnateStyle.TextMuted, a);
                        continue;
                    }
                    OrnateDraw.TextLeft(sb, item.Label, rect, 16f, hover ? Color.White : OrnateStyle.TextLight, a);
                    if (item.Key.Length > 0)
                        OrnateDraw.TextRight(sb, item.Key, rect, 13f, OrnateStyle.GoldDim, a);
                }
            }

            OrnateDraw.Divider(sb, At(28, 464, 744, 22), a);
            for (int i = 0; i < _footer.Length; i++)
            {
                var item = _footer[i];
                var rect = Footer(i);
                int hit = FooterId + i;
                var state = new WidgetState(Clicks.IsHover(hit), Clicks.IsPressed(hit), Disabled: Busy);
                if (i == ResumeIndex)
                    OrnateWidgets.PrimaryButton(sb, rect, item.Label, state, alpha);
                else if (i < ResumeIndex)
                    OrnateWidgets.Button(sb, rect, item.Label, state, alpha, overhang: 0.3f);
                else
                {
                    OrnateWidgets.RowBackground(sb, rect, 0, state.Hover, a);
                    OrnateDraw.Icon(sb, item.Icon, new Rectangle(rect.X + 12, rect.Y + 4, 34, 34), a);
                    var color = item.Danger ? OrnateStyle.Danger : OrnateStyle.Gold;
                    OrnateDraw.TextLeft(sb, item.Label, new Rectangle(rect.X + 56, rect.Y, 174, rect.Height),
                        15f, state.Hover ? Color.White : color, a, bold: true);
                }
            }
        }
    }
}
