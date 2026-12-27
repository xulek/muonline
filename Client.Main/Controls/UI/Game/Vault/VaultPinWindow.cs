using System;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Client.Main.Controls.UI.Ornate;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Client.Main.Controls.UI.Game
{
    internal sealed class VaultPinWindow : OrnateWindowControl
    {
        private const int Apply = FirstHitId, Cancel = FirstHitId + 1, ToggleRemoval = FirstHitId + 2;
        private readonly TextFieldControl _pin, _repeat, _password;
        private readonly Func<ushort?, string, Task<bool>> _send;
        private bool _locked, _protected, _remove;
        private string _message;
        private int _generation;
        private long _deadline;

        public VaultPinWindow(Func<ushort?, string, Task<bool>> send) : base(new Point(250, 356))
        {
            _send = send;
            Title = "VAULT PIN";
            Visible = false;
            _pin = AddField("Four-digit PIN", 72);
            _repeat = AddField("Repeat PIN", 130);
            _password = AddField("Account password", 188);
        }

        private TextFieldControl AddField(string label, int y)
        {
            var field = TextFieldControl.Create();
            OrnateWidgets.StyleTextField(field, 14f);
            field.Label = label;
            field.MaskValue = true;
            field.AutoViewSize = false;
            field.X = 33;
            field.Y = y;
            field.ControlSize = field.ViewSize = new Point(184, 32);
            Controls.Add(field);
            return field;
        }

        public void Open(bool locked, bool hasPin)
        {
            _locked = locked;
            _protected = hasPin;
            Visible = true;
            Configure(false);
        }

        private void Configure(bool remove)
        {
            ClearFields();
            _message = string.Empty;
            _remove = remove;
            _pin.Visible = !remove;
            _repeat.Visible = !remove && !_locked;
            _password.Visible = !_locked;
            Clicks.Reset();
        }

        private void ClearFields()
        {
            Clear(_pin);
            Clear(_repeat);
            Clear(_password);

            void Clear(TextFieldControl field)
            {
                if (Scene != null && Scene.FocusControl == field)
                    Scene.FocusControl = null;
                field.OnBlur();
                field.Value = string.Empty;
                _ = field.Value; // also drop the cached display string
            }
        }

        public void Dismiss()
        {
            if (!Visible) return;
            Visible = false;
            _generation++;
            _deadline = 0;
            ClearFields();
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (!Visible) return;
            if (_deadline != 0 && Environment.TickCount64 >= _deadline)
            {
                _generation++;
                _deadline = 0;
                Configure(_remove);
                _message = "No response. Reopen vault.";
            }
            if (MuGame.Instance.Keyboard.IsKeyDown(Keys.Escape) && MuGame.Instance.PrevKeyboard.IsKeyUp(Keys.Escape))
            {
                Scene?.ConsumeKeyboardEscape();
                Dismiss();
            }
        }

        private Rectangle ActionBounds => At(20, 294, 102, 38);
        private Rectangle CancelBounds => At(128, 294, 102, 38);
        private Rectangle ToggleBounds => At(30, 230, 190, 30);
        private bool CanRemove => _protected && !_locked;

        protected override int HitTest(Point p) =>
            CancelBounds.Contains(p) ? Cancel :
            _deadline != 0 ? HitNone :
            ActionBounds.Contains(p) ? Apply :
            CanRemove && ToggleBounds.Contains(p) ? ToggleRemoval : HitNone;

        protected override void OnActivate(int hit)
        {
            if (hit == Cancel) Dismiss();
            else if (hit == ToggleRemoval) Configure(!_remove);
            else if (hit == Apply) Submit();
        }

        private void Submit()
        {
            ushort pin = 0;
            if (!_remove && (_pin.Value.Length != 4 ||
                !ushort.TryParse(_pin.Value, NumberStyles.None, CultureInfo.InvariantCulture, out pin)))
            {
                _message = "Enter four digits.";
                return;
            }
            if (!_locked && !_remove && _pin.Value != _repeat.Value)
            {
                _message = "PINs do not match.";
                return;
            }
            if (!_locked && (_password.Value.Length == 0 || _password.Value.Contains('\0') ||
                Encoding.UTF8.GetByteCount(_password.Value) > 20))
            {
                _message = "Password must be 1-20 bytes.";
                return;
            }
            _message = "Waiting for server...";
            _deadline = Environment.TickCount64 + 10000;
            _ = ObserveSendAsync(_send(_remove ? null : pin, _locked ? null : _password.Value), ++_generation);
            ConfigurePending();
        }

        private void ConfigurePending()
        {
            ClearFields();
            _pin.Visible = _repeat.Visible = _password.Visible = false;
        }

        private async Task ObserveSendAsync(Task<bool> sent, int generation)
        {
            if (await sent.ConfigureAwait(false)) return;
            MuGame.ScheduleOnMainThread(() =>
            {
                if (_generation != generation) return;
                _deadline = 0;
                Configure(_remove);
                _message = "Request could not be sent.";
            });
        }

        protected override void DrawContent(SpriteBatch sb, float a)
        {
            DrawField(_pin);
            DrawField(_repeat);
            DrawField(_password);
            if (CanRemove && _deadline == 0)
                OrnateWidgets.Button(sb, ToggleBounds, _remove ? "Change PIN instead" : "Remove PIN instead",
                    new WidgetState(Clicks.IsHover(ToggleRemoval), Clicks.IsPressed(ToggleRemoval)), a);
            OrnateDraw.TextCentered(sb, _message, At(10, 264, 230, 24), 12f, OrnateStyle.Gold, a);
            OrnateWidgets.Button(sb, ActionBounds, _locked ? "Unlock" : _remove ? "Remove" : "Set PIN",
                new WidgetState(Clicks.IsHover(Apply), Clicks.IsPressed(Apply)), a);
            OrnateWidgets.Button(sb, CancelBounds, "Cancel", new WidgetState(Clicks.IsHover(Cancel), Clicks.IsPressed(Cancel)), a);

            void DrawField(TextFieldControl field)
            {
                if (!field.Visible) return;
                OrnateDraw.TextLeft(sb, field.Label, At(24, field.Y - 21, 202, 20), 12f, OrnateStyle.Gold, a);
                OrnateWidgets.InputFrame(sb, At(23, field.Y - 1, 204, 34), field.IsFocused, false, a);
            }
        }
    }
}
