#nullable enable
using System;
using Client.Main.Controls.UI.Game.Common;
using Client.Main.Controls.UI.Game.Friends;
using Client.Main.Controls.UI.Game.Inventory;
using Client.Main.Core.Client;
using Client.Main.Models;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Controls.UI.Game.Hud
{
    /// <summary>Titus sends a live room list while the NPC dialog is open. AA/07 confirms entry.</summary>
    internal sealed class DuelWatchWindow : MessengerWindowBase
    {
        private readonly CharacterState _state;
        private object? _dialog;
        private bool _watching;
        private long _nextQuit;

        internal DuelWatchWindow(CharacterState state) : base(348, 268)
        {
            _state = state;
            Align = ControlAlign.Right | ControlAlign.VerticalCenter;
            Margin = new Margin { Right = 12 };
        }

        protected override string Title => _watching ? $"DUEL  {_state.CurrentDuelChannel + 1}" : "DUEL ARENA";
        protected override string Subtitle => _watching ? "Other spectators" : "Choose an open room to watch";

        internal void OpenLobby()
        {
            _dialog = MuGame.Network?.GetCharacterService()?.NpcDialog;
            if (_dialog == null) return;
            if (_state.IsDuelActive || _state.IsDuelSpectator)
            {
                CloseDialog();
                return;
            }
            Show();
        }

        private void CloseDialog()
        {
            var service = MuGame.Network?.GetCharacterService();
            if (_dialog != null && service != null && ReferenceEquals(service.NpcDialog, _dialog))
                _ = service.SendCloseNpcRequestAsync();
            _dialog = null;
        }

        public override void Hide()
        {
            if (_watching && _state.IsDuelSpectator)
            {
                // Keep the exit action available if the server doesn't respond.
                if (Environment.TickCount64 >= _nextQuit)
                {
                    _nextQuit = Environment.TickCount64 + 1500;
                    _ = MuGame.Network?.GetCharacterService()?.SendDuelChannelQuitRequestAsync();
                }
                return;
            }
            CloseDialog();
            base.Hide();
        }

        public override void Update(GameTime gameTime)
        {
            bool watching = _state.IsDuelSpectator;
            if (_watching != watching)
            {
                _watching = watching;
                _nextQuit = 0;
                CloseDialog();
                if (watching) Show();
                else base.Hide();
            }
            if (Visible && !watching && (_state.IsDuelActive ||
                !ReferenceEquals(_dialog, MuGame.Network?.GetCharacterService()?.NpcDialog)))
                Hide();
            base.Update(gameTime);
        }

        private Rectangle Row(int index) => Translate(new Rectangle(Pad, HeaderHeight + 10 + index * 50, WindowWidth - Pad * 2, 42));
        private Rectangle ExitButton => Translate(new Rectangle(Pad, WindowHeight - 52, WindowWidth - Pad * 2, 36));

        protected override bool HandleClick()
        {
            if (!IsMouseOver) return false;
            if (_watching)
            {
                if (ExitButton.Contains(MousePosition)) Hide();
                return true;
            }
            for (int i = 0; i < 4; i++)
            {
                if (!Row(i).Contains(MousePosition)) continue;
                var room = _state.GetDuelChannel(i);
                if (room.Running && room.Joinable)
                {
                    Hide();
                    _ = MuGame.Network?.GetCharacterService()?.SendDuelChannelJoinRequestAsync((byte)i);
                }
                return true;
            }
            return false;
        }

        protected override void DrawContent(SpriteBatch sb, GameTime gameTime)
        {
            if (_watching)
            {
                var users = _state.GetDuelWatchUsers();
                if (users.Count == 0)
                    PlayerShopUi.DrawTextCentered(sb, "No other spectators", Row(0), ModernHudTheme.TextGray, 14f, Alpha);
                for (int i = 0; i < Math.Min(10, users.Count); i++)
                {
                    var cell = Translate(new Rectangle(Pad + i / 5 * 160, HeaderHeight + 10 + i % 5 * 30, 160, 28));
                    PlayerShopUi.DrawTextCentered(sb, users[i], cell, ModernHudTheme.TextWhite, 14f, Alpha);
                }
                bool ready = Environment.TickCount64 >= _nextQuit;
                PlayerShopUi.DrawButton(sb, ExitButton, ready ? "Leave audience" : "Leaving...", ExitButton.Contains(MousePosition),
                    ready, ModernHudTheme.Danger, Alpha);
                return;
            }

            for (int i = 0; i < 4; i++)
            {
                var room = _state.GetDuelChannel(i);
                string text = !room.Running ? "Idle" : $"{room.First} vs {room.Second}" + (room.Joinable ? "" : " (closed)");
                var rect = Row(i);
                PlayerShopUi.DrawButton(sb, rect, $"{i + 1}.  {text}", rect.Contains(MousePosition),
                    room.Running && room.Joinable, ModernHudTheme.Success, Alpha);
            }
        }
    }
}
