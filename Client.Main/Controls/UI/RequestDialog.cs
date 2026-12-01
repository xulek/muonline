using Client.Main.Graphics;
using Client.Main.Helpers;
using Client.Main.Models;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Text;
using Client.Main.Controls.UI.Common;
using Client.Main.Controls.UI.Game.Common;
using Client.Main.Controllers;

namespace Client.Main.Controls.UI
{
    public class RequestDialog : DialogControl
    {
        // ═══════════════════════════════════════════════════════════════
        // MODERN DARK THEME (muonline-ui-design skill)
        // ═══════════════════════════════════════════════════════════════
        private static class Theme
        {
            // Background layers (5 levels for depth)
            public static Color BgDarkest => ModernHudTheme.BgDarkest;
            public static Color BgDark => ModernHudTheme.BgDark;
            public static Color BgMid => ModernHudTheme.BgMid;
            public static Color BgLight => ModernHudTheme.BgLight;
            public static Color BgLighter => ModernHudTheme.BgLighter;

            // Primary Accent - Warm Gold (MU signature color)
            public static Color Accent => ModernHudTheme.Accent;
            public static Color AccentBright => ModernHudTheme.AccentBright;
            public static Color AccentDim => ModernHudTheme.AccentDim;
            public static Color AccentGlow => ModernHudTheme.AccentGlow;

            // Secondary accent - Cool Blue (optional)
            public static Color Secondary => ModernHudTheme.Secondary;
            public static Color SecondaryBright => ModernHudTheme.SecondaryBright;
            public static Color SecondaryDim => ModernHudTheme.SecondaryDim;

            // Borders (3 levels)
            public static Color BorderOuter => ModernHudTheme.BorderOuter;
            public static Color BorderInner => ModernHudTheme.BorderInner;
            public static Color BorderHighlight => ModernHudTheme.BorderHighlight;

            // Interactive Elements
            public static Color SlotBg => ModernHudTheme.SlotBg;
            public static Color SlotBorder => ModernHudTheme.SlotBorder;
            public static Color SlotHover => ModernHudTheme.SlotHover;
            public static Color SlotSelected => ModernHudTheme.SlotSelected;

            // Text (4 levels)
            public static Color TextWhite => ModernHudTheme.TextWhite;
            public static Color TextGold => ModernHudTheme.TextGold;
            public static Color TextGray => ModernHudTheme.TextGray;
            public static Color TextDark => ModernHudTheme.TextDark;

            // Status colors
            public static Color Success => ModernHudTheme.Success;
            public static Color Warning => ModernHudTheme.Warning;
            public static Color Danger => ModernHudTheme.Danger;
        }

        private const int BASE_BG_WIDTH = 352;
        private const int BASE_BG_HEIGHT = 113;
        private const int SIDE_PAD = 20;
        private const int TOP_PAD = 25;
        private const int BTN_GAP = 10;

        private readonly LabelControl _label;
        private readonly ButtonControl _acceptButton;
        private readonly ButtonControl _rejectButton;

        private bool _infoOnly = false; // single OK button mode

        private RenderTarget2D _staticSurface;
        private bool _staticSurfaceDirty = true;

        private static readonly ILogger _logger
            = MuGame.AppLoggerFactory?.CreateLogger<RequestDialog>();

        public event EventHandler Accepted;
        public event EventHandler Rejected;

        private string _rawText = string.Empty;

        public string Text
        {
            get => _rawText;
            set
            {
                _rawText = value ?? string.Empty;
                UpdateWrappedText();
                AdjustSizeAndLayout();
            }
        }

