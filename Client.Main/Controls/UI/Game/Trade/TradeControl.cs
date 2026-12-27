using System;
using Client.Main.Controls.UI.Ornate;
using System.Collections.Generic;
using System.Threading.Tasks;
using Client.Main;
using Client.Main.Content;
using Client.Main.Controllers;
using Client.Main.Core.Client;
using Client.Main.Core.Utilities;
using Client.Main.Controls.UI.Common;
using Client.Main.Controls.UI.Game.Common;
using Client.Main.Controls.UI.Game.Inventory;
using Client.Main.Networking;
using Client.Main.Models;
using Client.Main.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MUnique.OpenMU.Network.Packets;
using MUnique.OpenMU.Network.Packets.ServerToClient;

namespace Client.Main.Controls.UI.Game.Trade
{
    /// <summary>
    /// Player-to-player trade window with two 8x4 grids (partner + player).
    /// </summary>
    public class TradeControl : UIControl, IKeyboardCapture
    {
        // ═══════════════════════════════════════════════════════════════
        // WINDOW DIMENSIONS
        // ═══════════════════════════════════════════════════════════════
        private const int WINDOW_WIDTH = 396;
        private const int WINDOW_HEIGHT = 650;

        private const int HEADER_HEIGHT = 52;
        private const int PARTNER_INFO_HEIGHT = 30;
        private const int GRID_PADDING = 10;
        private const int WINDOW_MARGIN = 12;
        private const int MONEY_INPUT_HEIGHT = 32;
        private const int TRADE_BUTTON_HEIGHT = 48;
        private const int DIVIDER_HEIGHT = 30;

        private const int TRADE_COLUMNS = 8;
        private const int TRADE_ROWS = 4;
        private const int TRADE_SQUARE_WIDTH = 34;
        private const int TRADE_SQUARE_HEIGHT = 34;
        // Matches the original client behavior (~150 frames @ 60fps).
        private const int TRADE_RED_SECONDS = 3;

        private static readonly int GRID_WIDTH = TRADE_COLUMNS * TRADE_SQUARE_WIDTH;
        private static readonly int GRID_HEIGHT = TRADE_ROWS * TRADE_SQUARE_HEIGHT;

        // ═══════════════════════════════════════════════════════════════
        // MODERN DARK THEME
        // ═══════════════════════════════════════════════════════════════
        private static class Theme
        {
            public static Color BgDarkest => ModernHudTheme.BgDarkest;
            public static Color BgDark => ModernHudTheme.BgDark;
            public static Color BgMid => ModernHudTheme.BgMid;
            public static Color BgLight => ModernHudTheme.BgLight;

            public static Color Accent => ModernHudTheme.Accent;
            public static Color AccentBright => ModernHudTheme.AccentBright;
            public static Color AccentDim => ModernHudTheme.AccentDim;
            public static Color AccentGlow => ModernHudTheme.AccentGlow;

            public static Color Secondary => ModernHudTheme.Secondary;

            public static Color BorderOuter => ModernHudTheme.BorderOuter;
            public static Color BorderInner => ModernHudTheme.BorderInner;
            public static Color BorderHighlight => ModernHudTheme.BorderHighlight;

            public static Color SlotBg => ModernHudTheme.SlotBg;
            public static Color SlotBorder => ModernHudTheme.SlotBorder;
            public static Color SlotHover => ModernHudTheme.SlotHover;
            public static Color SlotSelected => ModernHudTheme.SlotSelected;

            public static readonly Color GlowNormal = new(150, 150, 150, 25);
            public static readonly Color GlowMagic = new(100, 150, 255, 50);
            public static readonly Color GlowExcellent = new(120, 255, 120, 60);
            public static readonly Color GlowAncient = new(80, 200, 255, 70);
            public static readonly Color GlowLegendary = new(255, 180, 80, 70);

            public static Color TextWhite => ModernHudTheme.TextWhite;
            public static Color TextGold => ModernHudTheme.TextGold;
            public static Color TextGray => ModernHudTheme.TextGray;

            public static Color Success => ModernHudTheme.Success;
            public static Color Warning => ModernHudTheme.Warning;
            public static Color Danger => ModernHudTheme.Danger;

            // Level-based partner name colors
            public static Color LevelRed => ModernHudTheme.Danger;      // 1-49
            public static Color LevelOrange => ModernHudTheme.Warning;  // 50-99
            public static Color LevelGreen => ModernHudTheme.Success;   // 100-199
            public static Color LevelWhite => ModernHudTheme.TextWhite; // 200+
        }

        private static readonly ItemGlowPalette GlowPalette = new(
            Theme.GlowNormal,
            Theme.GlowMagic,
            Theme.GlowExcellent,
            Theme.GlowAncient,
            Theme.GlowLegendary);

        // ═══════════════════════════════════════════════════════════════
        // FIELDS
        // ═══════════════════════════════════════════════════════════════
        private static TradeControl _instance;

        private readonly List<InventoryItem> _partnerItems = new();
        private readonly List<InventoryItem> _rememberedOffers = new();
        private readonly HashSet<InventoryItem> _changedOffers = new();
        private bool _confirmChangedOffer;
        private long _reviewStarted;
        private readonly List<InventoryItem> _myItems = new();
        private InventoryItem[,] _partnerGrid = new InventoryItem[TRADE_COLUMNS, TRADE_ROWS];
        private InventoryItem[,] _myGrid = new InventoryItem[TRADE_COLUMNS, TRADE_ROWS];

        private readonly Dictionary<string, Texture2D> _itemTextureCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(InventoryItem item, int width, int height, bool animated), Texture2D> _bmdPreviewCache = new();

        private Rectangle _headerRect;
        private Rectangle _partnerInfoRect;
        private Rectangle _partnerGridFrameRect;
        private Rectangle _partnerGridRect;
        private Rectangle _partnerMoneyRect;
        private Rectangle _dividerRect;
        private Rectangle _myInfoRect;
        private Rectangle _myGridFrameRect;
        private Rectangle _myGridRect;
        private Rectangle _myMoneyInputRect;
        private Rectangle _tradeButtonRect;
        private Rectangle _closeButtonRect;

        private RenderTarget2D _staticSurface;
        private bool _staticSurfaceDirty = true;

        private SpriteFont _font;
        private CharacterState _characterState;
        private readonly NetworkManager _networkManager;
        private readonly ILogger<TradeControl> _logger;

        private InventoryItem _hoveredItem;
        private Point _hoveredSlot = new(-1, -1);
        private bool _hoverIsPartnerGrid;

        private InventoryItem _draggedItem;
        private Point _draggedOriginalSlot = new(-1, -1);
        private Point _pendingDropSlot = new(-1, -1);

        private GameTime _currentGameTime;
        private bool _closeHovered;
        private bool _tradeButtonHovered;

        // Money input
        private const uint MaxZen = 2_000_000_000;
        private const int MoneyInputMaxDigits = 10;
        private const double CursorBlinkIntervalMs = 500;
        private bool _isMoneyInputActive;

        /// <summary>The amount field reads digits itself while it is active.</summary>
        public bool IsCapturingKeyboard => Visible && _isMoneyInputActive;
        private bool _moneyInputHovered;
        private string _moneyInputText = string.Empty;
        private double _moneyInputBlinkTimer;
        private bool _moneyInputShowCursor;

        // Window drag support
        private bool _isDragging;
        private Point _dragOffset;
        private DateTime _lastClickTime = DateTime.MinValue;

        // Trade state
        private string _partnerName = string.Empty;
        private ushort _partnerLevel;
        private string _partnerGuild = string.Empty;
        private uint _partnerMoney;
        private uint _myMoney;
        private TradeButtonStateChanged.TradeButtonState _myButtonState = TradeButtonStateChanged.TradeButtonState.Unchecked;
        private TradeButtonStateChanged.TradeButtonState _partnerButtonState = TradeButtonStateChanged.TradeButtonState.Unchecked;
        private DateTime _myLockEndTime = DateTime.MinValue;
        private DateTime _partnerLockEndTime = DateTime.MinValue;

        private bool IsMyTradeLocked => _myButtonState == TradeButtonStateChanged.TradeButtonState.Checked;
        private bool IsPartnerTradeLocked => _partnerButtonState == TradeButtonStateChanged.TradeButtonState.Checked;
        private bool IsMyButtonCoolingDown => _myButtonState == TradeButtonStateChanged.TradeButtonState.Red && _myLockEndTime > DateTime.UtcNow;

        private readonly object _tradeSendLock = new();
        private Task _tradeSendChain = Task.CompletedTask;

        // ═══════════════════════════════════════════════════════════════
        // CONSTRUCTOR
        // ═══════════════════════════════════════════════════════════════
        private TradeControl(NetworkManager networkManager = null, ILoggerFactory loggerFactory = null)
        {
            _networkManager = networkManager ?? MuGame.Network;
            var factory = loggerFactory ?? MuGame.AppLoggerFactory;
            _logger = factory?.CreateLogger<TradeControl>();

            BuildLayoutMetrics();

            ControlSize = new Point(WINDOW_WIDTH, WINDOW_HEIGHT);
            ViewSize = ControlSize;
            AutoViewSize = false;
            Interactive = true;
            Visible = false;
            Align = ControlAlign.VerticalCenter | ControlAlign.HorizontalCenter;

            EnsureCharacterState();
        }

        public static TradeControl Instance => _instance ??= new TradeControl();

        // ═══════════════════════════════════════════════════════════════
        // PUBLIC API (for inventory drop support)
        // ═══════════════════════════════════════════════════════════════
        public InventoryItem GetDraggedItem() => _draggedItem;

        public Point GetSlotAtScreenPosition(Point screenPos)
        {
            return ItemGridRenderHelper.GetSlotAtScreenPosition(
                DisplayRectangle, _myGridRect, TRADE_COLUMNS, TRADE_ROWS,
                TRADE_SQUARE_WIDTH, TRADE_SQUARE_HEIGHT, screenPos);
        }

