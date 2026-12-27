using Client.Main.Controls.UI;
using Client.Main;
using Client.Main.Controls;
using Client.Main.Models;
using Microsoft.Xna.Framework.Input;
using System;
using System.Threading.Tasks;

namespace MuAndroid
{
    public class AndroidTextFieldControl : TextFieldControl
    {
        private bool _keyboardOpen;
        private int _focusVersion;

        public override void OnFocus()
        {
            base.OnFocus();
            // A tap gives focus on press. Wait for the click so the same tap cannot reopen the dialog.
            if (!IsMousePressed)
                OpenKeyboard();
        }

        public override bool OnClick()
        {
            bool handled = base.OnClick();
            // A second tap after cancel or confirmation does not change the scene's focus.
            if (!IsFocused || !HasFocus)
                return handled;

            OpenKeyboard();
            return true;
        }

        private void OpenKeyboard()
        {
            if (_keyboardOpen || KeyboardInput.IsVisible)
                return;

            _keyboardOpen = true;
            _ = EditAsync(_focusVersion);
        }

        private async Task EditAsync(int focusVersion)
        {
            string result = null;
            try
            {
                result = await KeyboardInput.Show(
                    title: Label,
                    description: Placeholder,
                    defaultText: Value,
                    usePasswordMode: MaskValue
                ).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The user dismissed the keyboard.
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("MuAndroid", $"Keyboard input failed: {ex}");
            }

            MuGame.ScheduleOnMainThread(() =>
            {
                _keyboardOpen = false;
                if (result == null || focusVersion != _focusVersion || !IsFocused || !HasFocus ||
                    Scene != MuGame.Instance?.ActiveScene)
                    return;

                for (GameControl control = this; control != null; control = control.Parent)
                    if (!control.Visible || control.Status != GameControlStatus.Ready)
                        return;

                if (Value == result)
                    return;

                Value = result;
                OnValueChanged();
            });
        }

        public override void OnBlur()
        {
            _focusVersion++;
            base.OnBlur();
        }

        private void OnTextInput(object sender, TextInputEventArgs e)
        {
            bool textChanged = false;

            // Handle control keys by character or key code
            if (e.Character == '\r' || e.Key == Keys.Enter)
            {
                OnEnterKeyPressed();
                OnValueChanged();
                return; // Enter usually consumes the event
            }
            else if (e.Character == '\b' || e.Key == Keys.Back)
            {
                // Backspace - delete last character
                if (_inputText.Length > 0)
                {
                    _inputText.Remove(_inputText.Length - 1, 1);
                    textChanged = true;
                }
            }
            else if (e.Character != '\0' && !char.IsControl(e.Character))
            {
                // Standard printable character input
                _inputText.Append(e.Character);
                textChanged = true;
            }

            if (textChanged)
            {
                UpdateScrollOffset();
                MoveCursorToEnd();
                OnValueChanged();
            }
        }
    }
}
