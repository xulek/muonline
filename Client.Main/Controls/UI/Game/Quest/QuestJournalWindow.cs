#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Client.Main.Controls.UI.Common;
using Client.Main.Controls.UI.Ornate;
using Client.Main.Controllers;
using Client.Main.Controls.UI.Game.Common;
using Client.Main.Controls.UI.Game.Inventory;
using Client.Main.Core.Client;
using Client.Main.Core.Utilities;
using Client.Main.Data;
using Client.Main.Graphics;
using Client.Main.Models;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Client.Main.Controls.UI.Game.Quest
{
    /// <summary>
    /// Quest journal (hotkey T): active Season 6 quests (F6) with conditions, rewards and a cancel button.
    /// Opening it sends ActiveQuestListRequest; the QuestStateList answer makes QuestHandler request each QuestState.
    /// Unknown quest IDs use the numeric fallback when the local scripts have no matching subject.
    /// </summary>
    public sealed class QuestJournalWindow : UIControl
    {
        private const int Pad = 14;
        private const int HeaderHeight = 48;
        private const int WindowWidth = 340;
        private const int BodyWidth = WindowWidth - Pad * 2;
        private const int RowHeight = 32;
        private const int VisibleRows = 6;
        private const int ListY = HeaderHeight + 8;
        private const int ListHeight = VisibleRows * RowHeight + 8;
        private const int DetailY = ListY + ListHeight + 8;
        private const int DetailHeight = 190;
        private const int DetailRowHeight = 22;
        private const int DetailRows = 8;
        private const int ButtonY = DetailY + DetailHeight + 12;
        private const int ButtonHeight = 32;

        private static readonly Rectangle CloseLocal = new(WindowWidth - 34, 12, 22, 22);
        private static readonly Rectangle ListLocal = new(Pad, ListY, BodyWidth, ListHeight);
        private static readonly Rectangle DetailLocal = new(Pad, DetailY, BodyWidth, DetailHeight);
        private static readonly Rectangle UpLocal = new(WindowWidth - Pad - 36, DetailY + 6, 30, 34);
        private static readonly Rectangle DownLocal = new(WindowWidth - Pad - 36, DetailY + DetailHeight - 40, 30, 34);
        private static readonly Rectangle CancelLocal = new(Pad, ButtonY, BodyWidth, ButtonHeight);

        public readonly record struct Row(QuestLog.QuestId Id, string Title, string Status, bool Ready);
        public readonly record struct Line(string Text, string Value, bool Met);

        private readonly QuestLog _log;
        private ushort? _selectedGroup;
        private int _scroll;
        private int _detailScroll;
        private QuestLog.Quest? _detailQuest;
        private readonly ItemTextureCache _textures = new();
        private readonly Dictionary<int, InventoryItem> _rewardItems = new();
        private int _hoveredRow = -1;
        private readonly RowDragScroll _swipe = new();
        private readonly ClickTracker _rowClicks = new();
        private readonly RowDragScroll _detailSwipe = new();
        private bool _closeHovered;
        private bool _cancelHovered;
        private bool _isDragging;
        private Point _dragOffset;

        public QuestJournalWindow(QuestLog log)
        {
            _log = log;
            AutoViewSize = false;
            Interactive = true;
            ControlSize = ViewSize = new Point(WindowWidth, ButtonY + ButtonHeight + Pad);
            Align = ControlAlign.Right | ControlAlign.VerticalCenter;
            Margin = new Margin { Right = 10 };
            Visible = false;
        }

        // ───────────── view model (pure, tested in tests/QuestPacketChecks) ─────────────

        public static List<Row> BuildRows(QuestLog log) => log.ActiveQuests.Values
            .OrderBy(q => q.Id.Group)
            .Select(q => new Row(q.Id, QuestText.Title(q.Id), Ready(q) ? "Ready" : $"Step {q.Id.Number}", Ready(q)))
            .ToList();

        public static List<Line> ConditionLines(QuestLog.Quest quest) => quest.Conditions
            .Select(c => new Line(QuestLog.ConditionText(c), $"{Math.Min(c.CurrentCount, c.RequiredCount)}/{c.RequiredCount}", c.IsMet))
            .ToList();

        public static List<string> RewardLines(QuestLog.Quest quest) => quest.Rewards.Select(QuestLog.RewardText).ToList();

        public static int MaxDetailScroll(QuestLog.Quest quest) =>
            Math.Max(0, 2 + Math.Max(1, quest.Conditions.Count) + Math.Max(1, quest.Rewards.Count) - DetailRows);

        /// <summary>The selected group if it is still active, otherwise the first active quest.</summary>
        public static QuestLog.Quest? ResolveSelection(QuestLog log, ushort? selectedGroup)
        {
            if (selectedGroup is { } g && log.ActiveQuests.TryGetValue(g, out var quest)) return quest;
            return log.ActiveQuests.Values.OrderBy(q => q.Id.Group).FirstOrDefault();
        }

        private static bool Ready(QuestLog.Quest q) => q.Conditions.Count > 0 && q.AllConditionsMet;

        // ───────────── show / hide ─────────────

        public void Toggle()
        {
            if (Visible) Hide();
            else Show();
        }

        public void Show()
        {
            Visible = true;
            BringToFront();
            _ = MuGame.Network?.GetCharacterService()?.SendActiveQuestListRequestAsync();
        }

        public void Hide()
        {
            _isDragging = false;
            Visible = false;
        }

        private void ConfirmCancel(QuestLog.QuestId id)
        {
            RequestDialog.Show(
                $"Cancel {QuestText.Title(id)}?\nIts progress will be lost.",
                onAccept: () => _ = MuGame.Network?.GetCharacterService()?.SendQuestCancelRequestAsync(id.Number, id.Group),
                acceptText: "Cancel quest",
                rejectText: "Keep");
        }

        private Rectangle Translate(Rectangle local)
            => new(DisplayRectangle.X + local.X, DisplayRectangle.Y + local.Y, local.Width, local.Height);

        private Rectangle RowRect(int visibleIndex)
            => Translate(new Rectangle(ListLocal.X + 4, ListLocal.Y + 4 + visibleIndex * RowHeight, ListLocal.Width - 8, RowHeight - 2));

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (!Visible || Scene is Scenes.GameScene { PauseMenu.Visible: true }) return;

            if (TryConsumeEscape())
            {
                Hide();
                return;
            }

            var mouse = MuGame.Instance.UiMouseState;
            var previous = MuGame.Instance.PrevUiMouseState;
            Point position = _isDragging ? mouse.Position : PointerForHitTest(mouse.Position);
            bool leftDown = mouse.LeftButton == ButtonState.Pressed;
            bool leftPressed = leftDown && previous.LeftButton == ButtonState.Released;

            if (_isDragging)
            {
                if (leftDown)
                {
                    X = Math.Clamp(position.X - _dragOffset.X, 0, Math.Max(0, UiScaler.VirtualSize.X - ViewSize.X));
                    Y = Math.Clamp(position.Y - _dragOffset.Y, 0, Math.Max(0, UiScaler.VirtualSize.Y - ViewSize.Y));
                }
                else _isDragging = false;
                return;
            }

            var rows = BuildRows(_log);
            var pointer = OrnatePointer.Capture();
            bool scrolling = _swipe.Update(pointer, Translate(ListLocal).Contains(position), RowHeight, out int steps);
            _scroll = Math.Clamp(_scroll + steps, 0, Math.Max(0, rows.Count - VisibleRows));
            if (Translate(ListLocal).Contains(position) && mouse.ScrollWheelValue != previous.ScrollWheelValue)
                _scroll = Math.Clamp(_scroll - Math.Sign(mouse.ScrollWheelValue - previous.ScrollWheelValue), 0, Math.Max(0, rows.Count - VisibleRows));

            var selected = ResolveSelection(_log, _selectedGroup);
            if (!ReferenceEquals(selected, _detailQuest))
            {
                if (_detailQuest?.Id != selected?.Id) _detailScroll = 0;
                _detailQuest = selected;
                _rewardItems.Clear();
                _textures.Clear();
            }
            if (selected != null)
            {
                _detailSwipe.Update(pointer, Translate(DetailLocal).Contains(position), DetailRowHeight, out int delta);
                if (Translate(DetailLocal).Contains(position))
                {
                    delta += Math.Sign(previous.ScrollWheelValue - mouse.ScrollWheelValue);
                    if (leftPressed && Translate(UpLocal).Contains(position)) delta = -1;
                    if (leftPressed && Translate(DownLocal).Contains(position)) delta = 1;
                }
                _detailScroll = Math.Clamp(_detailScroll + delta, 0, MaxDetailScroll(selected));
            }
            _closeHovered = Translate(CloseLocal).Contains(position);
            _cancelHovered = selected != null && Translate(CancelLocal).Contains(position);
            _hoveredRow = -1;
            for (int i = 0; i < VisibleRows && _scroll + i < rows.Count; i++)
                if (RowRect(i).Contains(position)) _hoveredRow = _scroll + i;

            if (scrolling) _rowClicks.Reset();
            else if (_rowClicks.Update(_hoveredRow + 1, pointer) != ClickTracker.None)
            {
                _selectedGroup = rows[_hoveredRow].Id.Group;
                _detailScroll = 0;
                return;
            }

            if (!DisplayRectangle.Contains(position) || !leftPressed) return;
            Scene?.SetMouseInputConsumed();

            if (_closeHovered) { Hide(); return; }
            if (_cancelHovered && selected != null) { ConfirmCancel(selected.Id); return; }
            if (Translate(new Rectangle(0, 0, WindowWidth, HeaderHeight)).Contains(position))
            {
                _isDragging = true;
                var origin = DisplayRectangle.Location;
                _dragOffset = position - origin;
                Align = ControlAlign.None;
                Margin = Margin.Empty;
                X = origin.X;
                Y = origin.Y;
            }
        }

        public override void Draw(GameTime gameTime)
        {
            if (!Visible || Status != GameControlStatus.Ready) return;
            var sb = GraphicsManager.Instance.Sprite;
            if (sb == null || GraphicsManager.Instance.Pixel == null) return;

            var rows = BuildRows(_log);
            var selected = ResolveSelection(_log, _selectedGroup);

            var scope = PlayerShopUi.BeginUiBatch();
            try
            {
                PlayerShopUi.DrawWindow(sb, DisplayRectangle, Alpha);
                PlayerShopUi.DrawHeader(sb, Translate(new Rectangle(0, 0, WindowWidth, HeaderHeight)), "QUESTS", rows.Count > 0 ? $"{rows.Count} active" : null, Alpha);
                PlayerShopUi.DrawCloseButton(sb, Translate(CloseLocal), _closeHovered, Alpha);

                var list = Translate(ListLocal);
                PlayerShopUi.DrawPanel(sb, list, ModernHudTheme.BgDarkest, Alpha);
                if (rows.Count == 0)
                    PlayerShopUi.DrawTextCentered(sb, "No active quests.", new Rectangle(list.X, list.Y + list.Height / 2 - 9, list.Width, 18), ModernHudTheme.TextGray, 12f, Alpha);

                for (int i = 0; i < VisibleRows && _scroll + i < rows.Count; i++)
                {
                    var row = rows[_scroll + i];
                    var rect = RowRect(i);
                    bool isSelected = selected != null && row.Id == selected.Id;
                    if (isSelected || _hoveredRow == _scroll + i)
                        sb.Draw(GraphicsManager.Instance.Pixel, rect, (isSelected ? ModernHudTheme.SlotSelected : ModernHudTheme.SlotHover) * Alpha);
                    var size = PlayerShopUi.Measure(row.Status, 11f);
                    PlayerShopUi.DrawText(sb, PlayerShopUi.Ellipsize(row.Title, 12f, rect.Width - 24 - size.X), new Vector2(rect.X + 8, rect.Y + 4), isSelected ? ModernHudTheme.TextGold : ModernHudTheme.TextWhite, 12f, Alpha);
                    PlayerShopUi.DrawText(sb, row.Status, new Vector2(rect.Right - 8 - size.X, rect.Y + 5), row.Ready ? ModernHudTheme.Success : ModernHudTheme.TextGray, 11f, Alpha);
                }

                if (rows.Count > VisibleRows)
                    PlayerShopUi.DrawText(sb, $"{_scroll + 1}-{Math.Min(rows.Count, _scroll + VisibleRows)}/{rows.Count}", new Vector2(list.Right - 52, list.Bottom - 2), ModernHudTheme.TextGray, 10f, Alpha);

                var detail = Translate(DetailLocal);
                PlayerShopUi.DrawPanel(sb, detail, ModernHudTheme.BgDarkest, Alpha);
                if (selected != null) DrawDetail(sb, detail, selected, gameTime);

                PlayerShopUi.DrawButton(sb, Translate(CancelLocal), "CANCEL QUEST", _cancelHovered, selected != null, ModernHudTheme.Danger, Alpha, 13f);
            }
            finally
            {
                scope?.Dispose();
            }

            base.Draw(gameTime);
        }

        private InventoryItem? RewardItem(QuestLog.Quest quest, int slot)
        {
            if (!ReferenceEquals(_detailQuest, quest)) return null;
            if (_rewardItems.TryGetValue(slot, out var item)) return item;
            var reward = quest.Rewards[slot];
            if (reward.ItemData is not { Length: > 2 } data) return null;
            var definition = ItemDatabase.GetItemDefinition((byte)(reward.RewardId >> 9), (short)(reward.RewardId & 511));
            if (definition == null) return null;
            item = new InventoryItem(definition, Point.Zero, data, durability: data[2]);
            _rewardItems.Add(slot, item);
            return item;
        }

        private void DrawDetail(SpriteBatch sb, Rectangle body, QuestLog.Quest quest, GameTime gameTime)
        {
            int max = MaxDetailScroll(quest);
            int right = body.Right - (max > 0 ? 44 : 12);
            int rewardsHeader = Math.Max(1, quest.Conditions.Count) + 1;
            var pointer = MuGame.Instance.UiMouseState.Position;
            var conditions = ConditionLines(quest);
            var rewards = RewardLines(quest);
            InventoryItem? hovered = null;
            Rectangle avoid = default;
            for (int row = 0; row < DetailRows; row++)
            {
                int index = _detailScroll + row;
                int y = body.Y + 7 + row * DetailRowHeight;
                var pos = new Vector2(body.X + 12, y + 3);
                if (index == 0 || index == rewardsHeader)
                {
                    PlayerShopUi.DrawText(sb, index == 0 ? "Conditions" : "Rewards", pos, ModernHudTheme.TextGold, 12f, Alpha);
                    continue;
                }

                float width = right - pos.X;
                string label = "-";
                if (index < rewardsHeader && conditions.Count > 0)
                {
                    var line = conditions[index - 1];
                    float size = PlayerShopUi.Measure(line.Value, 11f).X;
                    PlayerShopUi.DrawText(sb, line.Value, new Vector2(right - size, pos.Y), line.Met ? ModernHudTheme.Success : ModernHudTheme.Warning, 11f, Alpha);
                    label = line.Text;
                    width -= size + 8;
                }
                else if (index > rewardsHeader)
                {
                    int slot = index - rewardsHeader - 1;
                    if (slot >= Math.Max(1, rewards.Count)) break;
                    if (slot < rewards.Count)
                    {
                        label = rewards[slot];
                        if (RewardItem(quest, slot) is { } item)
                        {
                            var area = new Rectangle((int)pos.X, y, (int)width, DetailRowHeight);
                            bool over = area.Contains(pointer);
                            PlayerShopUi.DrawItem(sb, _textures, item, new Rectangle(area.X, y, 20, 20), over, false, gameTime, Alpha);
                            if (over) { hovered = item; avoid = area; }
                            pos.X += 24;
                            width -= 24;
                        }
                    }
                }
                PlayerShopUi.DrawText(sb, PlayerShopUi.Ellipsize(label, 11f, width), pos, ModernHudTheme.TextWhite, 11f, Alpha);
            }

            if (max > 0)
            {
                var up = Translate(UpLocal);
                var down = Translate(DownLocal);
                PlayerShopUi.DrawButton(sb, up, "^", up.Contains(pointer), _detailScroll > 0, ModernHudTheme.Accent, Alpha);
                PlayerShopUi.DrawButton(sb, down, "v", down.Contains(pointer), _detailScroll < max, ModernHudTheme.Accent, Alpha);
            }
            if (hovered != null)
                PlayerShopUi.DrawTooltip(sb, ItemUiHelper.BuildTooltipLines(hovered), hovered, avoid);
        }
    }
}