        public bool CanPlaceAt(Point gridSlot, InventoryItem item)
        {
            return !IsMyTradeLocked && CanPlaceAt(_myGrid, gridSlot, item);
        }

        public bool AcceptItemFromInventory(InventoryItem item, Point dropSlot, byte inventorySlot)
        {
            if (item == null || !CanPlaceAt(dropSlot, item)) return false;

            byte tradeSlot = (byte)(dropSlot.Y * TRADE_COLUMNS + dropSlot.X);
            return TryMoveTradeItem(item, ItemStorageKind.Inventory, inventorySlot, ItemStorageKind.Trade, tradeSlot);
        }

        private bool TryMoveTradeItem(InventoryItem item, ItemStorageKind source, byte from, ItemStorageKind target, byte to)
        {
            var service = _networkManager?.GetCharacterService();
            if (service == null || _characterState?.IsTradeActive != true || IsMyTradeLocked ||
                !_characterState.TryBeginStorageMove(source, from, target, to))
                return false;

            var pending = _characterState.PendingStorageMove;
            var raw = item.RawData;
            EnqueueTradeSend(() => pending != null && ReferenceEquals(_characterState?.PendingStorageMove, pending)
                ? service.SendStorageItemMoveAsync(source, from, target, to, _networkManager.TargetVersion, raw)
                : Task.CompletedTask);
            return true;
        }

        public void DrawPickedPreview(SpriteBatch spriteBatch, GameTime gameTime)
        {
            if (_draggedItem == null || spriteBatch == null) return;

            int w = _draggedItem.Definition.Width * TRADE_SQUARE_WIDTH;
            int h = _draggedItem.Definition.Height * TRADE_SQUARE_HEIGHT;

            Point mouse = MuGame.Instance.UiMouseState.Position;
            var destRect = new Rectangle(mouse.X - w / 2, mouse.Y - h / 2, w, h);

            Texture2D texture = ResolveItemTexture(_draggedItem, w, h, animated: false)
                                ?? BmdPreviewRenderer.GetPreview(
                                    _draggedItem,
                                    _draggedItem.Definition.Width * InventoryControl.INVENTORY_SQUARE_WIDTH,
                                    _draggedItem.Definition.Height * InventoryControl.INVENTORY_SQUARE_HEIGHT);

            if (texture != null)
            {
                spriteBatch.Draw(texture, destRect, Color.White * 0.85f);
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // LAYOUT
        // ═══════════════════════════════════════════════════════════════
        private void BuildLayoutMetrics()
        {
            int currentY = 0;

            // Header
            _headerRect = new Rectangle(0, currentY, WINDOW_WIDTH, HEADER_HEIGHT);
            currentY += HEADER_HEIGHT;

            // Partner info
            _partnerInfoRect = new Rectangle(WINDOW_MARGIN, currentY, WINDOW_WIDTH - WINDOW_MARGIN * 2, PARTNER_INFO_HEIGHT);
            currentY += PARTNER_INFO_HEIGHT;

            // Partner grid frame
            int gridFrameWidth = GRID_WIDTH + GRID_PADDING * 2;
            int gridFrameHeight = GRID_PADDING * 2 + GRID_HEIGHT;
            _partnerGridFrameRect = new Rectangle(WINDOW_MARGIN, currentY, gridFrameWidth, gridFrameHeight);

            _partnerGridRect = new Rectangle(
                _partnerGridFrameRect.X + GRID_PADDING,
                _partnerGridFrameRect.Y + GRID_PADDING,
                GRID_WIDTH,
                GRID_HEIGHT);
            currentY += gridFrameHeight + 4;

            // Partner money display
            _partnerMoneyRect = new Rectangle(WINDOW_MARGIN + 50, currentY, 200, 24);
            currentY += 28;

            // Divider with warning
            _dividerRect = new Rectangle(0, currentY, WINDOW_WIDTH, DIVIDER_HEIGHT);
            currentY += DIVIDER_HEIGHT;

            // My info
            _myInfoRect = new Rectangle(WINDOW_MARGIN, currentY, WINDOW_WIDTH - WINDOW_MARGIN * 2, 20);
            currentY += 20;

            // My grid frame
            _myGridFrameRect = new Rectangle(WINDOW_MARGIN, currentY, gridFrameWidth, gridFrameHeight);

            _myGridRect = new Rectangle(
                _myGridFrameRect.X + GRID_PADDING,
                _myGridFrameRect.Y + GRID_PADDING,
                GRID_WIDTH,
                GRID_HEIGHT);
            currentY += gridFrameHeight + 4;

            // My money input
            _myMoneyInputRect = new Rectangle(WINDOW_MARGIN + 50, currentY, 200, MONEY_INPUT_HEIGHT);
            currentY += MONEY_INPUT_HEIGHT + 8;

            // Trade button
            _tradeButtonRect = new Rectangle(
                WINDOW_MARGIN + 40,
                currentY,
                gridFrameWidth - 80,
                TRADE_BUTTON_HEIGHT);

            // Close button
            _closeButtonRect = new Rectangle(WINDOW_WIDTH - 30, 10, 20, 20);
        }

        // ═══════════════════════════════════════════════════════════════
        // LIFECYCLE
        // ═══════════════════════════════════════════════════════════════
        public override async Task Load()
        {
            await base.Load();
            _font = GraphicsManager.Instance.Font;
            InvalidateStaticSurface();
        }

        public void Show()
        {
            if (_characterState?.IsTradeActive != true) return;
            _partnerName = _characterState.TradePartnerName;
            _partnerLevel = _characterState.TradePartnerLevel;
            _partnerGuild = _characterState.TradePartnerGuild;
            Visible = true;
            BringToFront();
            InvalidateStaticSurface();
            SoundController.Instance.PlayBuffer("Sound/iCreateWindow.wav");
        }

        public void Hide()
        {
            Visible = false;
            ClearTradeData();
        }

        public override void Dispose()
        {
            if (ReferenceEquals(_instance, this)) _instance = null;
            base.Dispose();

            if (_characterState != null)
            {
                _characterState.TradeItemsChanged -= OnTradeItemsChanged;
                _characterState.TradeMoneyChanged -= OnTradeMoneyChanged;
                _characterState.TradeButtonStateChanged -= OnTradeButtonStateChanged;
                _characterState = null;
            }

            Client.Main.Graphics.UiRenderTargetPool.Return(_staticSurface);
            _staticSurface = null;
        }

        // ═══════════════════════════════════════════════════════════════
        // UPDATE
        // ═══════════════════════════════════════════════════════════════
        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            EnsureCharacterState();
            _currentGameTime = gameTime;

            if (!Visible) return;

            UpdateTradeLockTimers();

            // ESC: close money input first, otherwise cancel trade
            if (MuGame.Instance.Keyboard.IsKeyDown(Keys.Escape) &&
                MuGame.Instance.PrevKeyboard.IsKeyUp(Keys.Escape))
            {
                if (_isMoneyInputActive)
                {
                    CancelMoneyInput();
                    Scene?.ConsumeKeyboardEscape();
                    return;
                }

                CancelTrade();
                return;
            }

            Point mousePos = MuGame.Instance.UiMouseState.Position;
            bool leftPressed = MuGame.Instance.UiMouseState.LeftButton == ButtonState.Pressed;
            bool leftJustPressed = leftPressed && MuGame.Instance.PrevUiMouseState.LeftButton == ButtonState.Released;
            bool leftJustReleased = !leftPressed && MuGame.Instance.PrevUiMouseState.LeftButton == ButtonState.Pressed;

            UpdateChromeHover(mousePos);
            if (leftJustPressed && !_tradeButtonHovered)
                _confirmChangedOffer = false;

            // Click outside money input commits it before other interactions (e.g. accept/cancel).
            if (_isMoneyInputActive && leftJustPressed && !_moneyInputHovered)
            {
                CommitMoneyInput();
                _isMoneyInputActive = false;
            }

            HandleMoneyInputKeyboard();

            // Handle close button
            if (leftJustPressed && _closeHovered)
            {
                CancelTrade();
                return;
            }

            // Handle trade button
            if (leftJustPressed && _tradeButtonHovered)
            {
                ToggleTradeButton();
                return;
            }

            // Handle window dragging
            if (leftJustPressed && IsMouseOverDragArea(mousePos) && !_isDragging && _draggedItem == null)
            {
                DateTime now = DateTime.Now;
                if ((now - _lastClickTime).TotalMilliseconds < 500)
                {
                    Align = ControlAlign.VerticalCenter | ControlAlign.HorizontalCenter;
                    _lastClickTime = DateTime.MinValue;
                }
                else
                {
                    _isDragging = true;
                    _dragOffset = new Point(mousePos.X - X, mousePos.Y - Y);
                    Align = ControlAlign.None;
                    _lastClickTime = now;
                }
            }
            else if (leftJustReleased && _isDragging)
            {
                _isDragging = false;
            }
            else if (_isDragging && leftPressed)
            {
                X = mousePos.X - _dragOffset.X;
                Y = mousePos.Y - _dragOffset.Y;
            }

            if (!_isDragging)
            {
                UpdateHoverState();
                HandleMouseInput(leftJustPressed, leftJustReleased);
            }
        }

        private bool IsMouseOverDragArea(Point mousePos)
        {
            Rectangle headerScreen = Translate(_headerRect);
            Rectangle closeScreen = Translate(_closeButtonRect);
            return headerScreen.Contains(mousePos) && !closeScreen.Contains(mousePos);
        }

        private void UpdateChromeHover(Point mousePos)
        {
            var closeRect = Translate(_closeButtonRect);
            _closeHovered = closeRect.Contains(mousePos);

            var tradeButtonRect = Translate(_tradeButtonRect);
            _tradeButtonHovered = tradeButtonRect.Contains(mousePos);

            var moneyRect = Translate(_myMoneyInputRect);
            _moneyInputHovered = moneyRect.Contains(mousePos);
        }

        // ═══════════════════════════════════════════════════════════════
        // DRAW
        // ═══════════════════════════════════════════════════════════════
        public override void Draw(GameTime gameTime)
        {
            if (!Visible) return;

            EnsureStaticSurface();

            var gm = GraphicsManager.Instance;
            var spriteBatch = gm?.Sprite;
            if (spriteBatch == null) return;

            SpriteBatchScope? scope = null;
            if (!SpriteBatchScope.BatchIsBegun)
            {
                scope = new SpriteBatchScope(spriteBatch, SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, transform: UiScaler.SpriteTransform);
            }

            try
            {
                if (_staticSurface != null && !_staticSurface.IsDisposed)
                {
                    spriteBatch.Draw(_staticSurface, DisplayRectangle, Color.White * Alpha);
                }

                var pixel = GraphicsManager.Instance.Pixel;

                // Draw grid overlays
                if (_hoveredItem != null)
                {
                    Rectangle gridRect = _hoverIsPartnerGrid ? _partnerGridRect : _myGridRect;
                    ItemGridRenderHelper.DrawGridOverlays(spriteBatch, pixel, DisplayRectangle, gridRect, _hoveredItem, _hoveredSlot,
                                     TRADE_SQUARE_WIDTH, TRADE_SQUARE_HEIGHT, Theme.SlotHover, Theme.Accent, Alpha);
                }

                DrawPartnerItems(spriteBatch);
                DrawMyItems(spriteBatch);

                // Draw pending drop overlay when dragging (internal or from inventory)
                var inventoryDragging = InventoryControl.Instance?._pickedItemRenderer?.Item;
                if ((_draggedItem != null || inventoryDragging != null) && _pendingDropSlot.X >= 0)
                {
                    DrawPendingDropOverlay(spriteBatch, _draggedItem ?? inventoryDragging);
                }

                DrawTradeLockOverlays(spriteBatch);
                DrawTradeButton(spriteBatch);
                DrawCloseButton(spriteBatch);
                DrawDynamicText(spriteBatch);
            }
            finally
            {
                scope?.Dispose();
            }
        }

        public override void DrawAfter(GameTime gameTime)
        {
            if (!Visible || _hoveredItem == null) return;

            var gm = GraphicsManager.Instance;
            var spriteBatch = gm?.Sprite;
            if (spriteBatch == null) return;

            SpriteBatchScope? scope = null;
            if (!SpriteBatchScope.BatchIsBegun)
            {
                scope = new SpriteBatchScope(spriteBatch, SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, transform: UiScaler.SpriteTransform);
            }

            try
            {
                DrawTooltip(spriteBatch);
            }
            finally
            {
                scope?.Dispose();
            }
        }

        protected override void OnScreenSizeChanged()
        {
            base.OnScreenSizeChanged();
            InvalidateStaticSurface();
        }

        // ═══════════════════════════════════════════════════════════════
        // STATIC SURFACE RENDERING
        // ═══════════════════════════════════════════════════════════════
        private void EnsureStaticSurface()
        {
            if (!_staticSurfaceDirty && _staticSurface != null && !_staticSurface.IsDisposed)
                return;

            var gd = GraphicsManager.Instance?.GraphicsDevice;
            if (gd == null) return;

            Client.Main.Graphics.UiRenderTargetPool.Return(_staticSurface);
            _staticSurface = Client.Main.Graphics.UiRenderTargetPool.Rent(gd, WINDOW_WIDTH, WINDOW_HEIGHT);

            var previousTargets = gd.GetRenderTargets();
            gd.SetRenderTarget(_staticSurface);
            gd.Clear(Color.Transparent);

            var spriteBatch = GraphicsManager.Instance.Sprite;
            using (new SpriteBatchScope(spriteBatch, SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp))
            {
                DrawStaticElements(spriteBatch);
            }

            gd.SetRenderTargets(previousTargets);
            _staticSurfaceDirty = false;
        }

        private void InvalidateStaticSurface() => _staticSurfaceDirty = true;

        private void DrawStaticElements(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            var fullRect = new Rectangle(0, 0, WINDOW_WIDTH, WINDOW_HEIGHT);
            DrawWindowBackground(spriteBatch, fullRect);
            DrawModernHeader(spriteBatch);
            DrawPartnerSection(spriteBatch);
            DrawDivider(spriteBatch);
            DrawMySection(spriteBatch);
        }

        // ═══════════════════════════════════════════════════════════════
        // DRAWING PRIMITIVES
        // ═══════════════════════════════════════════════════════════════
        private void DrawWindowBackground(SpriteBatch spriteBatch, Rectangle rect)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            spriteBatch.Draw(pixel, rect, Theme.BorderOuter);

            var innerRect = new Rectangle(rect.X + 2, rect.Y + 2, rect.Width - 4, rect.Height - 4);
            UiDrawHelper.DrawVerticalGradient(spriteBatch, innerRect, Theme.BgDark, Theme.BgDarkest);

            spriteBatch.Draw(pixel, new Rectangle(innerRect.X, innerRect.Y, innerRect.Width, 1), Theme.BorderInner * 0.5f);
            spriteBatch.Draw(pixel, new Rectangle(innerRect.X, innerRect.Y, 1, innerRect.Height), Theme.BorderInner * 0.3f);

            UiDrawHelper.DrawCornerAccents(spriteBatch, rect, Theme.Secondary * 0.5f);
        }