        private RequestDialog()
        {
            Interactive = true; // consume mouse interactions over the dialog
            Align = ControlAlign.HorizontalCenter | ControlAlign.VerticalCenter;
            AutoViewSize = false;
            BorderThickness = 0;
            BackgroundColor = Color.Transparent;

            _label = new LabelControl
            {
                FontSize = 14f,
                TextColor = Theme.TextWhite,
                TextAlign = HorizontalAlign.Center
            };
            Controls.Add(_label);

            _acceptButton = MakeButton(
                text: "Accept",
                bg: Theme.BgDarkest,
                bgH: Color.Lerp(Theme.BgLight, Theme.AccentDim, 0.35f),
                bgP: Color.Lerp(Theme.BgDarkest, Theme.AccentDim, 0.55f),
                border: Theme.BorderInner,
                textColor: Theme.TextWhite,
                hoverTextColor: Theme.TextGold,
                disabledTextColor: Theme.TextDark);
            _acceptButton.Click += (s, e) => { Accepted?.Invoke(this, EventArgs.Empty); Close(); };
            Controls.Add(_acceptButton);

            _rejectButton = MakeButton(
                text: "Reject",
                bg: Theme.BgDarkest,
                bgH: Color.Lerp(Theme.BgLight, Theme.Danger, 0.25f),
                bgP: Color.Lerp(Theme.BgDarkest, Theme.Danger, 0.45f),
                border: Theme.BorderInner,
                textColor: Theme.TextWhite,
                hoverTextColor: Theme.TextGold,
                disabledTextColor: Theme.TextDark);
            _rejectButton.Click += (s, e) => { Rejected?.Invoke(this, EventArgs.Empty); Close(); };
            Controls.Add(_rejectButton);

            AdjustButtonSize(_acceptButton);
            AdjustButtonSize(_rejectButton);

            UpdateWrappedText();
            AdjustSizeAndLayout();
        }

        private void SetButtonLabels(string acceptText, string rejectText)
        {
            bool layoutNeedsUpdate = false;
            if (!string.IsNullOrWhiteSpace(acceptText) && !_acceptButton.Text.Equals(acceptText, StringComparison.Ordinal))
            {
                _acceptButton.Text = acceptText;
                AdjustButtonSize(_acceptButton);
                layoutNeedsUpdate = true;
            }

            if (!string.IsNullOrWhiteSpace(rejectText) && !_rejectButton.Text.Equals(rejectText, StringComparison.Ordinal))
            {
                _rejectButton.Text = rejectText;
                AdjustButtonSize(_rejectButton);
                layoutNeedsUpdate = true;
            }

            if (layoutNeedsUpdate)
            {
                AdjustSizeAndLayout();
            }
        }

        private static void AdjustButtonSize(ButtonControl button)
        {
            var font = GraphicsManager.Instance?.Font;
            if (font == null)
            {
                return;
            }

            float scale = button.FontSize / Constants.BASE_FONT_SIZE;
            float width = font.MeasureString(button.Text ?? string.Empty).X * scale;
            int paddedWidth = (int)Math.Ceiling(width) + 24;
            int height = button.ViewSize.Y;
            int finalWidth = Math.Max(paddedWidth, button.ViewSize.X);
            button.ViewSize = new Point(finalWidth, height);
            button.ControlSize = new Point(finalWidth, height);
        }

        private void SetInfoMode()
        {
            _infoOnly = true;
            _acceptButton.Text = "OK";
            AdjustButtonSize(_acceptButton);
            _rejectButton.Visible = false;
            AdjustSizeAndLayout();
        }

        private void AdjustSizeAndLayout()
        {
            int width = BASE_BG_WIDTH;

            int textHeight = _label.ControlSize.Y;
            int buttonsBlock = _acceptButton.ViewSize.Y + 20;
            int wantedH = TOP_PAD + textHeight + 20 + buttonsBlock;
            int height = Math.Max(BASE_BG_HEIGHT, wantedH);

            ControlSize = new Point(width, height);
            ViewSize = ControlSize;

            _label.X = (width - _label.ControlSize.X) / 2;
            _label.Y = TOP_PAD;

            int btnY = height - _acceptButton.ViewSize.Y - 20;
            if (_infoOnly)
            {
                // Center single OK button
                int startX = (width - _acceptButton.ViewSize.X) / 2;
                _acceptButton.X = startX;
                _acceptButton.Y = btnY;
            }
            else
            {
                int totalBtnsWidth = _acceptButton.ViewSize.X + _rejectButton.ViewSize.X + BTN_GAP;
                int startX = (width - totalBtnsWidth) / 2;
                _acceptButton.X = startX;
                _acceptButton.Y = btnY;
                _rejectButton.X = startX + _acceptButton.ViewSize.X + BTN_GAP;
                _rejectButton.Y = btnY;
            }

            InvalidateStaticSurface();
        }

        private void UpdateWrappedText()
        {
            var font = GraphicsManager.Instance?.Font;
            if (font == null) { _label.Text = _rawText; return; }

            float scale = _label.FontSize / Constants.BASE_FONT_SIZE;
            float maxWidth = BASE_BG_WIDTH - SIDE_PAD * 2;
            // Explicit line breaks are kept; each paragraph is wrapped on its own.
            var lines = new List<string>();
            foreach (var paragraph in (_rawText ?? string.Empty).Replace("\r", string.Empty).Split('\n'))
            {
                var current = new StringBuilder();
                foreach (var w in paragraph.Split(' '))
                {
                    string test = (current.Length == 0) ? w : current + " " + w;
                    float tw = font.MeasureString(test).X * scale;

                    if (tw <= maxWidth || current.Length == 0)
                    {
                        current.Clear();
                        current.Append(test);
                    }
                    else
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                        current.Append(w);
                    }
                }

                lines.Add(current.ToString());
            }

