using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Client.Main.Controls.UI.Ornate;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Controls.UI.Game.PauseMenu
{
    internal sealed class GuideWindow : OrnateWindowControl
    {
        private const int Rows = 5;
        private const int Back = FirstHitId, Switch = Back + 1, Previous = Back + 2, Next = Back + 3;
        private const int Saved = Back + 4, Save = Back + 5, Insert = Back + 6, Row = 100;
        private const string Section = "ChatCommandTemplates";
        private static readonly string[][] Pages =
        {
            new[] { "Getting around", "Move by clicking the ground or using the touch controls.",
                "Tab    Toggle the map", "M    Choose a destination", "Space    Pick up a nearby item",
                "Esc    Open the game menu or return to the previous screen" },
            new[] { "Touch controls", "Open Menu for all character, world and community shortcuts.",
                "Hold a player to invite, trade, whisper or view their shop.",
                "Swipe lists to scroll. Tap a destination to warp.",
                "Tap a potion to use it. In Modern, hold a slot to reassign it.",
                "Hold an item in your bag to use it or add it to your open shop." },
            new[] { "Your character", "I or V    Open the inventory", "C    View character attributes",
                "T    Review quests and rewards", "Home    Configure MU Helper", "X    Open the cash shop" },
            new[] { "Communication", "Enter    Open chat or send your message", "F    Open friends",
                "G    Open the guild window", "N    View Gens", "J    Browse commands and edit saved templates" },
            new[] { "Reading chat", "F2    Cycle through chat channels", "F4    Change chat height",
                "F5    Toggle the chat frame", "F6    Adjust chat background",
                "Page Up / Page Down    Scroll the chat while its frame is visible" }
        };

        private readonly TextFieldControl _draft = TextFieldControl.Create();
        private readonly List<(string Line, string Hint)> _commands = new();
        private readonly List<(string Line, string Hint)> _saved = new();
        private readonly JsonObject _templates = MuGame.ReadSettingsSection(Section) ?? new JsonObject();
        private int _expected, _received, _page;
        private bool _savedOnly;
        private string _message;

        public GuideWindow() : base(new Point(690, 540))
        {
            ShowCloseButton = true;
            _draft.Visible = false;
            _draft.X = 34;
            _draft.Y = 369;
            _draft.ViewSize = new Point(412, 32);
            _draft.EnableCaretNavigation = true;
            OrnateWidgets.StyleTextField(_draft);
            Controls.Add(_draft);
        }

        public event Action BackRequested;
        public event Action<string> CommandChosen;
        public bool ShowingCommands { get; private set; }

        private List<(string Line, string Hint)> Entries => _savedOnly ? _saved : _commands;
        private int PageCount => ShowingCommands ? Math.Max(1, (Entries.Count + Rows - 1) / Rows) : Pages.Length;

        internal void Open(bool commands)
        {
            Clicks.Reset();
            Visible = true;
            ShowingCommands = commands;
            Title = commands ? "CHAT COMMANDS" : "HELP";
            _page = 0;
            _savedOnly = false;
            _message = null;
            _draft.Visible = commands;
            if (!commands)
            {
                ReleaseInput();
                return;
            }

            _draft.Value = string.Empty;
            _expected = _received = 0;
            ResetCatalog();
            _ = MuGame.Network?.RequestChatCommandsAsync();
        }

        internal void ReleaseInput()
        {
            if (Scene?.FocusControl == _draft)
                Scene.FocusControl = null;
            _draft.Blur();
            _draft.Visible = false;
        }

        private void ResetCatalog()
        {
            _commands.Clear();
            _commands.Add(("/duelstart", "Challenge a nearby player. Add the character name."));
            _commands.Add(("/duelend", "End the current duel."));
            RefreshSaved();
        }

        internal void ReceiveCommand(int index, int count, string command, string hint)
        {
            if (!Visible || !ShowingCommands)
                return;
            if (index == 0)
            {
                _expected = count;
                _received = 0;
                ResetCatalog();
                _page = 0;
                Clicks.Reset();
            }
            if (_expected != count || _received != index)
                return;
            _received++;
            if (!_commands.Any(c => c.Line.Equals(command, StringComparison.OrdinalIgnoreCase)))
                _commands.Add((command, hint));
            if (_received == count)
                RefreshSaved();
        }

        private bool Available(string line)
        {
            string key = line.Split(' ', 2)[0];
            return _commands.Any(c => c.Line.Equals(key, StringComparison.OrdinalIgnoreCase));
        }

        private void RefreshSaved()
        {
            _saved.Clear();
            foreach (var pair in _templates)
            {
                if (Available(pair.Key))
                    _saved.Add((pair.Key, pair.Key.Contains(' ') ? "Saved template" : "Favourite"));
            }
            _page = Math.Min(_page, PageCount - 1);
        }

        private void ToggleSaved(string line)
        {
            if (!Available(line) || line.Any(char.IsControl))
            {
                _message = "Select an available command first.";
                return;
            }
            bool remove = _templates.Remove(line);
            if (!remove)
                _templates[line] = true;
            RefreshSaved();
            try
            {
                MuGame.PersistSettingsSection(Section, _templates);
                _message = remove ? "Removed from saved commands." : "Saved on this device.";
            }
            catch (Exception ex)
            {
                MuGame.AppLoggerFactory?.CreateLogger<GuideWindow>().LogWarning(ex, "Unable to save commands.");
                _message = "This change will only last for the current session.";
            }
        }

        private Rectangle RowBounds(int i) => At(28, 110 + 49 * i, 634, 46);
        private Rectangle Button(int hit) => hit switch
        {
            Back => At(28, 464, 118, 42),
            Switch => At(28, 58, 174, 40),
            Saved => At(486, 58, 176, 40),
            Previous => At(254, 464, 110, 42),
            Next => At(552, 464, 110, 42),
            Save => At(460, 365, 94, 40),
            Insert => At(564, 365, 98, 40),
            _ => Rectangle.Empty
        };

        protected override int HitTest(Point position)
        {
            for (int id = Back; id <= (ShowingCommands ? Insert : Next); id++)
                if (Button(id).Contains(position))
                    return id;
            if (ShowingCommands)
                for (int i = 0; i < Rows && _page * Rows + i < Entries.Count; i++)
                    if (RowBounds(i).Contains(position))
                        return Row + _page * Rows + i;
            return HitNone;
        }

        protected override void OnActivate(int hit)
        {
            PlayClickSound();
            _message = null;
            string line = _draft.Value.Trim();
            switch (hit)
            {
                case Back: BackRequested?.Invoke(); break;
                case Switch: Open(!ShowingCommands); break;
                case Previous: _page = Math.Max(0, _page - 1); break;
                case Next: _page = Math.Min(PageCount - 1, _page + 1); break;
                case Saved: _savedOnly = !_savedOnly; _page = 0; break;
                case Save: ToggleSaved(line); break;
                case Insert:
                    if (Available(line) && !line.Any(char.IsControl))
                        CommandChosen?.Invoke(line + " ");
                    else
                        _message = "Select an available command first.";
                    break;
                default:
                    int index = hit - Row;
                    if ((uint)index < (uint)Entries.Count)
                    {
                        _draft.Value = Entries[index].Line + " ";
                        _draft.MoveCursorToEnd();
                    }
                    break;
            }
        }

        protected override void DrawContent(SpriteBatch sb, float a)
        {
            void DrawButton(int id, string label, bool disabled = false) =>
                OrnateWidgets.Button(sb, Button(id), label, new WidgetState(Clicks.IsHover(id), Clicks.IsPressed(id), Disabled: disabled), a, 0.25f);

            DrawButton(Back, "Back");
            DrawButton(Switch, ShowingCommands ? "Help (F1)" : "Commands (J)");
            DrawButton(Previous, "Previous", _page == 0);
            DrawButton(Next, "Next", _page + 1 == PageCount);
            OrnateDraw.TextCentered(sb, $"{_page + 1} / {PageCount}", At(365, 464, 186, 42), 14f, OrnateStyle.Gold, a);
            if (!ShowingCommands)
            {
                var page = Pages[_page];
                OrnateWidgets.SectionHeader(sb, At(28, 115, 634, 40), page[0], a);
                for (int i = 1; i < page.Length; i++)
                    OrnateDraw.TextLeft(sb, page[i], At(40, 116 + 52 * i, 610, 42), 15f, OrnateStyle.TextLight, a);
                return;
            }

            DrawButton(Saved, _savedOnly ? "All commands" : "Saved commands");
            for (int i = 0; i < Rows && _page * Rows + i < Entries.Count; i++)
            {
                int index = _page * Rows + i;
                var entry = Entries[index];
                var row = RowBounds(i);
                OrnateWidgets.RowBackground(sb, row, index, Clicks.IsHover(Row + index), a);
                string caption = entry.Line.Length > 56 ? entry.Line[..53] + "..." : entry.Line;
                string hint = entry.Hint.Length > 70 ? entry.Hint[..67] + "..." : entry.Hint;
                OrnateDraw.TextLeft(sb, caption, At(40, 111 + i * 49, 610, 23), 14f, OrnateStyle.Gold, a);
                OrnateDraw.TextLeft(sb, hint, At(40, 134 + i * 49, 610, 20), 12f, OrnateStyle.TextMuted, a);
            }
            if (Entries.Count == 0)
                OrnateDraw.TextCentered(sb, "Select a command and use Save to add a favourite.", RowBounds(1), 14f, OrnateStyle.TextLight, a);

            OrnateWidgets.InputFrame(sb, At(28, 365, 424, 40), _draft.IsFocused, false, a);
            DrawButton(Save, _templates.ContainsKey(_draft.Value.Trim()) ? "Remove" : "Save");
            DrawButton(Insert, "To chat");
            OrnateDraw.TextCentered(sb, _message ?? "Choose a command, edit its arguments, then save locally or move it to chat.",
                At(28, 414, 634, 32), 13f, OrnateStyle.TextMuted, a);
        }
    }
}