        private void DrawPanel(SpriteBatch spriteBatch, Rectangle rect, Color bgColor, bool withBorder = true)
        {
            UiDrawHelper.DrawPanel(spriteBatch, rect, bgColor,
                withBorder ? Theme.BorderInner * 0.8f : (Color?)null,
                withBorder ? Theme.BorderOuter : (Color?)null,
                withBorder ? Theme.BorderInner * 0.6f : null);
        }

        private void DrawSectionHeader(SpriteBatch spriteBatch, string title, int x, int y, int width)
        {
            if (_font == null) return;

            float scale = 0.32f;
            Vector2 size = _font.MeasureString(title) * scale;
            float textX = x + (width - size.X) / 2;

            spriteBatch.DrawString(_font, title, new Vector2(textX + 1, y + 1), Color.Black * 0.6f,
                                   0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            spriteBatch.DrawString(_font, title, new Vector2(textX, y), Theme.TextGold,
                                   0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private void DrawModernHeader(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            var headerBg = new Rectangle(8, 6, WINDOW_WIDTH - 16, HEADER_HEIGHT - 8);
            DrawPanel(spriteBatch, headerBg, Theme.BgMid);

            spriteBatch.Draw(pixel, new Rectangle(20, 8, WINDOW_WIDTH - 40, 2), Theme.Accent * 0.8f);
            spriteBatch.Draw(pixel, new Rectangle(30, 10, WINDOW_WIDTH - 60, 1), Theme.AccentDim * 0.4f);

            if (_font != null)
            {
                string title = "TRADE";
                float scale = 0.50f;
                Vector2 size = _font.MeasureString(title) * scale;
                Vector2 pos = new((WINDOW_WIDTH - size.X) / 2, (HEADER_HEIGHT - size.Y) / 2 + 2);

                spriteBatch.Draw(pixel, new Rectangle((int)pos.X - 20, (int)pos.Y - 4, (int)size.X + 40, (int)size.Y + 8),
                                Theme.AccentGlow * 0.3f);

                spriteBatch.DrawString(_font, title, pos + new Vector2(2, 2), Color.Black * 0.5f,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, title, pos, Theme.TextWhite,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }

            int sepY = HEADER_HEIGHT - 2;
            UiDrawHelper.DrawHorizontalGradient(spriteBatch, new Rectangle(20, sepY, (WINDOW_WIDTH - 40) / 2, 1),
                                  Color.Transparent, Theme.BorderInner);
            UiDrawHelper.DrawHorizontalGradient(spriteBatch, new Rectangle(WINDOW_WIDTH / 2, sepY, (WINDOW_WIDTH - 40) / 2, 1),
                                  Theme.BorderInner, Color.Transparent);
        }

        private void DrawPartnerSection(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            // Partner info panel (name will be drawn dynamically)
            DrawPanel(spriteBatch, _partnerInfoRect, Theme.BgMid);

            // Partner grid frame
            DrawPanel(spriteBatch, _partnerGridFrameRect, Theme.BgMid);
            spriteBatch.Draw(pixel, _partnerGridRect, Theme.SlotBg);

            // Grid lines
            DrawGridLines(spriteBatch, _partnerGridRect);

            // Money label
            if (_font != null)
            {
                string label = "Zen:";
                float scale = 0.35f;
                Vector2 size = _font.MeasureString(label) * scale;
                Vector2 pos = new(_partnerMoneyRect.X - size.X - 8, _partnerMoneyRect.Y + (_partnerMoneyRect.Height - size.Y) / 2);
                spriteBatch.DrawString(_font, label, pos, Theme.TextGold, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
        }

        private void DrawDivider(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            int sepY = _dividerRect.Y + 2;
            UiDrawHelper.DrawHorizontalGradient(spriteBatch, new Rectangle(30, sepY, (WINDOW_WIDTH - 60) / 2, 1),
                                  Color.Transparent, Theme.BorderInner);
            UiDrawHelper.DrawHorizontalGradient(spriteBatch, new Rectangle(WINDOW_WIDTH / 2, sepY, (WINDOW_WIDTH - 60) / 2, 1),
                                  Theme.BorderInner, Color.Transparent);

            // Warning text
            if (_font != null)
            {
                string warning = "[!] CHECK ITEMS BEFORE ACCEPTING";
                float scale = 0.32f;
                Vector2 size = _font.MeasureString(warning) * scale;
                Vector2 pos = new((WINDOW_WIDTH - size.X) / 2, _dividerRect.Y + 12);
                spriteBatch.DrawString(_font, warning, pos + Vector2.One, Color.Black * 0.6f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, warning, pos, Theme.Warning, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
        }

        private void DrawMySection(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            // My info panel (name will be drawn dynamically)
            DrawPanel(spriteBatch, _myInfoRect, Theme.BgMid);

            // My grid frame
            DrawPanel(spriteBatch, _myGridFrameRect, Theme.BgMid);
            spriteBatch.Draw(pixel, _myGridRect, Theme.SlotBg);

            // Grid lines
            DrawGridLines(spriteBatch, _myGridRect);

            // Money input background
            DrawPanel(spriteBatch, _myMoneyInputRect, Theme.SlotBg);

            // Money label
            if (_font != null)
            {
                string label = "Zen:";
                float scale = 0.35f;
                Vector2 size = _font.MeasureString(label) * scale;
                Vector2 pos = new(_myMoneyInputRect.X - size.X - 8, _myMoneyInputRect.Y + (_myMoneyInputRect.Height - size.Y) / 2);
                spriteBatch.DrawString(_font, label, pos, Theme.TextGold, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
        }

        private void DrawGridLines(SpriteBatch spriteBatch, Rectangle gridRect)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            spriteBatch.Draw(pixel, new Rectangle(gridRect.X, gridRect.Y, gridRect.Width, 2), Color.Black * 0.4f);
            spriteBatch.Draw(pixel, new Rectangle(gridRect.X, gridRect.Y, 2, gridRect.Height), Color.Black * 0.3f);

            Color gridLine = new(40, 48, 60, 100);
            Color gridLineMajor = new(55, 65, 80, 120);

            for (int x = 1; x < TRADE_COLUMNS; x++)
            {
                int lineX = gridRect.X + x * TRADE_SQUARE_WIDTH;
                bool isMajor = x == TRADE_COLUMNS / 2;
                spriteBatch.Draw(pixel, new Rectangle(lineX, gridRect.Y, 1, gridRect.Height), isMajor ? gridLineMajor : gridLine);
            }

            for (int y = 1; y < TRADE_ROWS; y++)
            {
                int lineY = gridRect.Y + y * TRADE_SQUARE_HEIGHT;
                spriteBatch.Draw(pixel, new Rectangle(gridRect.X, lineY, gridRect.Width, 1), gridLine);
            }

            spriteBatch.Draw(pixel, new Rectangle(gridRect.X, gridRect.Bottom - 1, gridRect.Width, 1), Theme.BorderHighlight * 0.2f);
            spriteBatch.Draw(pixel, new Rectangle(gridRect.Right - 1, gridRect.Y, 1, gridRect.Height), Theme.BorderHighlight * 0.15f);
        }

        private void DrawCloseButton(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            var rect = Translate(_closeButtonRect);
            Color btnColor = _closeHovered ? Theme.Accent : Theme.TextGray;

            // Draw X symbol
            int cx = rect.X + rect.Width / 2;
            int cy = rect.Y + rect.Height / 2;
            int halfSize = 6;
            int thickness = 2;

            for (int i = -halfSize; i <= halfSize; i++)
            {
                spriteBatch.Draw(pixel, new Rectangle(cx + i - thickness / 2, cy + i - thickness / 2, thickness, thickness), btnColor);
                spriteBatch.Draw(pixel, new Rectangle(cx + i - thickness / 2, cy - i - thickness / 2, thickness, thickness), btnColor);
            }
        }

        private void DrawTradeButton(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null || _font == null) return;

            var rect = Translate(_tradeButtonRect);

            // Determine button color based on state
            Color bgColor = _myButtonState switch
            {
                TradeButtonStateChanged.TradeButtonState.Red => Theme.Danger,
                TradeButtonStateChanged.TradeButtonState.Checked => Theme.Success,
                _ => _confirmChangedOffer ? Theme.Danger : Theme.BgMid
            };

            Color borderColor = _myButtonState switch
            {
                TradeButtonStateChanged.TradeButtonState.Red => Theme.Danger,
                TradeButtonStateChanged.TradeButtonState.Checked => Theme.Success,
                _ => _tradeButtonHovered ? Theme.Accent : Theme.BorderInner
            };

            // Background
            spriteBatch.Draw(pixel, rect, bgColor);

            // Border
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, 2), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 2, rect.Width, 2), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, 2, rect.Height), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(rect.Right - 2, rect.Y, 2, rect.Height), borderColor);

            // Text
            string text = _myButtonState switch
            {
                TradeButtonStateChanged.TradeButtonState.Red =>
                    $"CHANGED ({Math.Max(1, GetRemainingSeconds(_myLockEndTime))}s)",
                TradeButtonStateChanged.TradeButtonState.Checked => "ACCEPTED",
                _ when _confirmChangedOffer => "CONFIRM CHANGED OFFER",
                _ when _changedOffers.Count > 0 => "REVIEW CHANGED ITEMS",
                _ => "TRADE",
            };
            float scale = 0.45f;
            Vector2 size = _font.MeasureString(text) * scale;
            Vector2 pos = new(rect.X + (rect.Width - size.X) / 2, rect.Y + (rect.Height - size.Y) / 2);

            spriteBatch.DrawString(_font, text, pos + Vector2.One, Color.Black * 0.6f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            spriteBatch.DrawString(_font, text, pos, Theme.TextWhite, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private void DrawDynamicText(SpriteBatch spriteBatch)
        {
            if (_font == null) return;

            var pixel = GraphicsManager.Instance.Pixel;

            // Partner name with level-based color
            if (!string.IsNullOrEmpty(_partnerName))
            {
                Color nameColor = GetLevelColor(_partnerLevel);
                string partnerText = $"{_partnerName} [{_partnerGuild}] Lv.{_partnerLevel}";
                if (string.IsNullOrEmpty(_partnerGuild))
                {
                    partnerText = $"{_partnerName} Lv.{_partnerLevel}";
                }

                float scale = 0.35f;
                Vector2 size = _font.MeasureString(partnerText) * scale;
                Vector2 pos = new(
                    DisplayRectangle.X + _partnerInfoRect.X + (_partnerInfoRect.Width - size.X) / 2,
                    DisplayRectangle.Y + _partnerInfoRect.Y + (_partnerInfoRect.Height - size.Y) / 2);

                spriteBatch.DrawString(_font, partnerText, pos + Vector2.One, Color.Black * 0.6f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, partnerText, pos, nameColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }

            if (IsPartnerTradeLocked)
            {
                const string status = "PARTNER ACCEPTED";

                float scale = 0.30f;
                Vector2 size = _font.MeasureString(status) * scale;
                Vector2 pos = new(
                    DisplayRectangle.X + _partnerInfoRect.Right - size.X - 8,
                    DisplayRectangle.Y + _partnerInfoRect.Y + 2);

                spriteBatch.DrawString(_font, status, pos + Vector2.One, Color.Black * 0.6f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, status, pos, Theme.Success, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }

            // Partner money
            {
                string moneyText = OrnateItemUi.FormatZen(_partnerMoney);
                float scale = 0.35f;
                Vector2 pos = new(
                    DisplayRectangle.X + _partnerMoneyRect.X + 8,
                    DisplayRectangle.Y + _partnerMoneyRect.Y + (_partnerMoneyRect.Height - _font.MeasureString(moneyText).Y * scale) / 2);
                spriteBatch.DrawString(_font, moneyText, pos, Theme.TextGold * Alpha, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }

            // My name
            if (_characterState != null)
            {
                string myText = $"YOU: {_characterState.Name}";
                float scale = 0.32f;
                Vector2 size = _font.MeasureString(myText) * scale;
                Vector2 pos = new(
                    DisplayRectangle.X + _myInfoRect.X + (_myInfoRect.Width - size.X) / 2,
                    DisplayRectangle.Y + _myInfoRect.Y + (_myInfoRect.Height - size.Y) / 2);

                spriteBatch.DrawString(_font, myText, pos + Vector2.One, Color.Black * 0.6f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, myText, pos, Theme.TextWhite, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }

            // My money
            {
                string moneyText = _isMoneyInputActive
                    ? (_moneyInputText.Length == 0 ? "0" : _moneyInputText) + (_moneyInputShowCursor ? "|" : string.Empty)
                    : OrnateItemUi.FormatZen(_myMoney);
                float scale = 0.35f;

                var screenRect = Translate(_myMoneyInputRect);
                if (_isMoneyInputActive && pixel != null)
                {
                    var borderColor = Theme.AccentBright * 0.9f;
                    spriteBatch.Draw(pixel, new Rectangle(screenRect.X, screenRect.Y, screenRect.Width, 2), borderColor);
                    spriteBatch.Draw(pixel, new Rectangle(screenRect.X, screenRect.Bottom - 2, screenRect.Width, 2), borderColor);
                    spriteBatch.Draw(pixel, new Rectangle(screenRect.X, screenRect.Y, 2, screenRect.Height), borderColor);
                    spriteBatch.Draw(pixel, new Rectangle(screenRect.Right - 2, screenRect.Y, 2, screenRect.Height), borderColor);
                }

                Vector2 pos = new(
                    screenRect.X + 8,
                    screenRect.Y + (screenRect.Height - _font.MeasureString(moneyText).Y * scale) / 2);
                spriteBatch.DrawString(_font, moneyText, pos, Theme.TextGold * Alpha, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
        }

        private Color GetLevelColor(ushort level)
        {
            if (level >= 200) return Theme.LevelWhite;
            if (level >= 100) return Theme.LevelGreen;
            if (level >= 50) return Theme.LevelOrange;
            return Theme.LevelRed;
        }

        private void DrawPartnerItems(SpriteBatch spriteBatch)
        {
            var font = _font ?? GraphicsManager.Instance.Font;
            Point gridOrigin = new(DisplayRectangle.X + _partnerGridRect.X, DisplayRectangle.Y + _partnerGridRect.Y);
            var pixel = GraphicsManager.Instance.Pixel;

            foreach (var item in _partnerItems)
            {
                var rect = new Rectangle(
                    gridOrigin.X + item.GridPosition.X * TRADE_SQUARE_WIDTH,
                    gridOrigin.Y + item.GridPosition.Y * TRADE_SQUARE_HEIGHT,
                    item.Definition.Width * TRADE_SQUARE_WIDTH,
                    item.Definition.Height * TRADE_SQUARE_HEIGHT);

                bool isHovered = item == _hoveredItem && _hoverIsPartnerGrid;
                Texture2D texture = ResolveItemTexture(item, rect.Width, rect.Height, isHovered);

                // Glow
                Color glowColor = ItemUiHelper.GetItemGlowColor(item, GlowPalette);
                if (glowColor.A > 0 || isHovered)
                {
                    Color finalGlow = isHovered ? Color.Lerp(glowColor, Theme.Accent, 0.4f) : glowColor;
                    finalGlow.A = (byte)Math.Min(255, finalGlow.A + (isHovered ? 40 : 0));
                    ItemUiHelper.DrawItemGlow(spriteBatch, pixel, rect, finalGlow);
                }

                // Cell background
                if (pixel != null)
                {
                    var bgRect = new Rectangle(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
                    spriteBatch.Draw(pixel, bgRect, isHovered ? Theme.SlotHover : Theme.SlotBg);
                }

                if (texture != null)
                {
                    spriteBatch.Draw(texture, rect, Color.White * Alpha);
                }
                else if (pixel != null)
                {
                    ItemGridRenderHelper.DrawItemPlaceholder(spriteBatch, pixel, font, rect, item, Theme.BgLight, Theme.TextGray * 0.8f);
                }

                if (font != null && item.Definition.BaseDurability == 0 && item.Definition.MagicDurability == 0 && item.Durability > 1)
                {
                    ItemGridRenderHelper.DrawItemStackCount(spriteBatch, font, rect, item.Durability, Theme.TextGold, Alpha);
                }

                if (font != null && item.Details.Level > 0)
                {
                    ItemGridRenderHelper.DrawItemLevelBadge(spriteBatch, pixel, font, rect, item.Details.Level,
                                       lvl => lvl >= 9 ? Theme.Danger :
                                              lvl >= 7 ? Theme.Accent :
                                              lvl >= 4 ? Theme.AccentDim :
                                              Theme.TextGray,
                                       new Color(0, 0, 0, 180));
                }
                if (_changedOffers.Contains(item))
                    UiDrawHelper.DrawBorder(spriteBatch, rect, Theme.Danger, 3);
            }
        }

        private void DrawMyItems(SpriteBatch spriteBatch)
        {
            var font = _font ?? GraphicsManager.Instance.Font;
            Point gridOrigin = new(DisplayRectangle.X + _myGridRect.X, DisplayRectangle.Y + _myGridRect.Y);
            var pixel = GraphicsManager.Instance.Pixel;

            foreach (var item in _myItems)
            {
                if (item == _draggedItem) continue; // Don't draw dragged item

                var rect = new Rectangle(
                    gridOrigin.X + item.GridPosition.X * TRADE_SQUARE_WIDTH,
                    gridOrigin.Y + item.GridPosition.Y * TRADE_SQUARE_HEIGHT,
                    item.Definition.Width * TRADE_SQUARE_WIDTH,
                    item.Definition.Height * TRADE_SQUARE_HEIGHT);

                bool isHovered = item == _hoveredItem && !_hoverIsPartnerGrid;
                Texture2D texture = ResolveItemTexture(item, rect.Width, rect.Height, isHovered);

                // Glow
                Color glowColor = ItemUiHelper.GetItemGlowColor(item, GlowPalette);
                if (glowColor.A > 0 || isHovered)
                {
                    Color finalGlow = isHovered ? Color.Lerp(glowColor, Theme.Accent, 0.4f) : glowColor;
                    finalGlow.A = (byte)Math.Min(255, finalGlow.A + (isHovered ? 40 : 0));
                    ItemUiHelper.DrawItemGlow(spriteBatch, pixel, rect, finalGlow);
                }

                // Cell background
                if (pixel != null)
                {
                    var bgRect = new Rectangle(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
                    spriteBatch.Draw(pixel, bgRect, isHovered ? Theme.SlotHover : Theme.SlotBg);
                }

                if (texture != null)
                {
                    spriteBatch.Draw(texture, rect, Color.White * Alpha);
                }
                else if (pixel != null)
                {
                    ItemGridRenderHelper.DrawItemPlaceholder(spriteBatch, pixel, font, rect, item, Theme.BgLight, Theme.TextGray * 0.8f);
                }

                if (font != null && item.Definition.BaseDurability == 0 && item.Definition.MagicDurability == 0 && item.Durability > 1)
                {
                    ItemGridRenderHelper.DrawItemStackCount(spriteBatch, font, rect, item.Durability, Theme.TextGold, Alpha);
                }

                if (font != null && item.Details.Level > 0)
                {
                    ItemGridRenderHelper.DrawItemLevelBadge(spriteBatch, pixel, font, rect, item.Details.Level,
                                       lvl => lvl >= 9 ? Theme.Danger :
                                              lvl >= 7 ? Theme.Accent :
                                              lvl >= 4 ? Theme.AccentDim :
                                              Theme.TextGray,
                                       new Color(0, 0, 0, 180));
                }
            }
        }

        private void DrawTooltip(SpriteBatch spriteBatch)
        {
            if (_hoveredItem == null || _font == null) return;

            var lines = ItemUiHelper.BuildTooltipLines(_hoveredItem);
            const float scale = 0.44f;
            const int lineSpacing = 4;
            const int paddingX = 14;
            const int paddingY = 12;

            int maxWidth = 0;
            int totalHeight = 0;
            foreach (var (text, _) in lines)
            {
                Vector2 sz = _font.MeasureString(text) * scale;
                maxWidth = Math.Max(maxWidth, (int)MathF.Ceiling(sz.X));
                totalHeight += (int)MathF.Ceiling(sz.Y) + lineSpacing;
            }
            totalHeight += 6;

            int tooltipWidth = maxWidth + paddingX * 2;
            int tooltipHeight = totalHeight + paddingY * 2;

            Point mouse = MuGame.Instance.UiMouseState.Position;
            Rectangle tooltipRect = new(mouse.X + 16, mouse.Y + 16, tooltipWidth, tooltipHeight);
            Rectangle screenBounds = new(0, 0, UiScaler.VirtualSize.X, UiScaler.VirtualSize.Y);

            tooltipRect.X = Math.Clamp(tooltipRect.X, 10, screenBounds.Right - tooltipRect.Width - 10);
            tooltipRect.Y = Math.Clamp(tooltipRect.Y, 10, screenBounds.Bottom - tooltipRect.Height - 10);

            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            var shadowRect = new Rectangle(tooltipRect.X + 4, tooltipRect.Y + 4, tooltipRect.Width, tooltipRect.Height);
            spriteBatch.Draw(pixel, shadowRect, Color.Black * 0.5f);

            UiDrawHelper.DrawVerticalGradient(spriteBatch, tooltipRect, new Color(20, 24, 32, 252), new Color(12, 14, 18, 254));

            bool isExcellent = _hoveredItem.Details.IsExcellent;
            bool isAncient = _hoveredItem.Details.IsAncient;
            bool isHighLevel = _hoveredItem.Details.Level >= 7;

            Color borderColor = isExcellent ? Theme.GlowExcellent :
                                isAncient ? Theme.GlowAncient :
                                isHighLevel ? Theme.Accent :
                                Theme.TextWhite;

            const int borderThickness = 2;
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X, tooltipRect.Y, tooltipRect.Width, borderThickness), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X, tooltipRect.Bottom - borderThickness, tooltipRect.Width, borderThickness), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X, tooltipRect.Y, borderThickness, tooltipRect.Height), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.Right - borderThickness, tooltipRect.Y, borderThickness, tooltipRect.Height), borderColor);

            int textY = tooltipRect.Y + paddingY;
            bool firstLine = true;
            for (int row = 0; row < lines.Count; row++)
            {
                var (text, color) = lines[row];
                Vector2 textSize = _font.MeasureString(text) * scale;
                int textX = tooltipRect.X + (tooltipRect.Width - (int)textSize.X) / 2;

                spriteBatch.DrawString(_font, text, new Vector2(textX + 1, textY + 1), Color.Black * 0.7f,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                Color lineColor = color;
                ItemUiHelper.DrawTooltipRow(spriteBatch, _font, lines, row, text, new Vector2(textX, textY), lineColor, scale,
                    new Rectangle(tooltipRect.X + 4, textY, tooltipRect.Width - 8, (int)MathF.Ceiling(textSize.Y)));

                textY += (int)textSize.Y + lineSpacing;

                if (firstLine)
                {
                    textY += 2;
                    spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X + 8, textY, tooltipRect.Width - 16, 1), borderColor * 0.3f);
                    textY += 4;
                    firstLine = false;
                }
            }
        }

        private void DrawPendingDropOverlay(SpriteBatch spriteBatch, InventoryItem itemBeingDragged)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null || itemBeingDragged == null) return;

            Point gridOrigin = new(DisplayRectangle.X + _myGridRect.X, DisplayRectangle.Y + _myGridRect.Y);

            bool canPlace = CanPlaceAt(_myGrid, _pendingDropSlot, itemBeingDragged);
            Color highlightColor = canPlace ? Theme.Success * 0.4f : Theme.Danger * 0.4f;

            for (int y = 0; y < itemBeingDragged.Definition.Height; y++)
            {
                for (int x = 0; x < itemBeingDragged.Definition.Width; x++)
                {
                    int sx = _pendingDropSlot.X + x;
                    int sy = _pendingDropSlot.Y + y;

                    if (sx >= 0 && sx < TRADE_COLUMNS && sy >= 0 && sy < TRADE_ROWS)
                    {
                        var rect = new Rectangle(
                            gridOrigin.X + sx * TRADE_SQUARE_WIDTH,
                            gridOrigin.Y + sy * TRADE_SQUARE_HEIGHT,
                            TRADE_SQUARE_WIDTH, TRADE_SQUARE_HEIGHT);
                        spriteBatch.Draw(pixel, rect, highlightColor);
                    }
                }
            }
        }

        private void DrawTradeLockOverlays(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null || _font == null) return;

            if (IsMyTradeLocked)
            {
                int remaining = _myButtonState == TradeButtonStateChanged.TradeButtonState.Red
                    ? GetRemainingSeconds(_myLockEndTime)
                    : 0;

                DrawLockOverlay(spriteBatch, _myGridRect, true, _myButtonState, remaining);
            }

            if (IsPartnerTradeLocked)
            {
                int remaining = _partnerButtonState == TradeButtonStateChanged.TradeButtonState.Red
                    ? GetRemainingSeconds(_partnerLockEndTime)
                    : 0;

                DrawLockOverlay(spriteBatch, _partnerGridRect, false, _partnerButtonState, remaining);
            }
        }

        private void DrawLockOverlay(SpriteBatch spriteBatch, Rectangle localRect, bool isMine, TradeButtonStateChanged.TradeButtonState state, int remainingSeconds)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null || _font == null) return;

            var rect = Translate(localRect);
            Color overlayColor = state == TradeButtonStateChanged.TradeButtonState.Red
                ? Theme.Danger * 0.35f
                : Theme.Success * 0.22f;

            spriteBatch.Draw(pixel, rect, overlayColor);

            string label = isMine ? "YOUR OFFER LOCKED" : "PARTNER READY";
            if (state == TradeButtonStateChanged.TradeButtonState.Red)
            {
                label = isMine ? "LOCKING" : "PARTNER LOCKING";
            }

            if (remainingSeconds > 0)
            {
                label += $" ({remainingSeconds}s)";
            }

            float scale = 0.35f;
            Vector2 size = _font.MeasureString(label) * scale;
            var pos = new Vector2(
                rect.X + (rect.Width - size.X) / 2f,
                rect.Y + (rect.Height - size.Y) / 2f);

            spriteBatch.DrawString(_font, label, pos + Vector2.One, Color.Black * 0.6f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            Color labelColor = state == TradeButtonStateChanged.TradeButtonState.Red ? Theme.TextWhite : Theme.Success;
            spriteBatch.DrawString(_font, label, pos, labelColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        // ═══════════════════════════════════════════════════════════════
        // INPUT HANDLING
        // ═══════════════════════════════════════════════════════════════
        private void UpdateHoverState()
        {
            var mousePos = MuGame.Instance.UiMouseState.Position;

            // Check if dragging from inventory
            var inventoryItem = InventoryControl.Instance?._pickedItemRenderer?.Item;

            // If dragging (either internal or from inventory), show pending drop slot
            InventoryItem draggedItemToCheck = IsMyTradeLocked ? null : _draggedItem ?? inventoryItem;

            if (draggedItemToCheck != null)
            {
                var myGridScreen = Translate(_myGridRect);
                if (myGridScreen.Contains(mousePos))
                {
                    var dropSlot = ItemGridRenderHelper.GetSlotAtScreenPosition(DisplayRectangle, _myGridRect, TRADE_COLUMNS, TRADE_ROWS, TRADE_SQUARE_WIDTH, TRADE_SQUARE_HEIGHT, mousePos);
                    _pendingDropSlot = (dropSlot.X >= 0 && CanPlaceAt(_myGrid, dropSlot, draggedItemToCheck)) ? dropSlot : new Point(-1, -1);
                    _hoveredItem = null;
                    _hoveredSlot = dropSlot;
                    _hoverIsPartnerGrid = false;
                }
                else
                {
                    _pendingDropSlot = new Point(-1, -1);
                    _hoveredItem = null;
                    _hoveredSlot = new Point(-1, -1);
                    _hoverIsPartnerGrid = false;
                }
                return;
            }
            else
            {
                _pendingDropSlot = new Point(-1, -1);
            }

            // Check partner grid
            var partnerGridScreen = Translate(_partnerGridRect);
            if (partnerGridScreen.Contains(mousePos))
            {
                _hoveredSlot = ItemGridRenderHelper.GetSlotAtScreenPosition(DisplayRectangle, _partnerGridRect, TRADE_COLUMNS, TRADE_ROWS, TRADE_SQUARE_WIDTH, TRADE_SQUARE_HEIGHT, mousePos);
                _hoveredItem = GetItemAt(mousePos, _partnerItems, _partnerGridRect);
                _hoverIsPartnerGrid = true;
                return;
            }

            // Check my grid
            var myGridScreenRect = Translate(_myGridRect);
            if (myGridScreenRect.Contains(mousePos))
            {
                _hoveredSlot = ItemGridRenderHelper.GetSlotAtScreenPosition(DisplayRectangle, _myGridRect, TRADE_COLUMNS, TRADE_ROWS, TRADE_SQUARE_WIDTH, TRADE_SQUARE_HEIGHT, mousePos);
                _hoveredItem = GetItemAt(mousePos, _myItems, _myGridRect);
                _hoverIsPartnerGrid = false;
                return;
            }

            _hoveredItem = null;
            _hoveredSlot = new Point(-1, -1);
            _hoverIsPartnerGrid = false;
        }

        private void HandleMouseInput(bool leftJustPressed, bool leftJustReleased)
        {
            if (IsMyTradeLocked)
            {
                CancelDragIfLocked();
                return;
            }

            if (!leftJustPressed) return;

            var mousePos = MuGame.Instance.UiMouseState.Position;

            // Money input focus
            if (_moneyInputHovered && _draggedItem == null)
            {
                BeginMoneyInput();
                Scene?.SetMouseInputConsumed();
                return;
            }

            // If we're already dragging an item, try to drop it (click-click behavior)
            if (_draggedItem != null)
            {
                AttemptDrop(mousePos);
                Scene?.SetMouseInputConsumed();
                return;
            }

            // Otherwise, try to pick up an item from my grid (partner grid is read-only)
            var myGridScreen = Translate(_myGridRect);
            if (myGridScreen.Contains(mousePos) && _hoveredItem != null && !_hoverIsPartnerGrid)
            {
                BeginDrag(_hoveredItem);
                Scene?.SetMouseInputConsumed();
                return;
            }
        }

        private void BeginDrag(InventoryItem item)
        {
            if (_characterState?.IsTradeActive != true || _characterState.IsStorageMovePending || IsMyTradeLocked) return;
            _draggedItem = item;
            _draggedOriginalSlot = item.GridPosition;
            RemoveItemFromGrid(_myGrid, item);
            _hoveredItem = null;
            _pendingDropSlot = new Point(-1, -1);
        }

        private void AttemptDrop(Point mousePos)
        {
            if (_draggedItem == null) return;

            byte from = (byte)(_draggedOriginalSlot.Y * TRADE_COLUMNS + _draggedOriginalSlot.X);
            var inventory = InventoryControl.Instance;
            if (Translate(_myGridRect).Contains(mousePos))
            {
                var dropSlot = GetSlotAtScreenPosition(mousePos);
                if (dropSlot.X >= 0 && dropSlot != _draggedOriginalSlot && CanPlaceAt(dropSlot, _draggedItem))
                    TryMoveTradeItem(_draggedItem, ItemStorageKind.Trade, from, ItemStorageKind.Trade,
                        (byte)(dropSlot.Y * TRADE_COLUMNS + dropSlot.X));
            }
            else if (inventory != null && inventory.Visible && inventory.DisplayRectangle.Contains(mousePos))
            {
                Point invSlot = inventory.GetSlotAtScreenPositionPublic(mousePos);
                if (invSlot.X >= 0 && inventory.CanPlaceAt(invSlot, _draggedItem))
                    TryMoveTradeItem(_draggedItem, ItemStorageKind.Trade, from, ItemStorageKind.Inventory,
                        (byte)(InventoryControl.InventorySlotOffsetConstant + invSlot.Y * InventoryControl.Columns + invSlot.X));
            }

            // The partner and our character state must see the same offer until the acknowledgement.
            CancelDragIfLocked();
        }

        private void ReturnDraggedItem()
        {
            if (_draggedItem != null && _draggedOriginalSlot.X >= 0)
            {
                PlaceItemOnGrid(_myGrid, _draggedItem, _draggedOriginalSlot);
            }
        }

        private void CancelDragIfLocked()
        {
            if (_draggedItem == null) return;

            ReturnDraggedItem();
            _draggedItem = null;
            _draggedOriginalSlot = new Point(-1, -1);
            _pendingDropSlot = new Point(-1, -1);
        }

        // ═══════════════════════════════════════════════════════════════
        // STATE MANAGEMENT
        // ═══════════════════════════════════════════════════════════════
        private void EnsureCharacterState()
        {
            if (_characterState != null) return;

            _characterState = _networkManager?.GetCharacterState();
            if (_characterState != null)
            {
                _characterState.TradeItemsChanged += OnTradeItemsChanged;
                _characterState.TradeMoneyChanged += OnTradeMoneyChanged;
                _characterState.TradeButtonStateChanged += OnTradeButtonStateChanged;
            }
        }

        private void ApplyMyButtonState(TradeButtonStateChanged.TradeButtonState state, bool syncCharacterState = false)
        {
            _myButtonState = state;

            if (state == TradeButtonStateChanged.TradeButtonState.Red)
            {
                _myLockEndTime = DateTime.UtcNow.AddSeconds(TRADE_RED_SECONDS);
            }
            else
            {
                _myLockEndTime = DateTime.MinValue;
            }

            if (syncCharacterState)
            {
                _characterState?.SetMyTradeButtonState(state);
            }

            if (IsMyTradeLocked)
            {
                CancelDragIfLocked();
            }
        }

        private void ApplyPartnerButtonState(TradeButtonStateChanged.TradeButtonState state)
        {
            _partnerButtonState = state;

            if (state == TradeButtonStateChanged.TradeButtonState.Red)
            {
                _partnerLockEndTime = DateTime.UtcNow.AddSeconds(TRADE_RED_SECONDS);
            }
            else
            {
                _partnerLockEndTime = DateTime.MinValue;
            }
        }

        // TradeHandler already handles opening the windows and displaying the result.
        private void OnTradeItemsChanged()
        {
            if (_characterState == null) return;

            MuGame.ScheduleOnMainThread(() =>
            {
                RefreshTradeItems();
            });
        }

        private void OnTradeMoneyChanged()
        {
            if (_characterState == null) return;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (_characterState?.IsTradeActive != true) return;
                _partnerMoney = _characterState.TradePartnerMoney;
                _myMoney = _characterState.MyTradeMoney;
                _confirmChangedOffer = false;
            });
        }

        private void OnTradeButtonStateChanged()
        {
            if (_characterState == null) return;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (_characterState?.IsTradeActive != true) return;
                ApplyMyButtonState(_characterState.MyTradeButtonState);
                ApplyPartnerButtonState(_characterState.PartnerTradeButtonState);
            });
        }

        private void UpdateTradeLockTimers()
        {
            var now = DateTime.UtcNow;

            if (_myButtonState == TradeButtonStateChanged.TradeButtonState.Red &&
                _myLockEndTime != DateTime.MinValue &&
                now >= _myLockEndTime)
            {
                // "Red" is a temporary warning state; it always returns to Unchecked.
                ApplyMyButtonState(TradeButtonStateChanged.TradeButtonState.Unchecked, true);
            }

            if (_partnerButtonState == TradeButtonStateChanged.TradeButtonState.Red &&
                _partnerLockEndTime != DateTime.MinValue &&
                now >= _partnerLockEndTime)
            {
                _partnerLockEndTime = DateTime.MinValue;
                _partnerButtonState = TradeButtonStateChanged.TradeButtonState.Unchecked;
                _characterState?.SetPartnerTradeButtonState(TradeButtonStateChanged.TradeButtonState.Unchecked);
            }
        }

        private void RefreshTradeItems()
        {
            if (_characterState?.IsTradeActive != true) return;

            // Refresh partner items
            _partnerItems.Clear();
            ClearGrid(_partnerGrid);
            var partnerItems = _characterState.GetPartnerTradeItems();
            foreach (var kv in partnerItems)
            {
                byte slot = kv.Key;
                byte[] data = kv.Value;

                int gridX = slot % TRADE_COLUMNS;
                int gridY = slot / TRADE_COLUMNS;

                var def = ItemDatabase.GetItemDefinition(data)
                    ?? new ItemDefinition(0, ItemDatabase.GetItemName(data) ?? "Unknown Item", 1, 1, "Interface/newui_item_box.tga");

                var item = new InventoryItem(def, new Point(gridX, gridY), data);
                if (data.Length > 2)
                {
                    item.Durability = ItemDatabase.GetItemDurability(data);
                }

                _partnerItems.Add(item);
                PlaceItemOnGrid(_partnerGrid, item, item.GridPosition);
            }

            ComparePartnerOffer();

            // Refresh my items
            _myItems.Clear();
            var myItems = _characterState.GetMyTradeItems();
            if (_draggedItem != null &&
                (!myItems.TryGetValue((byte)(_draggedOriginalSlot.Y * TRADE_COLUMNS + _draggedOriginalSlot.X), out var dragged) ||
                 !ReferenceEquals(dragged, _draggedItem.RawData)))
                CancelDragIfLocked();
            ClearGrid(_myGrid);
            foreach (var kv in myItems)
            {
                byte slot = kv.Key;
                byte[] data = kv.Value;

                if (_draggedItem != null && ReferenceEquals(data, _draggedItem.RawData))
                {
                    _myItems.Add(_draggedItem);
                    continue;
                }

                int gridX = slot % TRADE_COLUMNS;
                int gridY = slot / TRADE_COLUMNS;

                var def = ItemDatabase.GetItemDefinition(data)
                    ?? new ItemDefinition(0, ItemDatabase.GetItemName(data) ?? "Unknown Item", 1, 1, "Interface/newui_item_box.tga");

                var item = new InventoryItem(def, new Point(gridX, gridY), data);
                if (data.Length > 2)
                {
                    item.Durability = ItemDatabase.GetItemDurability(data);
                }

                _myItems.Add(item);
                PlaceItemOnGrid(_myGrid, item, item.GridPosition);
            }
        }

        // Match unchanged duplicates first, independently of slot order. Remember offers
        // across removal/re-add so a replacement in another slot still triggers review.
        private void ComparePartnerOffer()
        {
            _confirmChangedOffer = false;
            _changedOffers.Clear();
            var unmatched = new List<InventoryItem>(_rememberedOffers);
            var replacements = new List<InventoryItem>();
            foreach (var item in _partnerItems)
            {
                int match = unmatched.FindIndex(old => old.RawData.AsSpan().SequenceEqual(item.RawData));
                if (match >= 0)
                    unmatched.RemoveAt(match);
                else
                    replacements.Add(item);
            }

            foreach (var item in replacements)
            {
                var previous = unmatched.Find(old => SameItemType(old, item));
                if (previous != null)
                {
                    unmatched.Remove(previous);
                    if (!IsSimpleUpgrade(previous, item))
                    {
                        _changedOffers.Add(item);
                        continue;
                    }
                    _rememberedOffers.Remove(previous);
                }
                _rememberedOffers.Add(item);
            }
        }

        private static bool SameItemType(InventoryItem a, InventoryItem b) =>
            ItemDatabase.TryGetItemGroupAndNumber(a.RawData, out var group, out var number) &&
            ItemDatabase.TryGetItemGroupAndNumber(b.RawData, out var otherGroup, out var otherNumber) &&
            group == otherGroup && number == otherNumber;

        private static bool IsSimpleUpgrade(InventoryItem old, InventoryItem current)
        {
            if (current.Details.Level < old.Details.Level || current.Durability < old.Durability)
                return false;

            // Only ignore level and durability/stack size. Changed luck, skill, sockets,
            // ancient, excellent and unknown option data must all be reviewed.
            var a = old.RawData;
            var b = current.RawData;
            if (a.Length != b.Length || a.Length < 4)
                return false;
            if (ItemDataParser.TryParseExtendedItemData(a, out _))
                return ItemDataParser.TryParseExtendedItemData(b, out _) &&
                    a.AsSpan(0, 2).SequenceEqual(b.AsSpan(0, 2)) && a.AsSpan(4).SequenceEqual(b.AsSpan(4));
            return !ItemDataParser.TryParseExtendedItemData(b, out _) &&
                ((a[1] ^ b[1]) & 0x87) == 0 && a.AsSpan(3).SequenceEqual(b.AsSpan(3));
        }

        private void ClearTradeData()
        {
            _rememberedOffers.Clear();
            _changedOffers.Clear();
            _confirmChangedOffer = false;
            _partnerName = string.Empty;
            _partnerLevel = 0;
            _partnerGuild = string.Empty;
            _partnerMoney = 0;
            _myMoney = 0;
            _myButtonState = TradeButtonStateChanged.TradeButtonState.Unchecked;
            _partnerButtonState = TradeButtonStateChanged.TradeButtonState.Unchecked;
            _myLockEndTime = DateTime.MinValue;
            _partnerLockEndTime = DateTime.MinValue;
            _isMoneyInputActive = false;
            _moneyInputText = string.Empty;
            _moneyInputBlinkTimer = 0;
            _moneyInputShowCursor = false;

            _partnerItems.Clear();
            _myItems.Clear();
            ClearGrid(_partnerGrid);
            ClearGrid(_myGrid);

            _draggedItem = null;
            _draggedOriginalSlot = new Point(-1, -1);
            _hoveredItem = null;
            _hoveredSlot = new Point(-1, -1);
            _pendingDropSlot = new Point(-1, -1);
            _itemTextureCache.Clear();
            _bmdPreviewCache.Clear();
        }

        private void BeginMoneyInput()
        {
            if (_isDragging || IsMyTradeLocked)
            {
                return;
            }

            _isMoneyInputActive = true;
            _moneyInputText = _myMoney == 0 ? string.Empty : _myMoney.ToString();
            _moneyInputBlinkTimer = 0;
            _moneyInputShowCursor = true;
        }

        private void CancelMoneyInput()
        {
            _isMoneyInputActive = false;
            _moneyInputText = string.Empty;
            _moneyInputBlinkTimer = 0;
            _moneyInputShowCursor = false;
        }

        private void HandleMoneyInputKeyboard()
        {
            if (!_isMoneyInputActive || !Visible)
            {
                return;
            }

            if (_currentGameTime != null)
            {
                _moneyInputBlinkTimer += _currentGameTime.ElapsedGameTime.TotalMilliseconds;
                if (_moneyInputBlinkTimer >= CursorBlinkIntervalMs)
                {
                    _moneyInputShowCursor = !_moneyInputShowCursor;
                    _moneyInputBlinkTimer = 0;
                }
            }

            KeyboardState keyboard = MuGame.Instance.Keyboard;
            KeyboardState previousKeyboard = MuGame.Instance.PrevKeyboard;
            Keys[] inputKeys = DesktopTextInputKeys.DigitsAndCommands;
            for (int i = 0; i < inputKeys.Length; i++)
            {
                Keys key = inputKeys[i];
                if (keyboard.IsKeyDown(key) && previousKeyboard.IsKeyUp(key))
                {
                    if (key == Keys.Back)
                    {
                        if (_moneyInputText.Length > 0)
                        {
                            _moneyInputText = _moneyInputText[..^1];
                        }
                    }
                    else if (key == Keys.Enter)
                    {
                        Scene?.ConsumeKeyboardEnter();
                        CommitMoneyInput();
                        _isMoneyInputActive = false;
                        return;
                    }
                    else if (key == Keys.Escape)
                    {
                        Scene?.ConsumeKeyboardEscape();
                        CancelMoneyInput();
                        return;
                    }
                    else if (TryGetDigitKey(key, out char digit))
                    {
                        if (_moneyInputText.Length < MoneyInputMaxDigits)
                        {
                            _moneyInputText += digit;
                        }
                    }
                }
            }
        }

        private static bool TryGetDigitKey(Keys key, out char digit)
        {
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                digit = (char)('0' + (key - Keys.D0));
                return true;
            }

            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
            {
                digit = (char)('0' + (key - Keys.NumPad0));
                return true;
            }

            digit = '\0';
            return false;
        }

        private void CommitMoneyInput()
        {
            if (_characterState == null)
            {
                return;
            }

            uint requested = 0;
            if (!string.IsNullOrWhiteSpace(_moneyInputText))
            {
                _ = uint.TryParse(_moneyInputText, out requested);
            }

            ulong available = (ulong)_characterState.InventoryZen + (ulong)_myMoney;
            ulong clamped = requested;
            if (clamped > available)
            {
                clamped = available;
            }
            if (clamped > MaxZen)
            {
                clamped = MaxZen;
            }
            uint amount = (uint)clamped;

            if (amount == _myMoney)
            {
                _moneyInputText = string.Empty;
                return;
            }

            _characterState.SetMyTradeMoney(amount);

            var svc = _networkManager?.GetCharacterService();
            if (svc != null)
            {
                EnqueueTradeSend(() => svc.SendTradeMoneyAsync(amount));
            }

            _moneyInputText = string.Empty;
        }

        internal void CancelTrade()
        {
            var svc = _networkManager?.GetCharacterService();
            if (svc != null)
            {
                EnqueueTradeSend(svc.SendTradeCancelAsync);
            }
            Hide();
        }

        private void ToggleTradeButton()
        {
            bool accept = _myButtonState != TradeButtonStateChanged.TradeButtonState.Checked;

            if (_characterState?.IsTradeActive != true || (accept && (IsMyButtonCoolingDown ||
                _characterState.IsStorageMovePending || _draggedItem != null || InventoryControl.Instance.GetDraggedItem() != null)))
            {
                // Accept only the complete, confirmed offer.
                return;
            }

            var svc = _networkManager?.GetCharacterService();
            if (svc == null)
            {
                _logger?.LogWarning("Not connected — cannot toggle trade button.");
                return;
            }

            // Do not accept a replacement while its UI refresh is still queued.
            if (accept)
            {
                var current = _characterState.GetPartnerTradeItems();
                if (current.Count != _partnerItems.Count || _partnerMoney != _characterState.TradePartnerMoney ||
                    _partnerItems.Exists(item => !current.TryGetValue((byte)(item.GridPosition.Y * TRADE_COLUMNS + item.GridPosition.X), out var data) ||
                        !item.RawData.AsSpan().SequenceEqual(data)))
                {
                    _confirmChangedOffer = false;
                    return;
                }
            }
            // A second click only confirms the same offer. Any item or Zen update disarms it.
            if (accept && _changedOffers.Count > 0 && !_confirmChangedOffer)
            {
                _confirmChangedOffer = true;
                _reviewStarted = Environment.TickCount64;
                return;
            }
            // A double tap on Review must never double as consent.
            if (accept && _confirmChangedOffer && Environment.TickCount64 - _reviewStarted < 500)
                return;
            _confirmChangedOffer = false;
            ApplyMyButtonState(
                accept ? TradeButtonStateChanged.TradeButtonState.Checked : TradeButtonStateChanged.TradeButtonState.Unchecked,
                true);
            EnqueueTradeSend(() => svc.SendTradeButtonAsync(accept));
        }

        private void EnqueueTradeSend(Func<Task> sendAsync)
        {
            if (sendAsync == null) return;

            lock (_tradeSendLock)
            {
                var state = _characterState;
                _tradeSendChain = _tradeSendChain.ContinueWith(async previous =>
                {
                    try
                    {
                        if (previous.Exception != null)
                        {
                            _logger?.LogDebug(previous.Exception, "Previous trade send task faulted.");
                        }
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        if (state?.IsTradeActive == true && ReferenceEquals(_characterState, state))
                            await sendAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "Trade send task failed.");
                    }
                }, System.Threading.Tasks.TaskScheduler.Default).Unwrap();
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // HELPERS
        // ═══════════════════════════════════════════════════════════════
        private Rectangle Translate(Rectangle rect)
            => new(DisplayRectangle.X + rect.X, DisplayRectangle.Y + rect.Y, rect.Width, rect.Height);

        private InventoryItem GetItemAt(Point mousePos, List<InventoryItem> items, Rectangle gridRect)
        {
            if (!DisplayRectangle.Contains(mousePos)) return null;

            Point gridOrigin = new(DisplayRectangle.X + gridRect.X, DisplayRectangle.Y + gridRect.Y);

            foreach (var item in items)
            {
                var rect = new Rectangle(
                    gridOrigin.X + item.GridPosition.X * TRADE_SQUARE_WIDTH,
                    gridOrigin.Y + item.GridPosition.Y * TRADE_SQUARE_HEIGHT,
                    item.Definition.Width * TRADE_SQUARE_WIDTH,
                    item.Definition.Height * TRADE_SQUARE_HEIGHT);

                if (rect.Contains(mousePos)) return item;
            }

            return null;
        }

        private bool CanPlaceAt(InventoryItem[,] grid, Point gridSlot, InventoryItem item)
        {
            if (item?.Definition == null) return false;

            for (int y = 0; y < item.Definition.Height; y++)
            {
                for (int x = 0; x < item.Definition.Width; x++)
                {
                    int gx = gridSlot.X + x;
                    int gy = gridSlot.Y + y;

                    if (gx < 0 || gx >= TRADE_COLUMNS || gy < 0 || gy >= TRADE_ROWS)
                        return false;

                    var occupant = grid[gx, gy];
                    if (occupant != null && occupant != item)
                        return false;
                }
            }

            return true;
        }

        private void PlaceItemOnGrid(InventoryItem[,] grid, InventoryItem item, Point slot)
        {
            item.GridPosition = slot;
            for (int y = 0; y < item.Definition.Height; y++)
            {
                for (int x = 0; x < item.Definition.Width; x++)
                {
                    int gx = slot.X + x;
                    int gy = slot.Y + y;
                    if (gx >= 0 && gx < TRADE_COLUMNS && gy >= 0 && gy < TRADE_ROWS)
                    {
                        grid[gx, gy] = item;
                    }
                }
            }
        }

        private void RemoveItemFromGrid(InventoryItem[,] grid, InventoryItem item)
        {
            for (int y = 0; y < TRADE_ROWS; y++)
            {
                for (int x = 0; x < TRADE_COLUMNS; x++)
                {
                    if (grid[x, y] == item)
                    {
                        grid[x, y] = null;
                    }
                }
            }
        }

        private void ClearGrid(InventoryItem[,] grid) => Array.Clear(grid, 0, grid.Length);

        private int GetRemainingSeconds(DateTime until)
        {
            if (until == DateTime.MinValue) return 0;

            int remaining = (int)Math.Ceiling((until - DateTime.UtcNow).TotalSeconds);
            return Math.Max(0, remaining);
        }

        private Texture2D ResolveItemTexture(InventoryItem item, int width, int height, bool animated)
        {
            if (item?.Definition == null) return null;

            string texturePath = item.Definition.TexturePath;
            if (string.IsNullOrEmpty(texturePath)) return null;

            bool isBmd = texturePath.EndsWith(".bmd", StringComparison.OrdinalIgnoreCase);

            if (!isBmd)
            {
                if (_itemTextureCache.TryGetValue(texturePath, out var cached) && cached != null)
                    return cached;

                var tex = TextureLoader.Instance.GetTexture2D(texturePath);
                if (tex != null) _itemTextureCache[texturePath] = tex;
                return tex;
            }

            var cacheKey = (item, width, height, animated);
            if (_bmdPreviewCache.TryGetValue(cacheKey, out var cachedPreview) && cachedPreview != null)
                return cachedPreview;

            bool isHovered = animated;

            // Material animation for non-hovered items (if enabled)
            if (!isHovered && Constants.ENABLE_ITEM_MATERIAL_ANIMATION)
            {
                try
                {
                    var mat = BmdPreviewRenderer.GetMaterialAnimatedPreview(item, width, height, _currentGameTime);
                    if (mat != null)
                    {
                        return mat;
                    }
                }
                catch { }
            }

            if (isHovered)
            {
                try
                {
                    var animatedTexture = BmdPreviewRenderer.GetAnimatedPreview(item, width, height, _currentGameTime);
                    if (animatedTexture != null)
                    {
                        _bmdPreviewCache[cacheKey] = animatedTexture;
                        return animatedTexture;
                    }
                }
                catch { return null; }
            }

            try
            {
                var preview = BmdPreviewRenderer.GetPreview(item, width, height);
                if (preview != null)
                {
                    _bmdPreviewCache[cacheKey] = preview;
                }
                return preview;
            }
            catch { return null; }
        }
    }
}