            _label.Text = string.Join("\n", lines);
        }

        private static ButtonControl MakeButton(string text,
                                                Color bg, Color bgH, Color bgP,
                                                Color border,
                                                Color textColor, Color hoverTextColor, Color disabledTextColor)
            => new ButtonControl
            {
                Text = text,
                FontSize = 12f,
                ViewSize = new Point(70, 30),
                ControlSize = new Point(70, 30),
                BackgroundColor = bg,
                HoverBackgroundColor = bgH,
                PressedBackgroundColor = bgP,
                BorderColor = border,
                BorderThickness = 1,
                TextColor = textColor,
                HoverTextColor = hoverTextColor,
                DisabledTextColor = disabledTextColor
            };

        public static RequestDialog Show(string text,
                                         Action onAccept = null,
                                         Action onReject = null,
                                         string acceptText = null,
                                         string rejectText = null)
        {
            var scene = MuGame.Instance?.ActiveScene;
            if (scene == null)
            {
                _logger?.LogDebug("[RequestDialog.Show] Error: ActiveScene is null.");
                return null;
            }

            foreach (var r in scene.Controls.OfType<RequestDialog>().ToList())
                r.Close();

            var dlg = new RequestDialog { Text = text };
            dlg.SetButtonLabels(acceptText, rejectText);
            if (onAccept != null) dlg.Accepted += (s, e) => onAccept();
            if (onReject != null) dlg.Rejected += (s, e) => onReject();

            dlg.ShowDialog();
            dlg.BringToFront();
            return dlg;
        }

        /// <summary>
        /// Shows a simple informational dialog with a centered OK button.
        /// </summary>
        public static RequestDialog ShowInfo(string text)
        {
            var scene = MuGame.Instance?.ActiveScene;
            if (scene == null)
            {
                _logger?.LogDebug("[RequestDialog.ShowInfo] Error: ActiveScene is null.");
                return null;
            }

            // Close existing dialogs
            foreach (var r in scene.Controls.OfType<RequestDialog>().ToList())
                r.Close();

            var dlg = new RequestDialog { Text = text };
            dlg.SetInfoMode();
            dlg.ShowDialog();
            dlg.BringToFront();
            return dlg;
        }

        public override void Draw(GameTime gameTime)
        {
            if (Status != GameControlStatus.Ready || !Visible) return;

            EnsureStaticSurface();

            var sb = GraphicsManager.Instance.Sprite;
            using var scope = new SpriteBatchScope(sb, SpriteSortMode.Deferred, BlendState.AlphaBlend, GraphicsManager.GetQualityLinearSamplerState(), transform: UiScaler.SpriteTransform);

            sb.Draw(_staticSurface, DisplayRectangle, Color.White * Alpha);

            var controls = Controls.GetSnapshotArray();
            for (int i = 0; i < controls.Length; i++)
            {
                controls[i].Draw(gameTime);
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            Client.Main.Graphics.UiRenderTargetPool.Return(_staticSurface);
            _staticSurface = null;
        }

        // Consume clicks anywhere on the dialog (background or label), so they don't reach the world.
        public override bool OnClick()
        {
            return true; // don't propagate; buttons will handle their own click events
        }

        private void EnsureStaticSurface()
        {
            if (!_staticSurfaceDirty && _staticSurface != null && !_staticSurface.IsDisposed)
            {
                return;
            }

            var gd = GraphicsManager.Instance?.GraphicsDevice;
            if (gd == null || ControlSize.X <= 0 || ControlSize.Y <= 0)
            {
                return;
            }

            Client.Main.Graphics.UiRenderTargetPool.Return(_staticSurface);
            _staticSurface = Client.Main.Graphics.UiRenderTargetPool.Rent(gd, ControlSize.X, ControlSize.Y);

            var prevTargets = gd.GetRenderTargets();
            gd.SetRenderTarget(_staticSurface);
            gd.Clear(Color.Transparent);

            var sb = GraphicsManager.Instance.Sprite;
            using (new SpriteBatchScope(sb, SpriteSortMode.Deferred, BlendState.AlphaBlend))
            {
                DrawStaticElements(sb);
            }

            gd.SetRenderTargets(prevTargets);
            _staticSurfaceDirty = false;
        }

        private void InvalidateStaticSurface() => _staticSurfaceDirty = true;

        protected override void OnThemeChanged(UiThemeChangedEventArgs e)
        {
            base.OnThemeChanged(e);
            _label.TextColor = Theme.TextWhite;
            _acceptButton.BackgroundColor = Theme.BgDarkest;
            _acceptButton.HoverBackgroundColor = Color.Lerp(Theme.BgLight, Theme.AccentDim, 0.35f);
            _acceptButton.PressedBackgroundColor = Color.Lerp(Theme.BgDarkest, Theme.AccentDim, 0.55f);
            _acceptButton.BorderColor = Theme.BorderInner;
            _acceptButton.TextColor = Theme.TextWhite;
            _acceptButton.HoverTextColor = Theme.TextGold;
            _acceptButton.DisabledTextColor = Theme.TextDark;
            _rejectButton.BackgroundColor = Theme.BgDarkest;
            _rejectButton.HoverBackgroundColor = Color.Lerp(Theme.BgLight, Theme.Danger, 0.25f);
            _rejectButton.PressedBackgroundColor = Color.Lerp(Theme.BgDarkest, Theme.Danger, 0.45f);
            _rejectButton.BorderColor = Theme.BorderInner;
            _rejectButton.TextColor = Theme.TextWhite;
            _rejectButton.HoverTextColor = Theme.TextGold;
            _rejectButton.DisabledTextColor = Theme.TextDark;
            UpdateWrappedText();
            AdjustSizeAndLayout();
            InvalidateStaticSurface();
        }

        private void DrawStaticElements(SpriteBatch sb)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null)
            {
                return;
            }

            var windowRect = new Rectangle(0, 0, ControlSize.X, ControlSize.Y);
            DrawWindowBackground(sb, windowRect);

            // Top accent lines (simple chrome, no external textures)
            sb.Draw(pixel, new Rectangle(20, 10, ControlSize.X - 40, 2), Theme.Accent * 0.85f);
            sb.Draw(pixel, new Rectangle(30, 12, ControlSize.X - 60, 1), Theme.Accent * 0.25f);

            int footerTop = Math.Clamp(_acceptButton.Y - 12, 12, ControlSize.Y - 12);
            var contentRect = new Rectangle(12, 16, ControlSize.X - 24, Math.Max(0, footerTop - 26));
            var footerRect = new Rectangle(12, footerTop, ControlSize.X - 24, Math.Max(0, ControlSize.Y - footerTop - 12));

            if (contentRect.Height > 0)
            {
                DrawPanel(sb, contentRect, Theme.BgMid);
            }

            if (footerRect.Height > 0)
            {
                DrawPanel(sb, footerRect, Theme.BgMid);
            }

            int sepY = footerTop - 2;
            if (sepY > 0)
            {
                int half = (ControlSize.X - 40) / 2;
                UiDrawHelper.DrawHorizontalGradient(sb, new Rectangle(20, sepY, half, 1), Color.Transparent, Theme.BorderInner);
                UiDrawHelper.DrawHorizontalGradient(sb, new Rectangle(20 + half, sepY, half, 1), Theme.BorderInner, Color.Transparent);
            }
        }

        private void DrawWindowBackground(SpriteBatch sb, Rectangle rect)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            sb.Draw(pixel, rect, Theme.BorderOuter);

            var inner = new Rectangle(rect.X + 2, rect.Y + 2, rect.Width - 4, rect.Height - 4);
            UiDrawHelper.DrawVerticalGradient(sb, inner, Theme.BgDark, Theme.BgDarkest);

            sb.Draw(pixel, new Rectangle(inner.X, inner.Y, inner.Width, 1), Theme.BorderInner * 0.5f);
            UiDrawHelper.DrawCornerAccents(sb, rect, Theme.Accent * 0.35f, size: 10);
        }

        private static void DrawPanel(SpriteBatch sb, Rectangle rect, Color bg, bool withGlow = false)
        {
            UiDrawHelper.DrawPanel(sb, rect, bg,
                Theme.BorderInner,
                Theme.BorderOuter,
                Theme.BorderHighlight * 0.3f,
                withGlow,
                withGlow ? Theme.Accent * 0.15f : null);
        }
    }
}
