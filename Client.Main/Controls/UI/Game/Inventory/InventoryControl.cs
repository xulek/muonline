using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Client.Main;
using Client.Main.Content;
using Client.Main.Controllers;
using Client.Main.Core.Utilities;
using Client.Main.Core.Client;
using Client.Main.Controls.UI.Common;
using Client.Main.Controls.UI.Game.Common;
using Client.Main.Controls.UI.Game;
using Client.Main.Models;
using Client.Main.Networking;
using Client.Main.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MUnique.OpenMU.Network.Packets;
using FruitUsage = MUnique.OpenMU.Network.Packets.ClientToServer.ConsumeItemRequest.FruitUsage;
using Client.Main.Controls.UI;
using Client.Main.Controls.UI.Ornate;

namespace Client.Main.Controls.UI.Game.Inventory
{
    public class InventoryControl : UIControl, IUiTexturePreloadable
    {
        private const string LayoutJsonResource = "Client.Main.Controls.UI.Game.Layouts.InventoryLayout.json";
        private const string TextureRectJsonResource = "Client.Main.Controls.UI.Game.Layouts.InventoryRect.json";
        private const string LayoutTexturePath = "Interface/GFx/NpcShop_I3.ozd";

        private static readonly string[] s_inventoryTexturePaths =
        {
            "Interface/newui_item_box.tga",
            "Interface/newui_item_table01(L).tga",
            "Interface/newui_item_table01(R).tga",
            "Interface/newui_item_table02(L).tga",
            "Interface/newui_item_table02(R).tga",
            "Interface/newui_item_table03(Up).tga",
            "Interface/newui_item_table03(Dw).tga",
            "Interface/newui_item_table03(L).tga",
            "Interface/newui_item_table03(R).tga",
            "Interface/newui_msgbox_back.jpg"
        };

        // ═══════════════════════════════════════════════════════════════
        // WINDOW DIMENSIONS - REDESIGNED
        // ═══════════════════════════════════════════════════════════════
        private static bool IsSeason6 => UiThemeManager.CurrentId == UiThemeId.Season6;
        private static int WINDOW_WIDTH => IsSeason6 ? Hud.InventoryLayout.PanelW : 396;
        private static int WINDOW_HEIGHT => IsSeason6 ? Hud.InventoryLayout.PanelH : 700;

        private static int HEADER_HEIGHT => IsSeason6 ? Hud.InventoryLayout.DragBarH : 52;
        private const int SECTION_SPACING = 16;
        private const int PANEL_PADDING = 12;
        private const int EQUIP_SECTION_HEIGHT = 270;

        // The window is drawn at this fraction of its layout. Layout, item rects and hit tests stay in layout units
        // around the window's top-left (LayoutRectangle, ToLayout); UiScaler.PushLocalScale shrinks the drawing.
        private const float WindowScale = 0.85f;

        public const int INVENTORY_SQUARE_WIDTH = 34;
        public const int INVENTORY_SQUARE_HEIGHT = 34;

        public static int Columns => IsSeason6 ? Hud.InventoryLayout.GridCols : 8;
        public static int Rows => IsSeason6 ? Hud.InventoryLayout.GridRows : 8;
        internal const int InventorySlotOffsetConstant = 12;
        private const int ExtensionRows = 4;
        private const int MaxExtensions = 4;

        // A page displays two extensions, but items cannot straddle their storage boundaries.
        internal static int StorageRows(byte extensions) => Rows + Math.Min((int)extensions, MaxExtensions) * ExtensionRows;

        internal static bool FitsBag(int row, int height, int totalRows) =>
            row >= 0 && height > 0 && row + height <= totalRows &&
            (row < Rows ? row + height <= Rows : (row - Rows) % ExtensionRows + height <= ExtensionRows);

        private int _page;
        private int TotalRows => _itemGrid.GetLength(1);
        private int FirstRow => _page * Rows;
        private int PageCount => (TotalRows + Rows - 1) / Rows;
        private int PageRows => Math.Min(Rows, TotalRows - FirstRow);

        // ═══════════════════════════════════════════════════════════════
        // MODERN DARK THEME
        // ═══════════════════════════════════════════════════════════════
        private static class Theme
        {
            public static Color BgDarkest => ModernHudTheme.BgDarkest;
            public static Color BgDark => ModernHudTheme.BgDark;
            public static Color BgMid => ModernHudTheme.BgMid;
            public static Color BgLight => ModernHudTheme.BgLight;
            public static Color BgLighter => ModernHudTheme.BgLighter;
            public static Color Accent => ModernHudTheme.Accent;
            public static Color AccentBright => ModernHudTheme.AccentBright;
            public static Color AccentDim => ModernHudTheme.AccentDim;
            public static Color AccentGlow => ModernHudTheme.AccentGlow;
            public static Color Secondary => ModernHudTheme.Secondary;
            public static Color SecondaryBright => ModernHudTheme.SecondaryBright;
            public static Color SecondaryDim => ModernHudTheme.SecondaryDim;
            public static Color BorderOuter => ModernHudTheme.BorderOuter;
            public static Color BorderInner => ModernHudTheme.BorderInner;
            public static Color BorderHighlight => ModernHudTheme.BorderHighlight;
            public static Color SlotBg => ModernHudTheme.SlotBg;
            public static Color SlotBorder => ModernHudTheme.SlotBorder;
            public static Color SlotHover => ModernHudTheme.SlotHover;
            public static Color SlotSelected => ModernHudTheme.SlotSelected;

            // Item rarity glow
            public static readonly Color GlowNormal = new(150, 150, 150, 25);
            public static readonly Color GlowMagic = new(100, 150, 255, 50);
            public static readonly Color GlowExcellent = new(120, 255, 120, 60);
            public static readonly Color GlowAncient = new(80, 200, 255, 70);
            public static readonly Color GlowLegendary = new(255, 180, 80, 70);

            public static Color TextWhite => ModernHudTheme.TextWhite;
            public static Color TextGold => ModernHudTheme.TextGold;
            public static Color TextGray => ModernHudTheme.TextGray;
            public static Color TextDark => ModernHudTheme.TextDark;
            public static Color Success => ModernHudTheme.Success;
            public static Color Warning => ModernHudTheme.Warning;
            public static Color Danger => ModernHudTheme.Danger;
        }

        private static readonly ItemGlowPalette GlowPalette = new(
            Theme.GlowNormal,
            Theme.GlowMagic,
            Theme.GlowExcellent,
            Theme.GlowAncient,
            Theme.GlowLegendary);

        private readonly struct LayoutInfo
        {
            public string Name { get; init; }
            public float ScreenX { get; init; }
            public float ScreenY { get; init; }
            public int Width { get; init; }
            public int Height { get; init; }
            public int Z { get; init; }
        }

        private readonly struct TextureRectData
        {
            public string Name { get; init; }
            public int X { get; init; }
            public int Y { get; init; }
            public int Width { get; init; }
            public int Height { get; init; }
        }

        private sealed class EquipSlotLayout
        {
            public EquipSlotLayout(byte slot, Rectangle rect, Point size, string label, bool accentRed = false)
            {
                Slot = slot;
                Rect = rect;
                Size = size;
                Label = label;
                AccentRed = accentRed;
            }

            public byte Slot { get; }
            public Rectangle Rect { get; }
            public Point Size { get; }
            public string Label { get; }
            public bool AccentRed { get; }
        }

        private enum TextAlignment
        {
            Left,
            Center,
            Right
        }

        private sealed class InventoryTextEntry
        {
            public InventoryTextEntry(Vector2 basePosition, float fontScale, Color color, TextAlignment alignment)
            {
                BasePosition = basePosition;
                FontScale = fontScale;
                Color = color;
                Alignment = alignment;
            }

            public Vector2 BasePosition { get; }
            public float FontScale { get; }
            public Color Color { get; set; }
            public TextAlignment Alignment { get; }
            public string Text { get; set; } = string.Empty;
            public bool Visible { get; set; } = true;
        }

        private Texture2D _layoutTexture;
        private Texture2D _slotTexture;
        private Texture2D _texSquare;
        private Texture2D _texTableTopLeft;
        private Texture2D _texTableTopRight;
        private Texture2D _texTableBottomLeft;
        private Texture2D _texTableBottomRight;
        private Texture2D _texTableTopPixel;
        private Texture2D _texTableBottomPixel;
        private Texture2D _texTableLeftPixel;
        private Texture2D _texTableRightPixel;
        private Texture2D _texBackground;
        private Texture2D _s6Panel;
        private Texture2D _s6Rect;
        private Texture2D _s6Circle;
        private Texture2D _s6GridRow;
        private Texture2D _s6BottomBar;
        private Texture2D _s6ButtonDark;
        private Texture2D _s6ButtonGold;
        private Texture2D _s6Close;
        private readonly Dictionary<byte, Texture2D> _s6EquipmentTextures = new();
        private Task _season6AssetsTask;

        private RenderTarget2D _staticSurface;
        private bool _staticSurfaceDirty = true;

        private readonly List<InventoryTextEntry> _texts = new();
        private InventoryTextEntry _zenText;

        private readonly Dictionary<string, Texture2D> _itemTextureCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly List<InventoryItem> _items = new();
        private readonly List<(InventoryItem Item, Rectangle Rect)> _jewelEntries = new();
        private readonly Dictionary<byte, InventoryItem> _equippedItems = new();
        private bool _showPets;
        private byte _petSlot = 8;
        private InventoryItem[,] _itemGrid;

        private readonly NetworkManager _networkManager;
        private CharacterState _subscribedState;
        internal const int StoragePromptDelayMs = 5000;
        private bool _refreshRequested;
        private long _nextRefreshPromptAt;
        private RequestDialog _refreshPrompt;
        private readonly ILogger<InventoryControl> _logger;

        private SpriteFont _font;

        private Rectangle _headerRect;
        private Rectangle _paperdollPanelRect;
        private Rectangle _beamRect;
        private Rectangle _gridRect;
        private Rectangle _gridFrameRect;
        private Rectangle _footerRect;
        private Rectangle _zenFieldRect;
        private Rectangle _zenIconRect;
        private Rectangle _closeButtonRect;
        private Rectangle _footerLeftButtonRect;
        private Rectangle _footerRightButtonRect;

        private InventoryItem _hoveredItem;
        private Point _hoveredSlot = new(-1, -1);
        private int _hoveredEquipSlot = -1;
        private int _pickedFromEquipSlot = -1;
        private Point _pickedItemOriginalGrid = new(-1, -1);
        private Point _pickedAtMousePos;
        private bool _itemDragMoved;
        private double _touchPickupStarted = -1;

        private bool _isDragging;
        private Point _dragOffset;
        private DateTime _lastClickTime = DateTime.MinValue;

        private long _zenAmount;
        private GameTime _currentGameTime;
        private bool _closeHovered;
        private bool _leftFooterHovered;
        private bool _rightFooterHovered;

        private bool _isRepairMode;
        private int _repairEnableLevel = 50;

        public bool IsSelfRepairMode => _isRepairMode;

        public readonly PickedItemRenderer _pickedItemRenderer;

        private readonly List<LayoutInfo> _layoutInfos = new();
        private readonly Dictionary<string, TextureRectData> _textureRectLookup = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<byte, EquipSlotLayout> _equipSlots = new();
        private Vector2 _layoutScale = Vector2.One;

        private static InventoryControl _instance;

        public InventoryControl(NetworkManager networkManager = null, ILoggerFactory loggerFactory = null)
        {
            // Ensure the singleton points to the active UI instance (needed by VaultControl drops).
            _instance = this;

            _networkManager = networkManager;
            var factory = loggerFactory ?? MuGame.AppLoggerFactory;
            _logger = factory?.CreateLogger<InventoryControl>();

            LoadLayoutDefinitions();
            BuildLayoutMetrics();

            ControlSize = new Point(WINDOW_WIDTH, WINDOW_HEIGHT);
            ViewSize = ControlSize;
            AutoViewSize = false;
            Interactive = true;
            Visible = false;
            Align = ControlAlign.VerticalCenter | ControlAlign.Right;
            Scale = WindowScale;

            _itemGrid = new InventoryItem[Columns, Rows];
            _pickedItemRenderer = new PickedItemRenderer();

            InitializeTextEntries();
        }

        public static InventoryControl Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = new InventoryControl();
                }

                return _instance;
            }
        }

        public IEnumerable<string> GetPreloadTexturePaths()
            => IsSeason6
                ? new[]
                {
                    "Interface/Imprint/imprint_panel.OZP",
                    "Interface/Inventory/inv_rect.OZP",
                    "Interface/Inventory/inv_circle.OZP",
                    "Interface/Inventory/inv_grid_row.OZP",
                    "Interface/Inventory/inv_bottom_bar.OZP"
                }
                : s_inventoryTexturePaths.Append(LayoutTexturePath);

        public long ZenAmount
        {
            get => _zenAmount;
            set
            {
                if (_zenAmount != value)
                {
                    _zenAmount = value;
                    UpdateZenText();
                }
            }
        }

        public override async Task Load()
        {
            await base.Load();

            if (IsSeason6)
            {
                await EnsureSeason6AssetsAsync();
                _font = GraphicsManager.Instance.Font;
                UpdateZenFromNetwork();
                UpdateZenText();
                InvalidateStaticSurface();
                return;
            }

            _ = OrnateAssets.PreloadAsync(OrnateItemUi.PreloadPaths);
            await EnsureClassicAssetsAsync();
        }

        private Task _classicAssetsTask;

        private Task EnsureClassicAssetsAsync()
        {
            if (_texSquare != null || _classicAssetsTask != null)
                return _classicAssetsTask ?? Task.CompletedTask;

            return _classicAssetsTask = LoadClassicAssetsAsync();
        }

        private async Task LoadClassicAssetsAsync()
        {
            var tl = TextureLoader.Instance;
            var textureLoadTasks = s_inventoryTexturePaths.Select(path => tl.PrepareAndGetTexture(path)).ToList();
            var loadedTextures = await Task.WhenAll(textureLoadTasks);

            _texSquare = loadedTextures.ElementAtOrDefault(0);
            _texTableTopLeft = loadedTextures.ElementAtOrDefault(1);
            _texTableTopRight = loadedTextures.ElementAtOrDefault(2);
            _texTableBottomLeft = loadedTextures.ElementAtOrDefault(3);
            _texTableBottomRight = loadedTextures.ElementAtOrDefault(4);
            _texTableTopPixel = loadedTextures.ElementAtOrDefault(5);
            _texTableBottomPixel = loadedTextures.ElementAtOrDefault(6);
            _texTableLeftPixel = loadedTextures.ElementAtOrDefault(7);
            _texTableRightPixel = loadedTextures.ElementAtOrDefault(8);
            _texBackground = loadedTextures.ElementAtOrDefault(9);

            _layoutTexture = await tl.PrepareAndGetTexture(LayoutTexturePath);
            _slotTexture = _layoutTexture;
            _font = GraphicsManager.Instance.Font;
            UpdateZenFromNetwork();
            UpdateZenText();
            InvalidateStaticSurface();
        }

        public Task EnsureSeason6AssetsAsync()
        {
            if (!IsSeason6)
                return Task.CompletedTask;

            return _season6AssetsTask ??= LoadSeason6AssetsAsync();
        }

        private async Task LoadSeason6AssetsAsync()
        {
            async Task<Texture2D> Load(UiThemeAsset asset)
            {
                string fallback = asset == UiThemeAsset.InventoryPanel
                    ? LayoutTexturePath
                    : asset >= UiThemeAsset.InventoryBoxWeapon && asset <= UiThemeAsset.InventoryBoxRing
                        ? "Interface/newui_item_box.tga"
                        : null;
                try { return await UiThemeManager.LoadNativeTextureAsync(asset, fallback); }
                catch { return null; }
            }

            _s6Panel = await Load(UiThemeAsset.InventoryPanel);
            _s6Rect = await Load(UiThemeAsset.InventoryRect);
            _s6Circle = await Load(UiThemeAsset.InventoryCircle);
            _s6GridRow = await Load(UiThemeAsset.InventoryGridRow);
            _s6BottomBar = await Load(UiThemeAsset.InventoryBottomBar);
            _s6ButtonDark = await Load(UiThemeAsset.InventoryButtonDark);
            _s6ButtonGold = await Load(UiThemeAsset.InventoryButtonGold);
            _s6Close = await UiThemeManager.LoadThemeTextureAsync(
                "Interface/Imprint/imprint_close.OZP", "Interface/newui_exit_00.tga");

            _s6EquipmentTextures[0] = await Load(UiThemeAsset.InventoryBoxWeapon);
            _s6EquipmentTextures[1] = await Load(UiThemeAsset.InventoryBoxShield);
            _s6EquipmentTextures[2] = await Load(UiThemeAsset.InventoryBoxHelm);
            _s6EquipmentTextures[3] = await Load(UiThemeAsset.InventoryBoxArmor);
            _s6EquipmentTextures[4] = await Load(UiThemeAsset.InventoryBoxPants);
            _s6EquipmentTextures[5] = await Load(UiThemeAsset.InventoryBoxGloves);
            _s6EquipmentTextures[6] = await Load(UiThemeAsset.InventoryBoxBoots);
            _s6EquipmentTextures[7] = await Load(UiThemeAsset.InventoryBoxWings);
            _s6EquipmentTextures[8] = await Load(UiThemeAsset.InventoryBoxPet);
            _s6EquipmentTextures[9] = await Load(UiThemeAsset.InventoryBoxPend);
            _s6EquipmentTextures[10] = await Load(UiThemeAsset.InventoryBoxRing);
            _s6EquipmentTextures[11] = _s6EquipmentTextures[10];
            InvalidateStaticSurface();
        }

        public void Preload()
        {
            RefreshInventoryContent();
        }

        public InventoryItem GetDraggedItem() => _pickedItemRenderer.Item;

        public void Show()
        {
            // Force correct position BEFORE first draw to prevent flash on wrong side
            ForceAlignNow();
            Align = ControlAlign.None; // Prevent auto-realignment
            UpdateZenFromNetwork();
            ReleasePickedItem();
            RefreshInventoryContent();

            Visible = true;
            BringToFront();
            Scene.FocusControl = this;

            _zenText.Visible = IsSeason6; // the Modern theme draws the amount inside its ornate Zen field
            UpdateZenText();

            // Reset repair mode when reopening inventory
            _isRepairMode = false;

            InvalidateStaticSurface();
        }

        /// <summary>
        /// Forces immediate position calculation based on Align property.
        /// Call this before showing the control to prevent position flickering.
        /// </summary>
        private void ForceAlignNow()
        {
            if (Parent == null || Align == ControlAlign.None)
                return;

            const int padding = 20;

            if (Align.HasFlag(ControlAlign.Top))
                Y = padding;
            else if (Align.HasFlag(ControlAlign.Bottom))
                Y = Parent.DisplaySize.Y - DisplaySize.Y - padding;
            else if (Align.HasFlag(ControlAlign.VerticalCenter))
                Y = (Parent.DisplaySize.Y / 2) - (DisplaySize.Y / 2);

            if (Align.HasFlag(ControlAlign.Left))
                X = padding;
            else if (Align.HasFlag(ControlAlign.Right))
                X = Parent.DisplaySize.X - DisplaySize.X - padding;
            else if (Align.HasFlag(ControlAlign.HorizontalCenter))
                X = (Parent.DisplaySize.X / 2) - (DisplaySize.X / 2);
        }

        public void Hide()
        {
            _showPets = false;
            RestorePickedItemToOriginalLocation();

            Visible = false;
            if (Scene?.FocusControl == this)
            {
                Scene.FocusControl = null;
            }

            _zenText.Visible = false;
        }

        public void HookEvents()
        {
            if (_networkManager == null || _subscribedState != null || Status == GameControlStatus.Disposed)
                return;

            _subscribedState = _networkManager.GetCharacterState();
            _subscribedState.InventoryChanged += OnInventoryChanged;
            _subscribedState.MoneyChanged += OnMoneyChanged;
        }

        private void OnInventoryChanged() => MuGame.ScheduleOnMainThread(() =>
        {
            if (_subscribedState != null) RefreshInventoryContent();
        });

        private void OnMoneyChanged() => MuGame.ScheduleOnMainThread(() =>
        {
            if (_subscribedState != null) ZenAmount = _subscribedState.InventoryZen;
        });

        internal static bool CanShowStoragePrompt(Client.Main.Scenes.GameScene scene)
            => ReferenceEquals(MuGame.Instance?.ActiveScene, scene) && !scene.IsWorldTransitionInProgress &&
               scene.PauseMenu?.Visible != true &&
               !scene.Controls.GetSnapshotArray().Any(control => control is DialogControl { Visible: true });

        private void CheckInventoryRefresh()
        {
            var state = _subscribedState;
            if (state == null || !state.InventoryRefreshRequired)
            {
                _refreshRequested = false;
                _nextRefreshPromptAt = 0;
                if (_refreshPrompt is { Parent: not null }) _refreshPrompt.Close();
                _refreshPrompt = null;
                return;
            }

            // The mix result has its own recovery prompt. A bag snapshot cannot settle it.
            if (ChaosMixControl.IsMixPending) return;

            long now = Environment.TickCount64;
            // Wait and replacement by another dialog both dispose the prompt.
            if (_refreshPrompt is { Parent: null } or { Status: GameControlStatus.Disposed })
            {
                _refreshPrompt = null;
                _refreshRequested = false;
                _nextRefreshPromptAt = now + StoragePromptDelayMs;
            }

            // An inventory snapshot cannot resolve the external half of a transfer.
            var pending = state.PendingStorageMove;
            bool trading = state.IsTradeActive;
            if (trading || pending?.IsExternal == true)
            {
                _refreshRequested = false;
            }
            else if (!_refreshRequested)
            {
                _refreshRequested = true;
                _nextRefreshPromptAt = now + StoragePromptDelayMs;
                if (_refreshPrompt is { Parent: not null }) _refreshPrompt.Close();
                _refreshPrompt = null;
                state.RequireInventoryRefresh();
                _ = _networkManager.GetCharacterService().RequestInventoryRefreshAsync();
                return;
            }

            if (_refreshPrompt != null || now < _nextRefreshPromptAt ||
                Scene is not Client.Main.Scenes.GameScene scene || !CanShowStoragePrompt(scene)) return;

            if (trading)
            {
                _refreshPrompt = RequestDialog.Show("Still waiting for the item move. Cancel the trade to refresh your inventory?",
                    onAccept: () =>
                    {
                        if (_subscribedState == state && state.IsTradeActive && state.InventoryRefreshRequired &&
                            ReferenceEquals(state.PendingStorageMove, pending))
                            Client.Main.Controls.UI.Game.Trade.TradeControl.Instance.CancelTrade();
                    }, acceptText: "Cancel trade", rejectText: "Wait");
            }
            else if (pending?.ExternalStorage == ItemStorageKind.Vault)
            {
                _refreshPrompt = RequestDialog.Show("Still waiting for the item move. Close the vault and reopen it to reload its contents?",
                    onAccept: () =>
                    {
                        if (_subscribedState != state || !ReferenceEquals(state.PendingStorageMove, pending)) return;
                        if (VaultControl.Instance.Visible) VaultControl.Instance.CloseWindow();
                        else state.ClearVaultItems();
                    }, acceptText: "Close vault", rejectText: "Wait");
            }
            else
            {
                _refreshPrompt = RequestDialog.Show("Item synchronization timed out. Return to character selection to reload your items?",
                    onAccept: () =>
                    {
                        if (_subscribedState == state && state.InventoryRefreshRequired && ReferenceEquals(state.PendingStorageMove, pending))
                        {
                            _refreshPrompt = null;
                            _nextRefreshPromptAt = Environment.TickCount64 + StoragePromptDelayMs;
                            _ = scene.PauseMenu?.ReturnToCharacterSelectAsync();
                        }
                    }, acceptText: "Return", rejectText: "Wait");
            }
        }

        public bool AddItem(InventoryItem item)
        {
            if (CanPlaceItem(item, item.GridPosition))
            {
                _items.Add(item);
                PlaceItemOnGrid(item);
                return true;
            }

            return false;
        }

        public Point GetSlotAtScreenPositionPublic(Point screenPos) => GetSlotAtScreenPosition(ToLayout(screenPos));

        /// <summary>The window in layout units (the drawn window is <see cref="WindowScale"/> of it).</summary>
        private Rectangle LayoutRectangle => new(DisplayRectangle.Location, ViewSize);

        /// <summary>A screen (virtual UI) position in the window's layout units.</summary>
        private Point ToLayout(Point screen)
        {
            Point origin = DisplayRectangle.Location;
            float scale = MathF.Max(Scale, 0.01f);
            return new Point(
                origin.X + (int)MathF.Floor((screen.X - origin.X) / scale),
                origin.Y + (int)MathF.Floor((screen.Y - origin.Y) / scale));
        }

        /// <summary>A rectangle in the window's layout units on screen.</summary>
        private Rectangle ToScreen(Rectangle layout)
        {
            Point origin = DisplayRectangle.Location;
            return new Rectangle(
                origin.X + (int)MathF.Round((layout.X - origin.X) * Scale),
                origin.Y + (int)MathF.Round((layout.Y - origin.Y) * Scale),
                (int)MathF.Round(layout.Width * Scale),
                (int)MathF.Round(layout.Height * Scale));
        }

        public bool CanPlaceAt(Point gridSlot, InventoryItem item) => CanPlaceItem(item, gridSlot);

        public override void Update(GameTime gameTime)
        {
            _currentGameTime = gameTime;
            CheckInventoryRefresh();

            if (Scene is Scenes.GameScene { PauseMenu.Visible: true }) return;
            bool isTyping = Scene?.IsTextInputActive == true;

            if (Visible && TryConsumeEscape())
            {
                Hide();
                return;
            }

            if (!isTyping &&
                MuGame.Instance.Keyboard.IsKeyDown(Keys.L) &&
                MuGame.Instance.PrevKeyboard.IsKeyUp(Keys.L))
            {
                ToggleRepairMode();
            }

            // Inventory open in a safe zone: the camera moves in to show off the character's equipment.
            if (Scene is Client.Main.Scenes.GameScene { Hero: { } hero })
            {
                var heroState = _networkManager?.GetCharacterState();
                hero.CameraShowcase = Constants.INVENTORY_CAMERA_SHOWCASE && Visible && heroState != null && IsHeroInSafeZone(heroState);
            }

            if (!Visible)
            {
                _pickedItemRenderer.Visible = false;
                return;
            }

            base.Update(gameTime);

            // Window dragging works in screen units; hit tests in layout units.
            Point screenMousePos = MuGame.Instance.UiMouseState.Position;
            Point mousePos = ToLayout(screenMousePos);
            _hoveredItem = null;
            _hoveredSlot = new Point(-1, -1);
            _hoveredEquipSlot = GetEquipSlotAtScreenPosition(PointerForHitTest(mousePos));
            UpdateChromeHover(mousePos);

            bool leftPressed = MuGame.Instance.UiMouseState.LeftButton == ButtonState.Pressed;
            bool leftJustPressed = leftPressed && MuGame.Instance.PrevUiMouseState.LeftButton == ButtonState.Released;
            bool leftJustReleased = !leftPressed && MuGame.Instance.PrevUiMouseState.LeftButton == ButtonState.Pressed;

            if (leftJustPressed && !_isDragging && PageCount > 1)
            {
                for (int page = 0; page < PageCount; page++)
                {
                    if (!PageButton(page).Contains(PointerForHitTest(mousePos))) continue;
                    _page = page;
                    // A carried item can change pages without being dropped on the ground.
                    _itemDragMoved = false;
                    _touchPickupStarted = -1;
                    _pickedAtMousePos = mousePos;
                    Scene?.SetMouseInputConsumed();
                    return;
                }
            }

            if (leftJustPressed && !_isDragging && _pickedItemRenderer.Item == null &&
                HandlePetClick(PointerForHitTest(mousePos)))
                return;

            if (leftJustPressed && HandleChromeClick())
            {
                return;
            }

            if (leftJustPressed && IsMouseOverDragArea() && !_isDragging)
            {
                DateTime now = DateTime.Now;
                if ((now - _lastClickTime).TotalMilliseconds < 500)
                {
                    Align = ControlAlign.VerticalCenter | ControlAlign.Right;
                    _lastClickTime = DateTime.MinValue;
                }
                else
                {
                    _isDragging = true;
                    _dragOffset = new Point(screenMousePos.X - X, screenMousePos.Y - Y);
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
                X = Math.Clamp(screenMousePos.X - _dragOffset.X, 0, Math.Max(0, UiScaler.VirtualSize.X - DisplaySize.X));
                Y = Math.Clamp(screenMousePos.Y - _dragOffset.Y, 0, Math.Max(0, UiScaler.VirtualSize.Y - DisplaySize.Y));
            }

            // Releasing outside the inventory can also send a move, sale or ground drop.
            var state = _networkManager?.GetCharacterState();
            if (state?.IsStorageMovePending == true || ChaosMixControl.IsMixPending)
            {
                RestorePickedItemToOriginalLocation();
                return;
            }

            if (_pickedItemRenderer.Item is { } picked && state != null &&
                (GetPickedItemSlotIndex() is not byte source || !state.GetInventorySlot(source).SequenceEqual(picked.RawData)))
            {
                ReleasePickedItem();
                RefreshInventoryContent();
                return;
            }

            if (IsMouseOver && !_isDragging)
            {
                bool useHeldItem = leftJustReleased && _touchPickupStarted >= 0 && !_itemDragMoved &&
                    gameTime.TotalGameTime.TotalSeconds - _touchPickupStarted >= 0.5 &&
                    Vector2.DistanceSquared(mousePos.ToVector2(), _pickedAtMousePos.ToVector2()) <= 100f &&
                    GetSlotAtScreenPosition(mousePos) == GetSlotAtScreenPosition(_pickedAtMousePos);
                if (useHeldItem)
                    RestorePickedItemToOriginalLocation();
                HandleInventoryInteraction(mousePos, leftJustPressed, useHeldItem);
            }

            if (_hoveredItem == null && _hoveredEquipSlot >= 0 && _equippedItems.TryGetValue((byte)_hoveredEquipSlot, out var hoveredEquip))
            {
                _hoveredItem = hoveredEquip;
            }

            if (leftJustReleased) _touchPickupStarted = -1;
            if (leftJustReleased && _pickedItemRenderer.Item != null && !_isDragging)
            {
                // Simple click without moving should keep the item picked up; only place after a drag.
                if (!_itemDragMoved)
                {
                    return;
                }

                if (_showPets && Translate(_paperdollPanelRect).Contains(mousePos))
                {
                    RestorePickedItemToOriginalLocation();
                    return;
                }

                if (_hoveredEquipSlot >= 0 && TryPlacePickedItemIntoEquipSlot((byte)_hoveredEquipSlot))
                {
                    return;
                }

                if (PageCount > 1 && Enumerable.Range(0, PageCount).Any(page => PageButton(page).Contains(mousePos)))
                    return;
                if (!IsMouseOverGrid() && _itemDragMoved)
                {
                    HandleDropOutsideInventory();
                }
            }

            if (_pickedItemRenderer.Item != null && !_itemDragMoved)
            {
                // _pickedAtMousePos is in layout units (hit-test space): compare in the same space, otherwise a
                // scaled window counts a plain click as a drag and drops an equipped item straight back.
                var current = ToLayout(MuGame.Instance.UiMouseState.Position);
                if (Vector2.Distance(current.ToVector2(), _pickedAtMousePos.ToVector2()) > (_touchPickupStarted >= 0 ? 10f : 2f))
                {
                    _itemDragMoved = true;
                }
            }

            _pickedItemRenderer.Update(gameTime);
        }

        private void ToggleRepairMode()
        {
            var state = _networkManager?.GetCharacterState();
            if (state == null || state.Level < _repairEnableLevel)
            {
                return;
            }
            _isRepairMode = !_isRepairMode;
            SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
        }

        public override void Draw(GameTime gameTime)
        {
            if (!Visible)
            {
                return;
            }

            var graphicsManager = GraphicsManager.Instance;
            if (graphicsManager?.Sprite == null)
            {
                return;
            }

            if (IsSeason6)
                EnsureStaticSurface();

            var spriteBatch = graphicsManager.Sprite;

            // The window at WindowScale; the tooltip after it at full size.
            using (UiScaler.PushLocalScale(DisplayRectangle.Location.ToVector2(), Scale))
            using (new SpriteBatchScope(
                       spriteBatch,
                       SpriteSortMode.Deferred,
                       BlendState.AlphaBlend,
                       GraphicsManager.GetQualityLinearSamplerState(),
                       transform: UiScaler.SpriteTransform))
            {
                if (!IsSeason6)
                {
                    // Ornate frame drawn directly: its corner ornaments and title wings reach past the window edge.
                    DrawOrnateFrame(spriteBatch);
                }
                else if (_staticSurface != null && !_staticSurface.IsDisposed)
                {
                    spriteBatch.Draw(_staticSurface, LayoutRectangle, Color.White * Alpha);
                }

                if (PageCount > 1)
                    DrawBagPages(spriteBatch);

                // Draw overlays beneath items (consistent with vault/NPC shop)
                DrawGridOverlays(spriteBatch);
                if (IsSeason6)
                    DrawEquipHighlights(spriteBatch);
                DrawInventoryItems(spriteBatch);
                if (_showPets)
                    DrawPetPanel(spriteBatch);
                else
                    DrawEquippedItems(spriteBatch);
                DrawChrome(spriteBatch);
                if (CanShowPets || _showPets)
                {
                    var hovered = PetButton.Contains(PointerForHitTest(ToLayout(MuGame.Instance.UiMouseState.Position)));
                    OrnateWidgets.Button(spriteBatch, PetButton, _showPets ? "Gear" : "Pets", new WidgetState(Hover: hovered), Alpha, 0.1f);
                }
                DrawTexts(spriteBatch);
            }

            using (new SpriteBatchScope(
                       spriteBatch,
                       SpriteSortMode.Deferred,
                       BlendState.AlphaBlend,
                       GraphicsManager.GetQualityLinearSamplerState(),
                       transform: UiScaler.SpriteTransform))
            {
                DrawTooltip(spriteBatch);
            }
        }

        public override void Dispose()
        {
            if (_subscribedState != null)
            {
                _subscribedState.InventoryChanged -= OnInventoryChanged;
                _subscribedState.MoneyChanged -= OnMoneyChanged;
                _subscribedState = null;
            }
            if (ReferenceEquals(_instance, this)) _instance = null;
            _pickedItemRenderer.Dispose();
            base.Dispose();
            Client.Main.Graphics.UiRenderTargetPool.Return(_staticSurface);
            _staticSurface = null;
        }

        protected override void OnScreenSizeChanged()
        {
            base.OnScreenSizeChanged();
            InvalidateStaticSurface();
        }

        protected override void OnThemeChanged(UiThemeChangedEventArgs e)
        {
            base.OnThemeChanged(e);
            ControlSize = new Point(WINDOW_WIDTH, WINDOW_HEIGHT);
            ViewSize = ControlSize;
            BuildLayoutMetrics();
            _itemGrid = new InventoryItem[Columns, Rows];
            RefreshInventoryContent();
            InitializeTextEntries();
            if (IsSeason6)
            {
                _season6AssetsTask = null;
                _ = EnsureSeason6AssetsAsync();
            }
            else
            {
                _s6Panel = null;
                _s6Rect = null;
                _s6Circle = null;
                _s6GridRow = null;
                _s6BottomBar = null;
                _s6ButtonDark = null;
                _s6ButtonGold = null;
                _s6Close = null;
                _s6EquipmentTextures.Clear();
                _season6AssetsTask = null;
                _ = EnsureClassicAssetsAsync();
            }
            InvalidateStaticSurface();
        }

        private void InitializeTextEntries()
        {
            _texts.Clear();

            // Title is now drawn in DrawModernHeader, so we skip the title text

            // Zen text - positioned inside zen field
            _zenText = CreateText(new Vector2(_zenFieldRect.X + 8, _zenFieldRect.Y + _zenFieldRect.Height * 0.5f - 6f),
                                  12f, Theme.TextGold);
            _zenText.Visible = false;
        }

        private InventoryTextEntry CreateText(Vector2 basePosition, float fontSize, Color color, TextAlignment alignment = TextAlignment.Left)
        {
            float fontScale = fontSize / Constants.BASE_FONT_SIZE;
            var entry = new InventoryTextEntry(basePosition, fontScale, color, alignment);
            _texts.Add(entry);
            return entry;
        }

        private void UpdateZenFromNetwork()
        {
            if (_networkManager == null)
            {
                return;
            }

            var state = _networkManager.GetCharacterState();
            ZenAmount = state?.InventoryZen ?? 0;
        }

        private void UpdateZenText()
        {
            if (_zenText != null)
            {
                _zenText.Text = OrnateItemUi.FormatZen(ZenAmount);
            }
        }

        private void LoadLayoutDefinitions()
        {
            try
            {
                var layoutData = LoadEmbeddedJson<List<LayoutInfo>>(LayoutJsonResource);
                if (layoutData != null)
                {
                    _layoutInfos.Clear();
                    _layoutInfos.AddRange(layoutData.OrderBy(info => info.Z));
                }

                var rectData = LoadEmbeddedJson<List<TextureRectData>>(TextureRectJsonResource);
                if (rectData != null)
                {
                    _textureRectLookup.Clear();
                    foreach (var rect in rectData)
                    {
                        _textureRectLookup[rect.Name] = rect;
                    }
                }

                if (_layoutInfos.Count == 0)
                {
                    _layoutInfos.Add(new LayoutInfo
                    {
                        Name = "Board",
                        ScreenX = 0,
                        ScreenY = 0,
                        Width = WINDOW_WIDTH,
                        Height = WINDOW_HEIGHT,
                        Z = 0
                    });
                }

                RecalculateLayoutScale();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to load inventory layout definitions.");
            }
        }

        private void RecalculateLayoutScale()
        {
            // For inventory we want the JSON sizes to be used directly (no auto-scaling).
            _layoutScale = Vector2.One;
        }

        private void BuildLayoutMetrics()
        {
            BuildEquipSlots();

            if (IsSeason6)
            {
                _headerRect = new Rectangle(0, 0, WINDOW_WIDTH, HEADER_HEIGHT);
                _paperdollPanelRect = new Rectangle(Hud.InventoryLayout.EquipmentX,
                    Hud.InventoryLayout.EquipmentY, Hud.InventoryLayout.EquipmentW,
                    Hud.InventoryLayout.EquipmentH);
                _gridRect = new Rectangle(Hud.InventoryLayout.GridX, Hud.InventoryLayout.GridY,
                    Columns * Hud.InventoryLayout.GridCellSize,
                    Rows * Hud.InventoryLayout.GridCellSize);
                _gridFrameRect = new Rectangle(Hud.InventoryLayout.GridFrameX,
                    Hud.InventoryLayout.GridFrameY, Hud.InventoryLayout.GridFrameW,
                    Hud.InventoryLayout.GridFrameH);
                _footerRect = new Rectangle(PANEL_PADDING, Hud.InventoryLayout.FooterY,
                    WINDOW_WIDTH - PANEL_PADDING * 2, WINDOW_HEIGHT - Hud.InventoryLayout.FooterY - 8);
                _zenIconRect = new Rectangle(32, Hud.InventoryLayout.MoneyY, 26, 26);
                _zenFieldRect = new Rectangle(57, Hud.InventoryLayout.MoneyY, 143, 30);
                _closeButtonRect = new Rectangle(Hud.InventoryLayout.CloseX, Hud.InventoryLayout.CloseY,
                    Hud.InventoryLayout.CloseW, Hud.InventoryLayout.CloseH);
                const int footerButtonSize = 32;
                _footerRightButtonRect = new Rectangle(
                    _footerRect.Right - footerButtonSize - 8,
                    _footerRect.Y + 9,
                    footerButtonSize,
                    footerButtonSize);
                _footerLeftButtonRect = new Rectangle(
                    _footerRightButtonRect.X - footerButtonSize - 10,
                    _footerRightButtonRect.Y,
                    footerButtonSize,
                    footerButtonSize);
                _beamRect = Rectangle.Empty;
                return;
            }

            // Header
            _headerRect = new Rectangle(0, 0, WINDOW_WIDTH, HEADER_HEIGHT);

            // Equipment panel - centered, fixed height
            int equipPanelWidth = WINDOW_WIDTH - PANEL_PADDING * 2;
            int equipPanelTop = HEADER_HEIGHT + 8;
            _paperdollPanelRect = new Rectangle(PANEL_PADDING, equipPanelTop, equipPanelWidth, EQUIP_SECTION_HEIGHT);

            // Grid section - positioned BELOW equipment with proper spacing
            int gridTotalWidth = Columns * INVENTORY_SQUARE_WIDTH;
            int gridTotalHeight = Rows * INVENTORY_SQUARE_HEIGHT;
            int gridX = (WINDOW_WIDTH - gridTotalWidth) / 2;
            int minGridY = _paperdollPanelRect.Bottom + 20; // room for the divider between the sections
            int gridY = minGridY;

            int footerHeight = 50;
            int footerTop = WINDOW_HEIGHT - footerHeight - 10;

            // Ensure grid section does not overlap footer
            int availableBottom = footerTop - SECTION_SPACING;
            int maxGridY = Math.Max(minGridY, availableBottom - gridTotalHeight - 8);
            gridY = Math.Min(gridY, maxGridY);
            if (gridY < minGridY)
            {
                gridY = minGridY;
            }

            _gridRect = new Rectangle(gridX, gridY, gridTotalWidth, gridTotalHeight);
            _gridFrameRect = new Rectangle(gridX - 8, gridY - 8, gridTotalWidth + 16, gridTotalHeight + 16);

            // Footer - at bottom
            _footerRect = new Rectangle(PANEL_PADDING, footerTop,
                                         WINDOW_WIDTH - PANEL_PADDING * 2, footerHeight);

            // Zen display (coin drawn inside the field)
            _zenFieldRect = new Rectangle(_footerRect.X, _footerRect.Y + 10, 112, 30);
            _zenIconRect = Rectangle.Empty;

            // Buttons: close in the header, personal shop and repair as labelled buttons in the footer
            _closeButtonRect = new Rectangle(WINDOW_WIDTH - 50, 14, 32, 32);
            const int buttonWidth = 124, buttonHeight = 32;
            _footerRightButtonRect = new Rectangle(_footerRect.Right - buttonWidth, _footerRect.Y + 9, buttonWidth, buttonHeight);
            _footerLeftButtonRect = new Rectangle(_footerRightButtonRect.X - buttonWidth - 6, _footerRect.Y + 9, buttonWidth, buttonHeight);

            // Beam rect not used in new design
            _beamRect = Rectangle.Empty;
        }

        private void BuildEquipSlots()
        {
            _equipSlots.Clear();

            if (!IsSeason6)
            {
                int cell = INVENTORY_SQUARE_WIDTH;
                int panelCenterX = WINDOW_WIDTH / 2;
                int baseY = HEADER_HEIGHT + 20;

                AddEquipSlot(8, new Rectangle(panelCenterX - cell * 4 - 24, baseY, cell * 2, cell * 2), "PET");
                AddEquipSlot(0, new Rectangle(panelCenterX - cell * 4 - 24, baseY + cell * 2 + 8, cell * 2, cell * 3), "L.HAND");
                AddEquipSlot(5, new Rectangle(panelCenterX - cell * 4 - 24, baseY + cell * 5 + 16, cell * 2, cell * 2), "GLOVES");

                int centerColX = panelCenterX - cell;
                AddEquipSlot(2, new Rectangle(centerColX, baseY, cell * 2, cell * 2), "HELM");
                AddEquipSlot(3, new Rectangle(centerColX, baseY + cell * 2 + 8, cell * 2, cell * 3), "ARMOR");
                AddEquipSlot(4, new Rectangle(centerColX, baseY + cell * 5 + 16, cell * 2, cell * 2), "PANTS");

                int accessoryOffset = 6;
                AddEquipSlot(9, new Rectangle(centerColX - cell - accessoryOffset, baseY + cell * 2 + 20, cell, cell), "PEND");
                AddEquipSlot(10, new Rectangle(centerColX - cell - accessoryOffset, baseY + cell * 5 + 28, cell, cell), "RING");
                AddEquipSlot(11, new Rectangle(centerColX + cell * 2 + accessoryOffset, baseY + cell * 5 + 28, cell, cell), "RING");

                int rightColX = panelCenterX + cell * 2 + 16;
                AddEquipSlot(7, new Rectangle(rightColX - cell / 2, baseY - 4, cell * 3, cell * 2), "WINGS");
                AddEquipSlot(1, new Rectangle(rightColX, baseY + cell * 2 + 8, cell * 2, cell * 3), "R.HAND");
                AddEquipSlot(6, new Rectangle(rightColX, baseY + cell * 5 + 16, cell * 2, cell * 2), "BOOTS");
                return;
            }

            AddEquipSlot(8, new Rectangle(Hud.InventoryLayout.PetX, Hud.InventoryLayout.PetY,
                Hud.InventoryLayout.PetW, Hud.InventoryLayout.PetH), "PET");
            AddEquipSlot(9, new Rectangle(Hud.InventoryLayout.PendantX, Hud.InventoryLayout.PendantY,
                Hud.InventoryLayout.PendantW, Hud.InventoryLayout.PendantH), "PEND");
            AddEquipSlot(2, new Rectangle(Hud.InventoryLayout.HelmetX, Hud.InventoryLayout.HelmetY,
                Hud.InventoryLayout.HelmetW, Hud.InventoryLayout.HelmetH), "HELM");
            AddEquipSlot(7, new Rectangle(Hud.InventoryLayout.WingsX, Hud.InventoryLayout.WingsY,
                Hud.InventoryLayout.WingsW, Hud.InventoryLayout.WingsH), "WINGS");
            AddEquipSlot(0, new Rectangle(Hud.InventoryLayout.WeaponX, Hud.InventoryLayout.WeaponY,
                Hud.InventoryLayout.WeaponW, Hud.InventoryLayout.WeaponH), "L.HAND");
            AddEquipSlot(3, new Rectangle(Hud.InventoryLayout.ArmorX, Hud.InventoryLayout.ArmorY,
                Hud.InventoryLayout.ArmorW, Hud.InventoryLayout.ArmorH), "ARMOR");
            AddEquipSlot(1, new Rectangle(Hud.InventoryLayout.ShieldX, Hud.InventoryLayout.ShieldY,
                Hud.InventoryLayout.ShieldW, Hud.InventoryLayout.ShieldH), "R.HAND");
            AddEquipSlot(10, new Rectangle(Hud.InventoryLayout.RingLeftX, Hud.InventoryLayout.RingLeftY,
                Hud.InventoryLayout.RingLeftW, Hud.InventoryLayout.RingLeftH), "RING");
            AddEquipSlot(11, new Rectangle(Hud.InventoryLayout.RingRightX, Hud.InventoryLayout.RingRightY,
                Hud.InventoryLayout.RingRightW, Hud.InventoryLayout.RingRightH), "RING");
            AddEquipSlot(5, new Rectangle(Hud.InventoryLayout.GlovesX, Hud.InventoryLayout.GlovesY,
                Hud.InventoryLayout.GlovesW, Hud.InventoryLayout.GlovesH), "GLOVES");
            AddEquipSlot(4, new Rectangle(Hud.InventoryLayout.PantsX, Hud.InventoryLayout.PantsY,
                Hud.InventoryLayout.PantsW, Hud.InventoryLayout.PantsH), "PANTS");
            AddEquipSlot(6, new Rectangle(Hud.InventoryLayout.BootsX, Hud.InventoryLayout.BootsY,
                Hud.InventoryLayout.BootsW, Hud.InventoryLayout.BootsH), "BOOTS");
        }

        private void AddEquipSlot(byte slot, Rectangle rect, string ghostLabel, bool accentRed = false)
        {
            var size = new Point(
                Math.Max(1, (int)MathF.Round(rect.Width / (float)INVENTORY_SQUARE_WIDTH)),
                Math.Max(1, (int)MathF.Round(rect.Height / (float)INVENTORY_SQUARE_HEIGHT)));
            _equipSlots[slot] = new EquipSlotLayout(slot, rect, size, ghostLabel, accentRed);
        }

        private static T LoadEmbeddedJson<T>(string resourceName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            using Stream stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException($"Resource not found: {resourceName}. Available: {string.Join(", ", assembly.GetManifestResourceNames())}");
            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            return System.Text.Json.JsonSerializer.Deserialize<T>(json);
        }

        private void InvalidateStaticSurface()
        {
            _staticSurfaceDirty = true;
        }

        private void EnsureStaticSurface()
        {
            if (!_staticSurfaceDirty && _staticSurface != null && !_staticSurface.IsDisposed)
            {
                return;
            }

            var graphicsDevice = GraphicsManager.Instance?.GraphicsDevice;
            if (graphicsDevice == null)
            {
                return;
            }

            Client.Main.Graphics.UiRenderTargetPool.Return(_staticSurface);
            _staticSurface = Client.Main.Graphics.UiRenderTargetPool.Rent(graphicsDevice, WINDOW_WIDTH, WINDOW_HEIGHT);

            var previousTargets = graphicsDevice.GetRenderTargets();
            graphicsDevice.SetRenderTarget(_staticSurface);
            graphicsDevice.Clear(Color.Transparent);

            var spriteBatch = GraphicsManager.Instance.Sprite;
            using (new SpriteBatchScope(spriteBatch, SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp))
            {
                DrawStaticElements(spriteBatch);
            }

            graphicsDevice.SetRenderTargets(previousTargets);
            _staticSurfaceDirty = false;
        }

        // ═══════════════════════════════════════════════════════════════
        // CORE DRAWING PRIMITIVES
        // ═══════════════════════════════════════════════════════════════

        private void DrawWindowBackground(SpriteBatch spriteBatch, Rectangle rect)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            // Outer border
            spriteBatch.Draw(pixel, rect, Theme.BorderOuter);

            // Main background with vertical gradient
            var innerRect = new Rectangle(rect.X + 2, rect.Y + 2, rect.Width - 4, rect.Height - 4);
            UiDrawHelper.DrawVerticalGradient(spriteBatch, innerRect, Theme.BgDark, Theme.BgDarkest);

            // Subtle inner border highlight
            spriteBatch.Draw(pixel, new Rectangle(innerRect.X, innerRect.Y, innerRect.Width, 1), Theme.BorderInner * 0.5f);
            spriteBatch.Draw(pixel, new Rectangle(innerRect.X, innerRect.Y, 1, innerRect.Height), Theme.BorderInner * 0.3f);

            // Corner accents
            UiDrawHelper.DrawCornerAccents(spriteBatch, rect, Theme.Accent * 0.4f);
        }

        private void DrawPanel(SpriteBatch spriteBatch, Rectangle rect, Color bgColor, bool withBorder = true, bool withGlow = false)
        {
            UiDrawHelper.DrawPanel(spriteBatch, rect, bgColor,
                withBorder ? Theme.BorderInner : (Color?)null,
                withBorder ? Theme.BorderOuter : (Color?)null,
                withBorder ? Theme.BorderHighlight * 0.3f : null,
                withGlow, withGlow ? Theme.Accent * 0.15f : null);
        }

        private void DrawSectionHeader(SpriteBatch spriteBatch, string title, int x, int y, int width)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null || _font == null) return;

            float scale = 0.36f;
            Vector2 textSize = _font.MeasureString(title) * scale;

            // Decorative lines on sides
            int lineY = y + (int)(textSize.Y / 2);
            int textPadding = 12;
            int textX = x + (width - (int)textSize.X) / 2;

            // Left line with fade
            int leftLineWidth = textX - x - textPadding;
            if (leftLineWidth > 20)
            {
                UiDrawHelper.DrawHorizontalGradient(spriteBatch,
                    new Rectangle(x, lineY, leftLineWidth, 1),
                    Theme.Accent * 0.1f, Theme.Accent * 0.5f);
                spriteBatch.Draw(pixel, new Rectangle(textX - textPadding - 3, lineY - 1, 3, 3), Theme.Accent * 0.6f);
            }

            // Right line with fade
            int rightLineStart = textX + (int)textSize.X + textPadding;
            int rightLineWidth = x + width - rightLineStart;
            if (rightLineWidth > 20)
            {
                UiDrawHelper.DrawHorizontalGradient(spriteBatch,
                    new Rectangle(rightLineStart, lineY, rightLineWidth, 1),
                    Theme.Accent * 0.5f, Theme.Accent * 0.1f);
                spriteBatch.Draw(pixel, new Rectangle(rightLineStart, lineY - 1, 3, 3), Theme.Accent * 0.6f);
            }

            // Text shadow
            spriteBatch.DrawString(_font, title, new Vector2(textX + 1, y + 1), Color.Black * 0.6f,
                                   0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            // Text
            spriteBatch.DrawString(_font, title, new Vector2(textX, y), Theme.TextGold,
                                   0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private void DrawStaticElements(SpriteBatch spriteBatch)
        {
            if (GraphicsManager.Instance.Pixel != null && IsSeason6)
                DrawSeason6StaticElements(spriteBatch);
        }

        private void DrawSeason6StaticElements(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            var fullRect = new Rectangle(0, 0, WINDOW_WIDTH, WINDOW_HEIGHT);

            if (IsUsableTexture(_s6Panel))
                spriteBatch.Draw(_s6Panel, fullRect, Color.White);
            else
                DrawWindowBackground(spriteBatch, fullRect);

            // The panel texture already contains the title bar. Only the text is drawn here.
            DrawSeason6Title(spriteBatch, "Inventory");

            if (IsUsableTexture(_s6Rect))
                DrawNineSlice(spriteBatch, _s6Rect, _paperdollPanelRect);
            else
                DrawPanel(spriteBatch, _paperdollPanelRect, Theme.BgMid);

            if (IsUsableTexture(_s6Circle))
            {
                spriteBatch.Draw(_s6Circle, new Rectangle(
                    Hud.InventoryLayout.PaperdollX,
                    Hud.InventoryLayout.PaperdollY,
                    Hud.InventoryLayout.PaperdollW,
                    Hud.InventoryLayout.PaperdollH), Color.White);
            }

            foreach (var layout in _equipSlots.Values)
            {
                if (IsUsableTexture(GetSeason6EquipmentTexture(layout.Slot)))
                    spriteBatch.Draw(GetSeason6EquipmentTexture(layout.Slot), layout.Rect, Color.White);
                else
                    DrawPanel(spriteBatch, layout.Rect, Theme.SlotBg);
            }

            if (IsUsableTexture(_s6Rect))
                DrawNineSlice(spriteBatch, _s6Rect, _gridFrameRect);
            else
                DrawPanel(spriteBatch, _gridFrameRect, Theme.BgMid);

            if (IsUsableTexture(_s6GridRow))
            {
                int sourceCellWidth = Math.Max(1, _s6GridRow.Width / Columns);
                for (int row = 0; row < Rows; row++)
                {
                    for (int column = 0; column < Columns; column++)
                    {
                        var cellRect = new Rectangle(
                            _gridRect.X + column * Hud.InventoryLayout.GridCellSize,
                            _gridRect.Y + row * Hud.InventoryLayout.GridCellSize,
                            Hud.InventoryLayout.GridCellSize,
                            Hud.InventoryLayout.GridCellSize);
                        var sourceRect = new Rectangle(
                            column * sourceCellWidth,
                            0,
                            sourceCellWidth,
                            _s6GridRow.Height);
                        spriteBatch.Draw(_s6GridRow, cellRect, sourceRect, Color.White);
                    }
                }
            }
            else
            {
                spriteBatch.Draw(pixel, _gridRect, Theme.SlotBg);
                for (int x = 1; x < Columns; x++)
                    spriteBatch.Draw(pixel, new Rectangle(_gridRect.X + x * Hud.InventoryLayout.GridCellSize, _gridRect.Y, 1, _gridRect.Height), Theme.SlotBorder);
                for (int y = 1; y < Rows; y++)
                    spriteBatch.Draw(pixel, new Rectangle(_gridRect.X, _gridRect.Y + y * Hud.InventoryLayout.GridCellSize, _gridRect.Width, 1), Theme.SlotBorder);
            }

            if (IsUsableTexture(_s6BottomBar))
                spriteBatch.Draw(_s6BottomBar, FitTexture(_s6BottomBar, _footerRect), Color.White);
            else
                DrawPanel(spriteBatch, _footerRect, Theme.BgMid);

        }

        private void DrawSeason6Title(SpriteBatch spriteBatch, string title)
        {
            if (_font == null)
                return;

            float scale = 0.52f;
            Vector2 size = _font.MeasureString(title) * scale;
            Vector2 pos = new((WINDOW_WIDTH - size.X) / 2f, (HEADER_HEIGHT - size.Y) / 2f + 2f);
            spriteBatch.DrawString(_font, title, pos + Vector2.One, Color.Black * 0.55f,
                0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            spriteBatch.DrawString(_font, title, pos, Theme.TextWhite,
                0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private static bool IsUsableTexture(Texture2D texture)
            => texture != null && !texture.IsDisposed;

        private static Rectangle FitTexture(Texture2D texture, Rectangle destination)
        {
            if (!IsUsableTexture(texture) || destination.Width <= 0 || destination.Height <= 0)
                return destination;

            float scale = MathF.Min(
                destination.Width / (float)texture.Width,
                destination.Height / (float)texture.Height);
            int width = Math.Max(1, (int)MathF.Round(texture.Width * scale));
            int height = Math.Max(1, (int)MathF.Round(texture.Height * scale));
            return new Rectangle(
                destination.X + (destination.Width - width) / 2,
                destination.Y + (destination.Height - height) / 2,
                width,
                height);
        }

        private Texture2D GetSeason6EquipmentTexture(byte slot)
            => _s6EquipmentTextures.TryGetValue(slot, out var texture) ? texture : null;

        private static void DrawNineSlice(SpriteBatch spriteBatch, Texture2D texture, Rectangle destination, int margin = 8)
        {
            if (!IsUsableTexture(texture) || destination.Width <= margin * 2 || destination.Height <= margin * 2)
            {
                if (IsUsableTexture(texture)) spriteBatch.Draw(texture, destination, Color.White);
                return;
            }

            int sourceCenterWidth = texture.Width - margin * 2;
            int sourceCenterHeight = texture.Height - margin * 2;
            int destCenterWidth = destination.Width - margin * 2;
            int destCenterHeight = destination.Height - margin * 2;
            spriteBatch.Draw(texture, new Rectangle(destination.X, destination.Y, margin, margin), new Rectangle(0, 0, margin, margin), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.Right - margin, destination.Y, margin, margin), new Rectangle(texture.Width - margin, 0, margin, margin), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.X, destination.Bottom - margin, margin, margin), new Rectangle(0, texture.Height - margin, margin, margin), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.Right - margin, destination.Bottom - margin, margin, margin), new Rectangle(texture.Width - margin, texture.Height - margin, margin, margin), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.X + margin, destination.Y, destCenterWidth, margin), new Rectangle(margin, 0, sourceCenterWidth, margin), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.X + margin, destination.Bottom - margin, destCenterWidth, margin), new Rectangle(margin, texture.Height - margin, sourceCenterWidth, margin), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.X, destination.Y + margin, margin, destCenterHeight), new Rectangle(0, margin, margin, sourceCenterHeight), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.Right - margin, destination.Y + margin, margin, destCenterHeight), new Rectangle(texture.Width - margin, margin, margin, sourceCenterHeight), Color.White);
            spriteBatch.Draw(texture, new Rectangle(destination.X + margin, destination.Y + margin, destCenterWidth, destCenterHeight), new Rectangle(margin, margin, sourceCenterWidth, sourceCenterHeight), Color.White);
        }

        // ═══════════════════════════════════════════════════════════════
        // ORNATE (MODERN THEME) FRAME
        // ═══════════════════════════════════════════════════════════════

        private const int TitlePlateHeight = 28;
        private const int TitleCenterY = 30;

        /// <summary>Engraved glyph shown in an empty equipment slot.</summary>
        private static string EquipGlyph(byte slot) => slot switch
        {
            0 => "weapon",
            1 => "shield",
            2 => "helm",
            3 => "armor",
            4 => "pants",
            5 => "gloves",
            6 => "boots",
            7 => "wings",
            8 => "pet",
            9 => "pendant",
            _ => "ring",
        };

        /// <summary>Window, title, equipment panel, backpack grid and Zen field of the Modern theme (screen coordinates).</summary>
        private void DrawOrnateFrame(SpriteBatch spriteBatch)
        {
            float alpha = Alpha;
            Rectangle frame = LayoutRectangle;
            OrnateDraw.Window(spriteBatch, frame, alpha);

            // Equipment: engraved panel behind the slots.
            Rectangle paperdoll = Translate(_paperdollPanelRect);
            Texture2D panel = OrnateAssets.Get("Frame/paperdoll");
            if (panel != null)
                spriteBatch.Draw(panel, paperdoll, new Color(200, 196, 190) * alpha);
            OrnateDraw.Inset(spriteBatch, paperdoll, alpha, panel != null ? 0.2f : 0.5f);
            UiDrawHelper.DrawBorder(spriteBatch, new Rectangle(paperdoll.X - 1, paperdoll.Y - 1, paperdoll.Width + 2, paperdoll.Height + 2),
                OrnateItemUi.Rim * (0.9f * alpha));

            foreach (var layout in _equipSlots.Values)
            {
                bool empty = !_equippedItems.ContainsKey(layout.Slot);
                OrnateItemUi.EquipSlot(spriteBatch, Translate(layout.Rect), EquipGlyph(layout.Slot), empty,
                    _hoveredEquipSlot == layout.Slot, false, alpha);
            }

            // Backpack: divider, then the slot grid (red rim while repair mode is on).
            Rectangle grid = Translate(_gridRect);
            OrnateDraw.Divider(spriteBatch, new Rectangle(frame.X + 40, paperdoll.Bottom + 3, frame.Width - 80, 14), alpha);
            OrnateItemUi.Grid(spriteBatch, grid, Columns, Rows, INVENTORY_SQUARE_WIDTH, alpha);
            if (_isRepairMode)
            {
                Rectangle well = grid;
                well.Inflate(6, 6);
                UiDrawHelper.DrawBorder(spriteBatch, well, OrnateStyle.Danger * (0.8f * alpha), 2);
            }

            OrnateItemUi.ZenField(spriteBatch, Translate(_zenFieldRect), ZenAmount, alpha);

            OrnateDraw.TitlePlaque(spriteBatch, "Inventory", frame.Center.X, frame.Y + TitleCenterY, TitlePlateHeight, alpha);
        }

        /// <summary>Rim colour of an item's backing plate by rarity; null for plain items.</summary>
        private static Color? OrnateRarity(InventoryItem item) =>
            item.Details.IsExcellent ? new Color(110, 230, 110) :
            item.Details.IsAncient ? new Color(90, 190, 255) :
            item.Details.Level >= 7 ? OrnateStyle.Gold :
            null;

        /// <summary>Close, personal shop and repair buttons of the Modern theme, with hints while hovered.</summary>
        private void DrawOrnateChrome(SpriteBatch spriteBatch)
        {
            float alpha = Alpha;
            var state = _networkManager?.GetCharacterState();
            bool shopOpen = state?.IsPlayerShopOpen == true;
            bool canRepair = state?.Level >= _repairEnableLevel;

            OrnateWidgets.CloseButton(spriteBatch, Translate(_closeButtonRect), _closeHovered, alpha);

            Rectangle shopRect = Translate(_footerLeftButtonRect);
            Rectangle repairRect = Translate(_footerRightButtonRect);
            OrnateItemUi.ActionButton(spriteBatch, shopRect, "shop", "Shop", new WidgetState(Hover: _leftFooterHovered, Selected: shopOpen), alpha);
            OrnateItemUi.ActionButton(spriteBatch, repairRect, "repair", "Repair",
                new WidgetState(Hover: _rightFooterHovered, Selected: _isRepairMode, Disabled: !canRepair), alpha);

            if (_leftFooterHovered)
                OrnateItemUi.Hint(spriteBatch, shopRect, shopOpen ? "Personal Shop (open)" : "Personal Shop", alpha);
            else if (_rightFooterHovered)
                OrnateItemUi.Hint(spriteBatch, repairRect,
                    !canRepair ? $"Repair (from level {_repairEnableLevel})" : _isRepairMode ? "Repair mode: ON (L)" : "Repair mode (L)",
                    alpha, !canRepair ? OrnateStyle.TextMuted : _isRepairMode ? OrnateStyle.Danger : null);
        }


        private Rectangle PageButton(int index) =>
            Translate(new Rectangle(_gridRect.X - 46, _gridRect.Y + 4 + index * 52, 40, 46));

        private void DrawBagPages(SpriteBatch sb)
        {
            var pointer = PointerForHitTest(ToLayout(MuGame.Instance.UiMouseState.Position));
            for (int i = 0; i < PageCount; i++)
            {
                var rect = PageButton(i);
                PlayerShopUi.DrawButton(sb, rect, (i + 1).ToString(), rect.Contains(pointer), true,
                    _page == i ? ModernHudTheme.Success : ModernHudTheme.Accent, Alpha, 16f);
                if (_page == i)
                    sb.Draw(GraphicsManager.Instance.Pixel, new Rectangle(rect.Right - 3, rect.Y, 3, rect.Height), OrnateStyle.Gold * Alpha);
            }

            if (_page == 0) return;
            var grid = Translate(_gridRect);
            int split = grid.Y + ExtensionRows * INVENTORY_SQUARE_HEIGHT;
            if (PageRows < Rows)
                sb.Draw(GraphicsManager.Instance.Pixel, new Rectangle(grid.X, split, grid.Width, grid.Bottom - split), Theme.BgDarkest * Alpha);
            sb.Draw(GraphicsManager.Instance.Pixel, new Rectangle(grid.X, split - 1, grid.Width, 2), OrnateStyle.GoldDim * Alpha);
        }

        private void RefreshInventoryContent()
        {
            if (_networkManager == null)
            {
                return;
            }

            _items.Clear();
            _itemGrid = new InventoryItem[Columns, StorageRows(_networkManager.GetCharacterState().InventoryExpansionState)];
            _page = Math.Min(_page, PageCount - 1);
            _equippedItems.Clear();

            var characterItems = _networkManager.GetCharacterState().GetInventoryItems();
            // A refresh can arrive while a different item is being dragged.
            var pickedSlot = GetPickedItemSlotIndex();
            if (pickedSlot is byte source && (!characterItems.TryGetValue(source, out var current) ||
                !ReferenceEquals(current, _pickedItemRenderer.Item?.RawData)))
            {
                ReleasePickedItem();
                pickedSlot = null;
            }
            const string defaultItemIconTexturePath = "Interface/newui_item_box.tga";

            foreach (var entry in characterItems.Where(e => e.Key <= 11 && e.Key != pickedSlot))
            {
                byte slotIndex = entry.Key;
                byte[] itemData = entry.Value;

                ItemDefinition itemDef = ItemDatabase.GetItemDefinition(itemData)
                    ?? new ItemDefinition(0, ItemDatabase.GetItemName(itemData) ?? "Unknown Item", 1, 1, defaultItemIconTexturePath);

                var invItem = new InventoryItem(itemDef, Point.Zero, itemData);
                invItem.Durability = ItemDatabase.GetItemDurability(itemData);

                _equippedItems[slotIndex] = invItem;
            }

            foreach (var entry in characterItems.Where(e => e.Key >= InventorySlotOffsetConstant && e.Key != pickedSlot && !PlayerShopUi.IsShopSlot(e.Key)))
            {
                byte slotIndex = entry.Key;
                byte[] itemData = entry.Value;

                int adjustedIndex = slotIndex - InventorySlotOffsetConstant;
                if (adjustedIndex < 0)
                {
                    _logger?.LogWarning("SlotIndex {SlotIndex} is below inventory offset. Skipping.", slotIndex);
                    continue;
                }

                int gridX = adjustedIndex % Columns;
                int gridY = adjustedIndex / Columns;

                if (gridX >= Columns || gridY >= TotalRows)
                {
                    string itemName = ItemDatabase.GetItemName(itemData) ?? "Unknown Item";
                    _logger?.LogWarning("Item at slot {SlotIndex} ({ItemName}) has invalid grid position ({GridX},{GridY}). Skipping.", slotIndex, itemName, gridX, gridY);
                    continue;
                }

                string itemNameFinal = ItemDatabase.GetItemName(itemData) ?? "Unknown Item";
                ItemDefinition itemDef = ItemDatabase.GetItemDefinition(itemData);
                if (itemDef == null)
                {
                    itemDef = new ItemDefinition(0, itemNameFinal, 1, 1, defaultItemIconTexturePath);
                }

                InventoryItem newItem = new(itemDef, new Point(gridX, gridY), itemData);

                newItem.Durability = ItemDatabase.GetItemDurability(itemData);

                if (!AddItem(newItem))
                {
                    _logger?.LogWarning("Failed to add item '{ItemName}' to inventory UI at slot {SlotIndex}. Slot might be occupied unexpectedly.", itemNameFinal, slotIndex);
                }
            }

            var preloadTasks = new List<Task>();
            foreach (var item in _items)
            {
                if (!string.IsNullOrEmpty(item.Definition.TexturePath) &&
                    !item.Definition.TexturePath.EndsWith(".bmd", StringComparison.OrdinalIgnoreCase))
                {
                    preloadTasks.Add(TextureLoader.Instance.Prepare(item.Definition.TexturePath));
                }
            }

            if (preloadTasks.Count > 0)
            {
                _ = Task.WhenAll(preloadTasks);
            }

            InvalidateStaticSurface();
        }

        private void UpdateChromeHover(Point mousePos)
        {
            mousePos = PointerForHitTest(mousePos);
            var closeRect = Translate(_closeButtonRect);
            var leftRect = Translate(_footerLeftButtonRect);
            var rightRect = Translate(_footerRightButtonRect);

            _closeHovered = closeRect.Contains(mousePos);
            _leftFooterHovered = leftRect.Contains(mousePos);
            _rightFooterHovered = rightRect.Contains(mousePos);
        }

        private bool HandleChromeClick()
        {
            if (_closeHovered)
            {
                Hide();
                return true;
            }

            if (_leftFooterHovered)
            {
                if (_networkManager?.TargetVersion != TargetProtocolVersion.Season6)
                    RequestDialog.ShowInfo("Personal shop is only available with the Season 6 protocol.");
                else if (Scene is Client.Main.Scenes.GameScene gameScene)
                    gameScene.OwnPlayerShop?.Toggle();
                SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
                return true;
            }

            if (_rightFooterHovered)
            {
                ToggleRepairMode();
                return true;
            }

            return false;
        }

        private void HandleInventoryInteraction(Point mousePos, bool leftJustPressed, bool useHeldItem)
        {
            if (leftJustPressed && _pickedItemRenderer.Item == null &&
                (VaultControl.Instance.GetDraggedItem() != null || ChaosMixControl.IsDraggingItem ||
                 Client.Main.Controls.UI.Game.Trade.TradeControl.Instance.GetDraggedItem() != null))
            {
                Scene?.SetMouseInputConsumed();
                return;
            }
            Point gridSlot = GetSlotAtScreenPosition(mousePos);
            _hoveredSlot = gridSlot;

            if (gridSlot.X != -1)
            {
                _hoveredItem = _itemGrid[gridSlot.X, gridSlot.Y];

                if (leftJustPressed)
                {
                    if (_pickedItemRenderer.Item != null)
                    {
                        if (CanPlaceItem(_pickedItemRenderer.Item, gridSlot))
                        {
                            InventoryItem itemToPlace = _pickedItemRenderer.Item;
                            if (_pickedItemOriginalGrid.X >= 0 && gridSlot == _pickedItemOriginalGrid)
                            {
                                itemToPlace.GridPosition = gridSlot;
                                AddItem(itemToPlace);
                                ReleasePickedItem();
                                return;
                            }

                            byte fromSlot = 0;
                            if (_pickedItemOriginalGrid.X >= 0)
                            {
                                fromSlot = (byte)(InventorySlotOffsetConstant + (_pickedItemOriginalGrid.Y * Columns) + _pickedItemOriginalGrid.X);
                            }
                            else if (_pickedFromEquipSlot >= 0)
                            {
                                fromSlot = (byte)_pickedFromEquipSlot;
                            }

                            byte toSlot = (byte)(InventorySlotOffsetConstant + (gridSlot.Y * Columns) + gridSlot.X);

                            if (!TryMovePickedItem(fromSlot, ItemStorageKind.Inventory, toSlot)) return;
                            itemToPlace.GridPosition = gridSlot;
                            AddItem(itemToPlace);
                            ReleasePickedItem();
                        }
                        else if (TryUsePickedJewelOnInventory(gridSlot))
                        {
                            return;
                        }
                    }
                    else if (_hoveredItem != null)
                    {
                        // Check if NPC shop is in repair mode
                        var npcShop = NpcShopControl.Instance;
                        if (npcShop != null && npcShop.Visible && npcShop.IsRepairMode)
                        {
                            // Repair mode - send repair request instead of picking up item
                            if (Core.Utilities.ItemPriceCalculator.IsRepairable(_hoveredItem))
                            {
                                byte itemSlot = (byte)(InventorySlotOffsetConstant + (_hoveredItem.GridPosition.Y * Columns) + _hoveredItem.GridPosition.X);
                                var svc = _networkManager?.GetCharacterService();
                                if (svc != null)
                                {
                                    _ = svc.SendRepairItemRequestAsync(itemSlot, false);
                                    SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
                                }
                            }
                            return;
                        }

                        // Check if in self repair mode
                        else if (_isRepairMode)
                        {
                            // Self repair mode - send repair request instead of picking up item
                            if (Core.Utilities.ItemPriceCalculator.IsRepairable(_hoveredItem))
                            {
                                byte itemSlot = (byte)(InventorySlotOffsetConstant + (_hoveredItem.GridPosition.Y * Columns) + _hoveredItem.GridPosition.X);
                                var svc = _networkManager?.GetCharacterService();
                                if (svc != null)
                                {
                                    _ = svc.SendRepairItemRequestAsync(itemSlot, true);
                                    SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
                                }
                            }
                            return;
                        }

                        // Normal mode - pick up item
                        _pickedItemRenderer.PickUpItem(_hoveredItem);
                        _pickedItemOriginalGrid = _hoveredItem.GridPosition;
                        _pickedAtMousePos = mousePos;
                        _touchPickupStarted = MuGame.Instance.Touch.Count == 1 ? _currentGameTime.TotalGameTime.TotalSeconds : -1;
                        _itemDragMoved = false;
                        RemoveItemFromGrid(_hoveredItem);
                        _items.Remove(_hoveredItem);
                        _hoveredItem = null;
                        _pickedFromEquipSlot = -1;
                    }
                }

                bool rightJustPressed = MuGame.Instance.UiMouseState.RightButton == ButtonState.Pressed &&
                                        MuGame.Instance.PrevUiMouseState.RightButton == ButtonState.Released;

                if ((rightJustPressed || useHeldItem) && _hoveredItem != null && _pickedItemRenderer.Item == null)
                {
                    // Right-click adds the item to the personal shop while its editor is open.
                    if (OwnPlayerShopEditor is { } ownShop)
                    {
                        byte shopSourceSlot = (byte)(InventorySlotOffsetConstant + (_hoveredItem.GridPosition.Y * Columns) + _hoveredItem.GridPosition.X);
                        ownShop.QuickAdd(_hoveredItem, shopSourceSlot);
                        Scene?.SetMouseInputConsumed();
                        return;
                    }

                    if (TryUseEventTicket(_hoveredItem))
                    {
                        Scene?.SetMouseInputConsumed();
                        return;
                    }

                    if (TryUseFruit(_hoveredItem))
                    {
                        Scene?.SetMouseInputConsumed();
                        return;
                    }

                    if (_hoveredItem.Definition?.IsConsumable() == true)
                    {
                        if (_hoveredItem.Definition.IsUpgradeJewel())
                        {
                            return;
                        }

                        string itemName = _hoveredItem.Definition?.Name?.ToLowerInvariant() ?? string.Empty;
                        if (itemName.Contains("apple"))
                        {
                            SoundController.Instance.PlayBuffer("Sound/pEatApple.wav");
                        }
                        else
                        {
                            SoundController.Instance.PlayBuffer("Sound/pDrink.wav");
                        }

                        byte itemSlot = (byte)(InventorySlotOffsetConstant + (_hoveredItem.GridPosition.Y * Columns) + _hoveredItem.GridPosition.X);

                        if (_networkManager != null)
                        {
                            var svc = _networkManager.GetCharacterService();
                            _ = Task.Run(async () =>
                            {
                                await svc.SendConsumeItemRequestAsync(itemSlot);
                                await Task.Delay(300);

                                var state = _networkManager.GetCharacterState();
                                MuGame.ScheduleOnMainThread(() => state.RaiseInventoryChanged());
                            });
                        }
                    }
                }
            }
            else if (_hoveredEquipSlot >= 0)
            {
                if (leftJustPressed)
                {
                    if (_pickedItemRenderer.Item != null)
                    {
                        if (TryPlacePickedItemIntoEquipSlot((byte)_hoveredEquipSlot))
                        {
                            return;
                        }
                    }
                    else
                    {
                        if (_equippedItems.TryGetValue((byte)_hoveredEquipSlot, out var eqItem))
                        {
                            // Check if NPC shop is in repair mode
                            var npcShop = NpcShopControl.Instance;
                            if (npcShop != null && npcShop.Visible && npcShop.IsRepairMode)
                            {
                                // Repair mode - send repair request for equipped item
                                if (Core.Utilities.ItemPriceCalculator.IsRepairable(eqItem))
                                {
                                    byte equipSlot = (byte)_hoveredEquipSlot;
                                    var svc = _networkManager?.GetCharacterService();
                                    if (svc != null)
                                    {
                                        _ = svc.SendRepairItemRequestAsync(equipSlot, false);
                                        SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
                                    }
                                }
                                return;
                            }

                            // Check if in self repair mode
                            else if (_isRepairMode)
                            {
                                // Self repair mode - send repair request for equipped item
                                if (Core.Utilities.ItemPriceCalculator.IsRepairable(eqItem))
                                {
                                    byte equipSlot = (byte)_hoveredEquipSlot;
                                    var svc = _networkManager?.GetCharacterService();
                                    if (svc != null)
                                    {
                                        _ = svc.SendRepairItemRequestAsync(equipSlot, true);
                                        SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
                                    }
                                }
                                return;
                            }

                            // Normal mode - pick up equipped item
                            _pickedItemRenderer.PickUpItem(eqItem);
                            _equippedItems.Remove((byte)_hoveredEquipSlot);
                            _pickedFromEquipSlot = _hoveredEquipSlot;
                            _pickedItemOriginalGrid = new Point(-1, -1);
                            _pickedAtMousePos = mousePos;
                            _itemDragMoved = false;
                            _hoveredItem = eqItem;
                        }
                    }
                }
            }
        }

        private void HandleDropOutsideInventory()
        {
            var item = _pickedItemRenderer.Item;
            if (item == null)
            {
                return;
            }

            byte slotIndex = _pickedFromEquipSlot >= 0
                ? (byte)_pickedFromEquipSlot
                : (byte)(InventorySlotOffsetConstant + (item.GridPosition.Y * Columns) + item.GridPosition.X);

            if (Scene is Client.Main.Scenes.GameScene gameScene && gameScene.OwnPlayerShop is { } ownShop &&
                ownShop.AcceptsDrop(MuGame.Instance.UiMouseState.Position))
            {
                var position = MuGame.Instance.UiMouseState.Position;
                RestorePickedItemToOriginalLocation();
                ownShop.StageItem(item, slotIndex, position);
                return;
            }

            var shop = NpcShopControl.Instance;
            if (shop != null && shop.Visible && shop.DisplayRectangle.Contains(MuGame.Instance.UiMouseState.Position))
            {
                var itemToSell = _pickedItem_renderer_item();
                var originalGrid = _pickedItemOriginalGrid;
                int fromEquipSlot = _pickedFromEquipSlot;

                ReleasePickedItem();

                ShowSellConfirmation(itemToSell, slotIndex, originalGrid, fromEquipSlot);
            }
            else if (VaultControl.Instance is { } vault &&
                     vault.Visible &&
                     vault.DisplayRectangle.Contains(MuGame.Instance.UiMouseState.Position) &&
                     _network_manager_exists())
            {
                var drop = vault.GetSlotAtScreenPosition(MuGame.Instance.UiMouseState.Position);
                if (drop.X >= 0 && vault.CanPlaceAt(drop, item))
                {
                    if (TryMovePickedItem(slotIndex, ItemStorageKind.Vault, (byte)vault.GetServerSlotForVisualSlot(drop)))
                        ReleasePickedItem();
                }
                else
                {
                    RestorePickedItemToOriginalLocation();
                }
            }
            else if (Client.Main.Controls.UI.Game.ChaosMixControl.Instance is { } chaos &&
                     chaos.Visible &&
                     chaos.DisplayRectangle.Contains(MuGame.Instance.UiMouseState.Position) &&
                     _network_manager_exists())
            {
                var drop = chaos.GetSlotAtScreenPosition(MuGame.Instance.UiMouseState.Position);
                if (drop.X >= 0 && chaos.CanPlaceAt(drop, item))
                {
                    byte toSlot = (byte)(drop.Y * Client.Main.Controls.UI.Game.ChaosMixControl.Columns + drop.X);
                    if (TryMovePickedItem(slotIndex, chaos.GetDropStorage(item), toSlot))
                        ReleasePickedItem();
                }
                else
                {
                    RestorePickedItemToOriginalLocation();
                }
            }
            else if (Client.Main.Controls.UI.Game.Trade.TradeControl.Instance is { } trade &&
                     trade.Visible &&
                     trade.DisplayRectangle.Contains(MuGame.Instance.UiMouseState.Position) &&
                     _network_manager_exists())
            {
                var drop = trade.GetSlotAtScreenPosition(MuGame.Instance.UiMouseState.Position);
                if (drop.X >= 0 && trade.AcceptItemFromInventory(item, drop, slotIndex))
                    ReleasePickedItem();
                else
                    RestorePickedItemToOriginalLocation();
            }
            else if (Scene?.World is Controls.WalkableWorldControl world && _network_manager_exists())
            {
                byte tileX = world.MouseTileX;
                byte tileY = world.MouseTileY;

                _ = Task.Run(async () =>
                {
                    var svc = _networkManager.GetCharacterService();
                    await svc.SendDropItemRequestAsync(tileX, tileY, slotIndex);
                    await Task.Delay(1200);
                    var state = _networkManager.GetCharacterState();
                    if (state.HasInventoryItem(slotIndex))
                    {
                        MuGame.ScheduleOnMainThread(() => state.RaiseInventoryChanged());
                    }
                });

                ReleasePickedItem();
            }
            else
            {
                RestorePickedItemToOriginalLocation();
            }
        }

        private InventoryItem _pickedItem_renderer_item() => _pickedItemRenderer.Item;

        private bool _network_manager_exists() => _networkManager != null;

        private bool TryUsePickedJewelOnInventory(Point gridSlot)
        {
            if (!IsUpgradeJewel(_pickedItemRenderer.Item) || !IsWithinGrid(gridSlot))
            {
                return false;
            }

            var targetItem = _itemGrid[gridSlot.X, gridSlot.Y];
            if (targetItem == null)
            {
                return false;
            }

            byte targetSlot = (byte)(InventorySlotOffsetConstant + (targetItem.GridPosition.Y * Columns) + targetItem.GridPosition.X);
            return TryConsumePickedUpgradeJewel(targetSlot);
        }

        private bool TryUsePickedJewelOnEquipment(byte equipSlot)
        {
            if (!IsUpgradeJewel(_pickedItemRenderer.Item))
            {
                return false;
            }

            if (!_equippedItems.ContainsKey(equipSlot))
            {
                return false;
            }

            return TryConsumePickedUpgradeJewel(equipSlot);
        }

        private bool TryConsumePickedUpgradeJewel(byte targetSlot)
        {
            if (!IsUpgradeJewel(_pickedItemRenderer.Item))
            {
                return false;
            }

            byte? jewelSlot = GetPickedItemSlotIndex();
            if (jewelSlot == null)
            {
                _logger?.LogWarning("Cannot apply jewel: source slot is unknown.");
                return false;
            }

            if (_networkManager == null)
            {
                _logger?.LogWarning("Cannot apply jewel: not connected to the server.");
                RestorePickedItemToOriginalLocation();
                return true;
            }

            QueueConsumeItemRequest(jewelSlot.Value, targetSlot);
            ReleasePickedItem();
            return true;
        }

        private bool TryMovePickedItem(byte fromSlot, ItemStorageKind target, byte toSlot)
        {
            if (_networkManager == null) return true;
            var state = _networkManager.GetCharacterState();
            if (!state.TryBeginStorageMove(ItemStorageKind.Inventory, fromSlot, target, toSlot))
            {
                RestorePickedItemToOriginalLocation();
                return false;
            }

            _ = _networkManager.GetCharacterService().SendStorageItemMoveAsync(
                ItemStorageKind.Inventory, fromSlot, target, toSlot, _networkManager.TargetVersion, _pickedItemRenderer.Item.RawData);
            return true;
        }

        private bool TryPlacePickedItemIntoEquipSlot(byte equipSlot)
        {
            var itemToPlace = _pickedItemRenderer.Item;
            if (itemToPlace == null)
            {
                return false;
            }

            if (TryUsePickedJewelOnEquipment(equipSlot))
            {
                return true;
            }

            if (_equippedItems.ContainsKey(equipSlot))
            {
                RestorePickedItemToOriginalLocation();
                return true;
            }

            byte fromSlot = 0;
            if (_pickedItemOriginalGrid.X >= 0)
            {
                fromSlot = (byte)(InventorySlotOffsetConstant + (_pickedItemOriginalGrid.Y * Columns) + _pickedItemOriginalGrid.X);
            }
            else if (_pickedFromEquipSlot >= 0)
            {
                fromSlot = (byte)_pickedFromEquipSlot;
            }

            byte toSlot = equipSlot;

            // If moving to the same slot, just put it back without sending request
            if (fromSlot == toSlot)
            {
                _equippedItems[toSlot] = itemToPlace;
                ReleasePickedItem();
                return true;
            }

            if (!TryMovePickedItem(fromSlot, ItemStorageKind.Inventory, toSlot)) return true;
            _equippedItems[toSlot] = itemToPlace;
            ReleasePickedItem();
            return true;
        }

        private void QueueConsumeItemRequest(byte itemSlot, byte targetSlot)
        {
            if (_networkManager == null)
            {
                return;
            }

            var svc = _networkManager.GetCharacterService();
            _ = Task.Run(async () =>
            {
                await svc.SendConsumeItemRequestAsync(itemSlot, targetSlot);
                await Task.Delay(300);

                var state = _networkManager?.GetCharacterState();
                if (state != null)
                {
                    MuGame.ScheduleOnMainThread(() => state.RaiseInventoryChanged());
                }
            });
        }

        private byte? GetPickedItemSlotIndex()
        {
            if (_pickedItemOriginalGrid.X >= 0)
            {
                return (byte)(InventorySlotOffsetConstant + (_pickedItemOriginalGrid.Y * Columns) + _pickedItemOriginalGrid.X);
            }

            if (_pickedFromEquipSlot >= 0)
            {
                return (byte)_pickedFromEquipSlot;
            }

            return null;
        }

        private void RestorePickedItemToOriginalLocation()
        {
            var item = _pickedItemRenderer.Item;
            if (item == null)
            {
                return;
            }

            if (_pickedItemOriginalGrid.X >= 0)
            {
                item.GridPosition = _pickedItemOriginalGrid;
                AddItem(item);
            }
            else if (_pickedFromEquipSlot >= 0)
            {
                _equippedItems[(byte)_pickedFromEquipSlot] = item;
            }

            ReleasePickedItem();
        }

        private static bool IsUpgradeJewel(InventoryItem item)
        {
            return item?.Definition?.IsUpgradeJewel() == true;
        }

        private bool IsWithinGrid(Point slot)
        {
            return slot.X >= 0 && slot.X < Columns && slot.Y >= 0 && slot.Y < TotalRows;
        }

        private void PlaceItemOnGrid(InventoryItem item)
        {
            if (item?.Definition == null)
            {
                return;
            }

            for (int y = 0; y < item.Definition.Height; y++)
            {
                for (int x = 0; x < item.Definition.Width; x++)
                {
                    int gridX = item.GridPosition.X + x;
                    int gridY = item.GridPosition.Y + y;

                    if (gridX < Columns && gridY < TotalRows)
                    {
                        _itemGrid[gridX, gridY] = item;
                    }
                }
            }
        }

        private void RemoveItemFromGrid(InventoryItem item)
        {
            if (item?.Definition == null)
            {
                return;
            }

            for (int y = 0; y < item.Definition.Height; y++)
            {
                for (int x = 0; x < item.Definition.Width; x++)
                {
                    int gridX = item.GridPosition.X + x;
                    int gridY = item.GridPosition.Y + y;

                    if (gridX < Columns && gridY < TotalRows)
                    {
                        _itemGrid[gridX, gridY] = null;
                    }
                }
            }
        }

        private bool CanPlaceItem(InventoryItem itemToPlace, Point targetSlot)
        {
            if (itemToPlace == null || itemToPlace.Definition == null)
            {
                return false;
            }

            if (targetSlot.X < 0 || targetSlot.Y < 0 ||
                targetSlot.X + itemToPlace.Definition.Width > Columns ||
                !FitsBag(targetSlot.Y, itemToPlace.Definition.Height, TotalRows))
            {
                return false;
            }

            for (int y = 0; y < itemToPlace.Definition.Height; y++)
            {
                for (int x = 0; x < itemToPlace.Definition.Width; x++)
                {
                    int checkX = targetSlot.X + x;
                    int checkY = targetSlot.Y + y;

                    if (checkX >= Columns || checkY >= TotalRows)
                    {
                        return false;
                    }

                    if (_itemGrid[checkX, checkY] != null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private bool TryFindFirstFreeSlot(InventoryItem item, out Point slot)
        {
            slot = new Point(-1, -1);
            if (item?.Definition == null)
            {
                return false;
            }

            for (int y = 0; y <= TotalRows - item.Definition.Height; y++)
            {
                for (int x = 0; x <= Columns - item.Definition.Width; x++)
                {
                    var candidate = new Point(x, y);
                    if (CanPlaceItem(item, candidate))
                    {
                        slot = candidate;
                        return true;
                    }
                }
            }

            return false;
        }

        private static string BuildItemDisplayName(InventoryItem item)
        {
            if (item == null)
            {
                return "item";
            }

            string name = item.Definition?.Name ?? ItemDatabase.GetItemName(item.RawData) ?? "item";
            if (item.Details.Level > 0)
            {
                name += $" +{item.Details.Level}";
            }

            if (item.Definition?.BaseDurability == 0 && item.Definition.MagicDurability == 0 && item.Durability > 1)
            {
                name += $" x{item.Durability}";
            }

            return name;
        }

        private void ShowSellConfirmation(InventoryItem item, byte slotIndex, Point originalGrid, int fromEquipSlot)
        {
            if (item == null)
            {
                return;
            }

            if (_networkManager == null)
            {
                MessageWindow.Show("No connection to server. Sale is not possible.");
                RestoreItemAfterCancelledSell(item, originalGrid, fromEquipSlot);
                return;
            }

            var definition = item.Definition;
            if (definition == null)
            {
                MessageWindow.Show("Cannot identify the selected item.");
                RestoreItemAfterCancelledSell(item, originalGrid, fromEquipSlot);
                return;
            }

            string displayName = BuildItemDisplayName(item);

            if (!definition.CanSellToNpc)
            {
                MessageWindow.Show($"Item '{displayName}' cannot be sold to NPC shop.");
                RestoreItemAfterCancelledSell(item, originalGrid, fromEquipSlot);
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine($"Sell {displayName}?");
            if (definition.IsExpensive)
            {
                builder.AppendLine();
                builder.AppendLine("WARNING: This item is marked as expensive.");
            }

            RequestDialog.Show(
                builder.ToString(),
                onAccept: () => ExecuteSellToNpc(slotIndex),
                onReject: () => RestoreItemAfterCancelledSell(item, originalGrid, fromEquipSlot),
                acceptText: "Sell",
                rejectText: "Cancel");
        }

        private void ExecuteSellToNpc(byte slotIndex)
        {
            if (_networkManager == null)
            {
                MessageWindow.Show("No connection to server. Sale is not possible.");
                return;
            }

            var svc = _networkManager.GetCharacterService();
            if (svc == null)
            {
                MessageWindow.Show("Failed to connect to NPC shop server.");
                return;
            }

            var state = _networkManager.GetCharacterState();
            state.StashPendingSellSlot(slotIndex);

            _ = Task.Run(async () =>
            {
                try
                {
                    await svc.SendSellItemToNpcRequestAsync(slotIndex);
                    await Task.Delay(1200);

                    var refreshedState = _networkManager?.GetCharacterState();
                    if (refreshedState != null && refreshedState.HasInventoryItem(slotIndex))
                    {
                        MuGame.ScheduleOnMainThread(refreshedState.RaiseInventoryChanged);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Error while sending item sale request from slot {Slot}.", slotIndex);
                    var refreshedState = _networkManager?.GetCharacterState();
                    if (refreshedState != null)
                    {
                        MuGame.ScheduleOnMainThread(refreshedState.RaiseInventoryChanged);
                    }

                    MuGame.ScheduleOnMainThread(() => MessageWindow.Show("Failed to sell item. Please try again."));
                }
            });
        }

        private void RestoreItemAfterCancelledSell(InventoryItem item, Point originalGrid, int fromEquipSlot)
        {
            if (item == null)
            {
                return;
            }

            if (fromEquipSlot >= 0)
            {
                _equippedItems[(byte)fromEquipSlot] = item;
                _networkManager?.GetCharacterState()?.RaiseEquipmentChanged();
                return;
            }

            Point targetSlot = originalGrid;
            if (targetSlot.X < 0 || targetSlot.Y < 0 || !CanPlaceItem(item, targetSlot))
            {
                if (!TryFindFirstFreeSlot(item, out targetSlot))
                {
                    _logger?.LogWarning("No free space to restore item '{Name}' in inventory.", item.Definition?.Name ?? "Unknown");
                    MessageWindow.Show("No space in inventory to restore item.");
                    return;
                }
            }

            item.GridPosition = targetSlot;
            if (!AddItem(item))
            {
                _logger?.LogWarning("Failed to restore item '{Name}' to inventory.", item.Definition?.Name ?? "Unknown");
                MessageWindow.Show("Restoring item to inventory failed.");
            }
        }

        private void DrawInventoryItems(SpriteBatch spriteBatch)
        {
            if (GraphicsManager.Instance.Pixel == null || GraphicsManager.Instance.Font == null)
                return;

            _jewelEntries.Clear();

            Point gridTopLeft = Translate(_gridRect).Location;
            var font = GraphicsManager.Instance.Font;
            var pixel = GraphicsManager.Instance.Pixel;

            // Cache items count and iterate without creating a copy
            int itemCount = _items.Count;
            for (int i = 0; i < itemCount; i++)
            {
                var item = _items[i];
                if (item.GridPosition.Y < FirstRow || item.GridPosition.Y >= FirstRow + PageRows ||
                    item == _pickedItem_renderer_item())
                    continue;

                // Skip items that are in pending move (being transferred to vault/trade)
                var state = _networkManager?.GetCharacterState();
                byte itemSlotIndex = (byte)(InventorySlotOffsetConstant + (item.GridPosition.Y * Columns) + item.GridPosition.X);
                if (state?.PendingMoveFromSlot == itemSlotIndex)
                    continue;

                Rectangle itemRect = new(
                    gridTopLeft.X + item.GridPosition.X * INVENTORY_SQUARE_WIDTH,
                    gridTopLeft.Y + (item.GridPosition.Y - FirstRow) * INVENTORY_SQUARE_HEIGHT,
                    item.Definition.Width * INVENTORY_SQUARE_WIDTH,
                    item.Definition.Height * INVENTORY_SQUARE_HEIGHT);

                if (!IsSeason6)
                {
                    OrnateItemUi.ItemBacking(spriteBatch, itemRect, OrnateRarity(item), Alpha);
                }
                else
                {
                    // Item glow effect
                    Color glowColor = ItemUiHelper.GetItemGlowColor(item, GlowPalette);
                    if (glowColor.A > 0)
                    {
                        ItemUiHelper.DrawItemGlow(spriteBatch, pixel, itemRect, glowColor);
                    }
                }

                // Item texture
                Texture2D itemTexture = ResolveItemTexture(item, itemRect.Width, itemRect.Height);

                if (itemTexture != null)
                {
                    spriteBatch.Draw(itemTexture, itemRect, Color.White);

                    if (JewelShineOverlay.ShouldShine(item))
                    {
                        _jewelEntries.Add((item, itemRect));
                    }
                }
                else
                {
                    // Placeholder
                    ItemGridRenderHelper.DrawItemPlaceholder(spriteBatch, pixel, font, itemRect, item, Theme.BgLighter, Theme.TextGray * 0.8f);
                }

                // Stack count
                if (item.Definition.BaseDurability == 0 && item.Definition.MagicDurability == 0 && item.Durability > 1)
                {
                    ItemGridRenderHelper.DrawItemStackCount(spriteBatch, font, itemRect, item.Durability, Theme.TextGold, 1f);
                }

                // Level indicator
                if (item.Details.Level > 0)
                {
                    ItemGridRenderHelper.DrawItemLevelBadge(spriteBatch, pixel, font, itemRect, item.Details.Level,
                                       lvl => lvl >= 9 ? Theme.Danger :
                                              lvl >= 7 ? Theme.Accent :
                                              lvl >= 4 ? Theme.Secondary :
                                              Theme.TextGray,
                                       new Color(0, 0, 0, 180));
                }

                if (_jewelEntries.Count > 0)
                {
                    JewelShineOverlay.DrawBatch(spriteBatch, _jewelEntries, _currentGameTime, Alpha, UiScaler.SpriteTransform);
                }
            }
        }

        private void DrawEquippedItems(SpriteBatch spriteBatch)
        {
            foreach (var kv in _equippedItems)
            {
                if (!_equipSlots.TryGetValue(kv.Key, out var slot))
                {
                    continue;
                }

                var item = kv.Value;
                Rectangle itemRect = Translate(slot.Rect);

                Texture2D itemTexture = ResolveItemTexture(item, itemRect.Width, itemRect.Height);

                if (itemTexture != null)
                {
                    spriteBatch.Draw(itemTexture, itemRect, Color.White);
                }
                else if (!IsSeason6)
                {
                    // Preview not ready yet (model still loading or retried): show what belongs there, dimmed.
                    int side = Math.Min(itemRect.Width, itemRect.Height) - 12;
                    var glyphRect = new Rectangle(itemRect.Center.X - side / 2, itemRect.Center.Y - side / 2, side, side);
                    OrnateItemUi.Glyph(spriteBatch, EquipGlyph(kv.Key), glyphRect, Color.White * 0.45f, Alpha);
                }
                else if (GraphicsManager.Instance?.Pixel != null)
                {
                    spriteBatch.Draw(GraphicsManager.Instance.Pixel, itemRect, new Color(40, 40, 40) * 0.8f);
                }
            }
        }

        private Texture2D ResolveItemTexture(InventoryItem item, int width, int height)
        {
            if (item == null)
            {
                return null;
            }

            string texturePath = item.Definition?.TexturePath;
            if (string.IsNullOrEmpty(texturePath))
            {
                return null;
            }

            bool isBmd = texturePath.EndsWith(".bmd", StringComparison.OrdinalIgnoreCase);

            if (!isBmd)
            {
                if (_itemTextureCache.TryGetValue(texturePath, out var cachedTexture) && cachedTexture != null)
                {
                    return cachedTexture;
                }

                var texture = TextureLoader.Instance.GetTexture2D(texturePath);
                if (texture != null)
                {
                    _itemTextureCache[texturePath] = texture;
                }
                return texture;
            }

            bool isHovered = item == _hoveredItem;

            // Material animation for non-hovered items (if enabled)
            if (!isHovered && Constants.ENABLE_ITEM_MATERIAL_ANIMATION)
            {
                try
                {
                    var animatedMaterial = BmdPreviewRenderer.GetMaterialAnimatedPreview(item, width, height, _currentGameTime);
                    if (animatedMaterial != null)
                    {
                        return animatedMaterial;
                    }
                }
                catch
                {
                    // ignore and fall back below
                }
            }

            if (isHovered)
            {
                try
                {
                    return BmdPreviewRenderer.GetSmoothAnimatedPreview(item, width, height, _currentGameTime);
                }
                catch
                {
                    return null;
                }
            }

            try
            {
                // The renderer owns the targets and invalidates them on device loss
                // and cache eviction. A second cache can retain a freed/reused target.
                return BmdPreviewRenderer.GetPreview(item, width, height);
            }
            catch
            {
                return null;
            }
        }

        private void DrawGridOverlays(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance?.Pixel;
            if (pixel == null)
            {
                return;
            }

            bool isOverGrid = IsMouseOverGrid();

            // Early exit if nothing to draw
            if (!isOverGrid)
            {
                return;
            }

            Rectangle gridRect = Translate(_gridRect);
            gridRect.Y -= FirstRow * INVENTORY_SQUARE_HEIGHT;
            var dragged = _pickedItem_renderer_item() ?? VaultControl.Instance?.GetDraggedItem();

            if (dragged != null)
            {
                if (_hoveredSlot.X >= 0 && _hoveredSlot.Y >= 0)
                {
                    bool canPlace = CanPlaceItem(dragged, _hoveredSlot);
                    Color overlay = canPlace ? Color.GreenYellow * 0.5f : Color.Red * 0.6f;

                    Rectangle dropRect = new(
                        gridRect.X + _hoveredSlot.X * INVENTORY_SQUARE_WIDTH,
                        gridRect.Y + _hoveredSlot.Y * INVENTORY_SQUARE_HEIGHT,
                        dragged.Definition.Width * INVENTORY_SQUARE_WIDTH,
                        dragged.Definition.Height * INVENTORY_SQUARE_HEIGHT);

                    spriteBatch.Draw(pixel, Rectangle.Intersect(dropRect, Translate(_gridRect)), overlay);
                }
            }
            else
            {
                // Match vault/NPC shop hover overlays: highlight hovered slot and occupied slots only
                ItemGridRenderHelper.DrawGridOverlays(
                    spriteBatch,
                    pixel,
                    LayoutRectangle,
                    new Rectangle(_gridRect.X, _gridRect.Y - FirstRow * INVENTORY_SQUARE_HEIGHT, _gridRect.Width, _gridRect.Height),
                    _hoveredSlot.X >= 0 ? _hoveredItem : null,
                    _hoveredSlot,
                    INVENTORY_SQUARE_WIDTH,
                    INVENTORY_SQUARE_HEIGHT,
                    Theme.SlotHover,
                    Theme.Secondary,
                    Alpha);
            }
        }

        private void DrawEquipHighlights(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance?.Pixel;
            if (pixel == null || _hoveredEquipSlot < 0)
            {
                return;
            }

            if (!_equipSlots.TryGetValue((byte)_hoveredEquipSlot, out var layout))
            {
                return;
            }

            Rectangle rect = Translate(layout.Rect);
            Color overlay = layout.AccentRed ? Theme.Danger * 0.45f : Theme.Secondary * 0.45f;
            spriteBatch.Draw(pixel, rect, overlay);

            // Border highlight
            Color light = layout.AccentRed ? Theme.Danger : Theme.Accent;
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, 1), light * 0.8f);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 1, rect.Width, 1), Theme.BorderOuter);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, 1, rect.Height), light * 0.6f);
            spriteBatch.Draw(pixel, new Rectangle(rect.Right - 1, rect.Y, 1, rect.Height), Theme.BorderOuter);
        }

        private void DrawTexts(SpriteBatch spriteBatch)
        {
            if (_font == null)
            {
                return;
            }

            Vector2 basePosition = LayoutRectangle.Location.ToVector2();
            foreach (var entry in _texts)
            {
                if (entry == null || !entry.Visible || string.IsNullOrEmpty(entry.Text))
                {
                    continue;
                }

                float textScale = entry.FontScale * Scale;
                Vector2 pos = basePosition + entry.BasePosition * Scale;
                Vector2 size = _font.MeasureString(entry.Text) * textScale;

                switch (entry.Alignment)
                {
                    case TextAlignment.Center:
                        pos.X -= size.X * 0.5f;
                        break;
                    case TextAlignment.Right:
                        pos.X -= size.X;
                        break;
                }

                spriteBatch.DrawString(_font, entry.Text, pos, entry.Color * Alpha, 0f, Vector2.Zero, textScale, SpriteEffects.None, 0f);
            }
        }

        private void DrawChrome(SpriteBatch spriteBatch)
        {
            if (GraphicsManager.Instance?.Pixel == null)
            {
                return;
            }

            if (IsSeason6)
            {
                DrawSeason6Chrome(spriteBatch);
                return;
            }

            DrawOrnateChrome(spriteBatch);
        }

        private void DrawSeason6Chrome(SpriteBatch spriteBatch)
        {
            var closeRect = Translate(_closeButtonRect);
            if (IsUsableTexture(_s6Close))
            {
                spriteBatch.Draw(_s6Close, closeRect, Color.White);
            }
            else
            {
                DrawCloseButton(spriteBatch);
            }

            DrawSeason6Button(spriteBatch, _footerLeftButtonRect, "$", _leftFooterHovered, _s6ButtonDark);
            DrawShopButtonState(spriteBatch);
            string buttonText = (_networkManager?.GetCharacterState()?.Level >= _repairEnableLevel) ? "R" : "+";
            DrawSeason6Button(spriteBatch, _footerRightButtonRect, buttonText, _rightFooterHovered, _s6ButtonGold);
        }

        /// <summary>The personal shop editor when it is open and accepts new items, otherwise null.</summary>
        private OwnPlayerShopControl OwnPlayerShopEditor =>
            Scene is Client.Main.Scenes.GameScene { OwnPlayerShop: { Visible: true } ownShop } &&
            _networkManager?.GetCharacterState()?.IsPlayerShopOpen != true
                ? ownShop
                : null;

        /// <summary>Marks the personal shop button while the shop is open and labels both footer buttons on hover.</summary>
        private void DrawShopButtonState(SpriteBatch spriteBatch)
        {
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            var shopRect = Translate(_footerLeftButtonRect);
            if (_networkManager?.GetCharacterState()?.IsPlayerShopOpen == true)
            {
                UiDrawHelper.DrawBorder(spriteBatch, shopRect, Theme.Success * Alpha, 2);
                spriteBatch.Draw(pixel, new Rectangle(shopRect.Right - 7, shopRect.Y + 2, 5, 5), Theme.Success * Alpha);
            }

            if (_font == null || (!_leftFooterHovered && !_rightFooterHovered)) return;

            string label;
            Rectangle anchor;
            if (_leftFooterHovered)
            {
                bool open = _networkManager?.GetCharacterState()?.IsPlayerShopOpen == true;
                label = open ? "Personal Shop (open)" : "Personal Shop";
                anchor = shopRect;
            }
            else
            {
                label = _isRepairMode ? "Repair mode: ON (L)" : "Repair mode (L)";
                anchor = Translate(_footerRightButtonRect);
            }

            const float scale = 0.36f;
            Vector2 size = _font.MeasureString(label) * scale;
            var box = new Rectangle((int)(anchor.Center.X - size.X / 2f) - 6, anchor.Y - (int)size.Y - 10, (int)size.X + 12, (int)size.Y + 6);
            spriteBatch.Draw(pixel, box, Color.Black * 0.85f * Alpha);
            UiDrawHelper.DrawBorder(spriteBatch, box, Theme.BorderInner * Alpha);
            spriteBatch.DrawString(_font, label, new Vector2(box.X + 6, box.Y + 3), Theme.TextWhite * Alpha,
                0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private void DrawSeason6Button(SpriteBatch spriteBatch, Rectangle localRect, string text,
                                       bool hovered, Texture2D texture)
        {
            var rect = Translate(localRect);
            if (IsUsableTexture(texture))
                spriteBatch.Draw(texture, FitTexture(texture, rect), Color.White);
            else
                DrawFooterButton(spriteBatch, localRect, text, hovered);

            if (_font == null)
                return;

            float scale = 0.42f;
            Vector2 size = _font.MeasureString(text) * scale;
            Vector2 pos = new(rect.X + (rect.Width - size.X) / 2f, rect.Y + (rect.Height - size.Y) / 2f);
            spriteBatch.DrawString(_font, text, pos + Vector2.One, Color.Black * 0.55f,
                0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            spriteBatch.DrawString(_font, text, pos, Theme.TextWhite,
                0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        private void DrawCloseButton(SpriteBatch spriteBatch)
        {
            var rect = Translate(_closeButtonRect);
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            bool hovered = _closeHovered;

            // Hover glow
            if (hovered)
            {
                var glowRect = new Rectangle(rect.X - 3, rect.Y - 3, rect.Width + 6, rect.Height + 6);
                spriteBatch.Draw(pixel, glowRect, Theme.Danger * 0.3f);
            }

            // Button background - circular feel with rounded corners simulated
            Color bgColor = hovered ? new Color(180, 60, 50) : new Color(140, 50, 45);
            spriteBatch.Draw(pixel, rect, bgColor);

            // Highlight
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, 2),
                            hovered ? new Color(255, 120, 100) : new Color(200, 90, 80));

            // Border
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, 1), new Color(100, 30, 25));
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 1, rect.Width, 1), new Color(60, 20, 15));

            // X icon
            if (_font != null)
            {
                string text = "X";
                float scale = 0.5f;
                Vector2 size = _font.MeasureString(text) * scale;
                Vector2 pos = new(rect.X + (rect.Width - size.X) / 2, rect.Y + (rect.Height - size.Y) / 2);

                spriteBatch.DrawString(_font, text, pos + Vector2.One, Color.Black * 0.5f,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, text, pos, Color.White,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
        }

        private void DrawFooterButton(SpriteBatch spriteBatch, Rectangle rectLocal, string text, bool hovered)
        {
            var rect = Translate(rectLocal);
            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            // Hover glow
            if (hovered)
            {
                var glowRect = new Rectangle(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4);
                spriteBatch.Draw(pixel, glowRect, Theme.Accent * 0.3f);
            }

            // Button background
            Color bgTop = hovered ? Theme.BgLighter : Theme.BgLight;
            Color bgBottom = hovered ? Theme.BgMid : Theme.BgDark;
            UiDrawHelper.DrawVerticalGradient(spriteBatch, rect, bgTop, bgBottom);

            // Border
            Color borderTop = hovered ? Theme.Accent : Theme.BorderInner;
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, rect.Width, 1), borderTop);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Bottom - 1, rect.Width, 1), Theme.BorderOuter);
            spriteBatch.Draw(pixel, new Rectangle(rect.X, rect.Y, 1, rect.Height), borderTop * 0.7f);
            spriteBatch.Draw(pixel, new Rectangle(rect.Right - 1, rect.Y, 1, rect.Height), Theme.BorderOuter);

            // Inner highlight
            if (hovered)
            {
                spriteBatch.Draw(pixel, new Rectangle(rect.X + 1, rect.Y + 1, rect.Width - 2, 1), Theme.AccentBright * 0.3f);
            }

            // Text
            if (_font != null)
            {
                float scale = 0.55f;
                Vector2 size = _font.MeasureString(text) * scale;
                Vector2 pos = new(rect.X + (rect.Width - size.X) / 2, rect.Y + (rect.Height - size.Y) / 2);

                spriteBatch.DrawString(_font, text, pos + new Vector2(1, 1), Color.Black * 0.6f,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                spriteBatch.DrawString(_font, text, pos, hovered ? Theme.AccentBright : Theme.Accent,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            }
        }

        // Switch only the equipment pane. The backpack remains usable in both themes.
        private bool CanShowPets => _networkManager?.GetCharacterState()?.Class is
            CharacterClassNumber.DarkLord or CharacterClassNumber.LordEmperor;

        private Rectangle PetButton => Translate(new Rectangle(IsSeason6 ? 34 : 18, _closeButtonRect.Y, 72, 32));

        private Rectangle PetTab(byte slot)
        {
            Rectangle panel = Translate(_paperdollPanelRect);
            int half = panel.Width / 2;
            return new Rectangle(panel.X + (slot == 8 ? 0 : half) + 10, panel.Y + 10, half - 20, 36);
        }

        private bool HandlePetClick(Point point)
        {
            if ((_showPets || CanShowPets) && PetButton.Contains(point))
            {
                _showPets = !_showPets;
                if (_showPets)
                    _petSlot = EquippedPet(8) == null && EquippedPet(1) != null ? (byte)1 : (byte)8;
            }
            else if (_showPets && PetTab(8).Contains(point))
                _petSlot = 8;
            else if (_showPets && PetTab(1).Contains(point))
                _petSlot = 1;
            else
                return false;

            Scene?.SetMouseInputConsumed();
            SoundController.Instance.PlayBuffer("Sound/iButtonClick.wav");
            return true;
        }

        private InventoryItem EquippedPet(byte slot) =>
            _equippedItems.TryGetValue(slot, out var item) && item.Definition?.Group == 13 &&
            item.Definition.Id == (slot == 8 ? 4 : 5) ? item : null;

        private void DrawPetPanel(SpriteBatch sb)
        {
            Rectangle panel = Translate(_paperdollPanelRect);
            sb.Draw(GraphicsManager.Instance.Pixel, panel, Theme.BgDarkest);
            UiDrawHelper.DrawBorder(sb, panel, Theme.BorderOuter);
            Point point = PointerForHitTest(ToLayout(MuGame.Instance.UiMouseState.Position));

            void Tab(byte slot, string title)
            {
                Rectangle tab = PetTab(slot);
                OrnateWidgets.Button(sb, tab, title, new WidgetState(Hover: tab.Contains(point)), Alpha, 0.15f);
                if (_petSlot == slot)
                    sb.Draw(GraphicsManager.Instance.Pixel, new Rectangle(tab.X + 8, tab.Bottom + 3, tab.Width - 16, 2), OrnateStyle.Gold * Alpha);
            }

            Tab(8, "Dark Horse");
            Tab(1, "Dark Raven");
            var item = EquippedPet(_petSlot);
            var state = _networkManager?.GetCharacterState();
            var pet = GetPetInfo(item, _petSlot);
            if (pet == null || state == null)
            {
                OrnateDraw.TextCentered(sb, item == null ? "Not equipped" : "Waiting for pet information...", panel, 14f, OrnateStyle.TextMuted, Alpha);
                return;
            }

            Core.Utilities.ItemTooltip.SourceItemTooltip.CalcPetInfo(pet, state.TotalLeadership, state.TotalStrength);
            int rowHeight = (panel.Height - 64) / 6;
            Rectangle row = new(panel.X + 20, panel.Y + 56, panel.Width - 40, rowHeight);
            void Stat(string label, string value)
            {
                OrnateDraw.TextLeft(sb, label, row, 14f, OrnateStyle.TextMuted, Alpha);
                OrnateDraw.TextRight(sb, value, row, 14f, OrnateStyle.TextLight, Alpha);
                row.Y += rowHeight;
            }

            Stat("Level", pet.m_wLevel.ToString());
            Stat("Life", $"{pet.m_wLife} / 255");
            Stat("Experience", $"{pet.m_dwExp1:N0} / {pet.m_dwExp2:N0}");
            Stat("Base damage", $"{pet.m_wDamageMin} - {pet.m_wDamageMax}");
            Stat("Attack speed", pet.m_wAttackSpeed.ToString());
            Stat("Attack rating", pet.m_wAttackSuccess.ToString());
        }

        /// <summary>
        /// Event entry items used from the inventory (NewUIMyInventory.cpp): Armor of Guardsman (13,29) and the
        /// Chaos Castle free ticket (13,121) ask for the Chaos Castle opening state (0x91) and enter after the
        /// confirmation; the Devil Square / Blood Castle / Illusion Temple free tickets (13,46 / 13,47 / 13,61) show the
        /// opening state of their event.
        /// </summary>
        private bool TryUseEventTicket(InventoryItem item)
        {
            if (item?.Definition == null || item.Definition.Group != 13) return false;
            byte type = item.Definition.Id switch
            {
                29 or 121 => 4,
                46 => 1,
                47 => 2,
                61 => 5,
                _ => 0,
            };
            if (type == 0) return false;

            var state = _networkManager?.GetCharacterState();
            var service = _networkManager?.GetCharacterService();
            if (state == null || service == null) return true;

            if (type == 4 && !IsHeroInSafeZone(state))
            {
                RequestDialog.ShowInfo("You can only use this item in a safe zone.");
                return true;
            }

            byte slot = (byte)(InventorySlotOffsetConstant + item.GridPosition.Y * Columns + item.GridPosition.X);
            // OpenMU falls back to the definition with GameLevel == level when the character is out of range; levels start at 1.
            byte level = (byte)Math.Clamp(item.Details.Level, 1, 255);
            state.PendingEventTicket = (type, level, slot);
            _ = service.SendMiniGameOpeningStateRequestAsync(type, level);
            return true;
        }

        private static bool IsHeroInSafeZone(Core.Client.CharacterState state)
        {
            if (MuGame.Instance?.ActiveScene?.World is not WorldControl world || world.Terrain == null) return true;
            return world.Terrain.RequestTerrainFlag(state.PositionX, state.PositionY).HasFlag(Client.Data.ATT.TWFlags.SafeZone);
        }

        /// <summary>
        /// Dark Raven (13,5) and Dark Horse (13,4): level, experience and health from PetInfoResponse (0xA9),
        /// requested on hover like giPetManager::RequestPetInfo in the original client.
        /// </summary>
        /// <summary>
        /// giPetManager::RequestPetInfo (GIPetManager.cpp:258): asks the server for the Dark Horse / Dark Raven info (0xA9)
        /// and returns the received PET_INFO for the tooltip (RenderPetItemInfo), or null while it is not known yet.
        /// </summary>
        private Core.Utilities.ItemTooltip.SourcePetInfo GetPetInfo(InventoryItem item)
        {
            if (item == null) return null;
            byte slot = _hoveredEquipSlot >= 0
                ? (byte)_hoveredEquipSlot
                : (byte)(12 + item.GridPosition.Y * Columns + item.GridPosition.X);
            return GetPetInfo(item, slot);
        }

        private Core.Utilities.ItemTooltip.SourcePetInfo GetPetInfo(InventoryItem item, byte slot)
        {
            if (item?.Definition == null || item.Definition.Group != 13 || item.Definition.Id is not (4 or 5)) return null;
            var state = _networkManager?.GetCharacterState();
            if (state == null) return null;

            if (state.ShouldRequestPetInfo(0, slot))
                _ = _networkManager.GetCharacterService()?.SendPetInfoRequestAsync(item.Definition.Id == 5 ? (byte)0 : (byte)1, 0, slot);

            if (!state.TryGetPetInfo(0, slot, out var info)) return null;
            return new Core.Utilities.ItemTooltip.SourcePetInfo
            {
                m_dwPetType = item.Definition.Id == 5 ? Core.Utilities.ItemTooltip.SourcePetInfo.PET_TYPE_DARK_SPIRIT : Core.Utilities.ItemTooltip.SourcePetInfo.PET_TYPE_DARK_HORSE,
                m_wLevel = info.Level,
                m_dwExp1 = info.Experience,
                m_wLife = info.Health,
            };
        }

        private void AppendPetInfo(List<(string text, Color color)> lines, InventoryItem item)
        {
            if (item?.Definition == null || item.Definition.Group != 13 || item.Definition.Id is not (4 or 5)) return;
            byte slot = _hoveredEquipSlot >= 0
                ? (byte)_hoveredEquipSlot
                : (byte)(12 + item.GridPosition.Y * Columns + item.GridPosition.X);
            var state = _networkManager?.GetCharacterState();
            if (state == null) return;

            if (state.ShouldRequestPetInfo(0, slot))
                _ = _networkManager.GetCharacterService()?.SendPetInfoRequestAsync(item.Definition.Id == 5 ? (byte)0 : (byte)1, 0, slot);

            if (state.TryGetPetInfo(0, slot, out var info))
            {
                lines.Add(($"Pet Level: {info.Level}", new Color(255, 210, 120)));
                lines.Add(($"Pet Experience: {info.Experience:N0}", new Color(200, 200, 200)));
                lines.Add(($"Pet Life: {info.Health} / 255", info.Health < 77 ? new Color(255, 100, 100) : new Color(140, 230, 140)));
            }
        }

        private void DrawTooltip(SpriteBatch spriteBatch)
        {
            if (_pickedItem_renderer_item() != null || _hoveredItem == null || _font == null)
                return;

            var tooltipContext = new Core.Utilities.ItemTooltip.ItemTooltipContext
            {
                Type = Core.Utilities.ItemTooltip.ItemTooltipType.Inventory,
                NpcShopOpen = NpcShopControl.IsOpen,
                IsEquipped = _hoveredEquipSlot >= 0,
                PetInfo = GetPetInfo(_hoveredItem),
            };
            // Self repair (inventory repair button): TOOLTIP_TYPE_REPAIR -> RenderRepairInfo; otherwise RenderItemInfo.
            var lines = _isRepairMode && !NpcShopControl.IsOpen
                ? ItemUiHelper.BuildRepairTooltipLines(_hoveredItem, npcRepairShop: false, tooltipContext)
                : ItemUiHelper.BuildTooltipLines(_hoveredItem, tooltipContext);
            if (lines.Count == 0)
                return;
            if (_isRepairMode || NpcShopControl.IsOpen)
            {
                // Prices and repair costs are part of the original tooltip rows.
            }
            else if (_hoveredEquipSlot < 0 && OwnPlayerShopEditor != null)
            {
                lines.Add(("Right-click or drag: add to personal shop", Theme.TextGold));
            }
            byte tooltipSlot = (byte)(_hoveredEquipSlot >= 0
                ? _hoveredEquipSlot
                : InventorySlotOffsetConstant + _hoveredItem.GridPosition.Y * Columns + _hoveredItem.GridPosition.X);
            if (_networkManager?.GetCharacterState()?.TryGetItemExpiration(tooltipSlot, out DateTime expiresAt) == true)
            {
                string expirationText = expiresAt <= DateTime.UtcNow
                    ? "Expired"
                    : $"Expires: {expiresAt.ToLocalTime():yyyy-MM-dd HH:mm}";
                lines.Add((expirationText, Theme.TextGold));
            }
            const float scale = 0.37f;
            const int lineSpacing = 3;
            const int paddingX = 10;
            const int paddingY = 9;

            // Calculate tooltip size
            int maxWidth = 0;
            int totalHeight = 0;

            foreach (var (text, _) in lines)
            {
                Vector2 sz = _font.MeasureString(text) * scale;
                maxWidth = Math.Max(maxWidth, (int)MathF.Ceiling(sz.X));
                totalHeight += (int)MathF.Ceiling(sz.Y) + lineSpacing;
            }

            // Add separator after the first line
            totalHeight += 6;

            int tooltipWidth = maxWidth + paddingX * 2;
            int tooltipHeight = totalHeight + paddingY * 2;

            Point mousePosition = MuGame.Instance.UiMouseState.Position;

            // Hovered item position
            Rectangle hoveredItemRect;
            if (_hoveredEquipSlot >= 0 && _equipSlots.TryGetValue((byte)_hoveredEquipSlot, out var layout))
            {
                hoveredItemRect = Translate(layout.Rect);
            }
            else
            {
                Point gridTopLeft = Translate(_gridRect).Location;
                hoveredItemRect = new Rectangle(
                    gridTopLeft.X + _hoveredItem.GridPosition.X * INVENTORY_SQUARE_WIDTH,
                    gridTopLeft.Y + (_hoveredItem.GridPosition.Y - FirstRow) * INVENTORY_SQUARE_HEIGHT,
                    _hoveredItem.Definition.Width * INVENTORY_SQUARE_WIDTH,
                    _hoveredItem.Definition.Height * INVENTORY_SQUARE_HEIGHT);
            }

            // The tooltip is drawn at full size outside the scaled window.
            hoveredItemRect = ToScreen(hoveredItemRect);

            if (!IsSeason6)
            {
                Color rarity = _hoveredItem.Details.IsExcellent ? Theme.GlowExcellent :
                               _hoveredItem.Details.IsAncient ? Theme.GlowAncient :
                               _hoveredItem.Details.Level >= 7 ? OrnateStyle.Gold :
                               OrnateStyle.TextLight;
                OrnateItemUi.Tooltip(spriteBatch, lines, rarity, hoveredItemRect, mousePosition);
                return;
            }

            // Tooltip positioning
            Rectangle tooltipRect = new(mousePosition.X + 16, mousePosition.Y + 16, tooltipWidth, tooltipHeight);
            Rectangle screenBounds = new(0, 0, UiScaler.VirtualSize.X, UiScaler.VirtualSize.Y);

            // Avoid overlapping the item
            if (tooltipRect.Intersects(hoveredItemRect))
            {
                // Try left side
                tooltipRect.X = hoveredItemRect.X - tooltipWidth - 8;
                tooltipRect.Y = hoveredItemRect.Y;

                if (tooltipRect.X < 10 || tooltipRect.Intersects(hoveredItemRect))
                {
                    // Try above
                    tooltipRect.X = hoveredItemRect.X;
                    tooltipRect.Y = hoveredItemRect.Y - tooltipHeight - 8;

                    if (tooltipRect.Y < 10)
                    {
                        // Under the item
                        tooltipRect.X = hoveredItemRect.X;
                        tooltipRect.Y = hoveredItemRect.Bottom + 8;
                    }
                }
            }

            // Clamp to screen bounds
            tooltipRect.X = Math.Clamp(tooltipRect.X, 10, screenBounds.Right - tooltipRect.Width - 10);
            tooltipRect.Y = Math.Clamp(tooltipRect.Y, 10, screenBounds.Bottom - tooltipRect.Height - 10);

            var pixel = GraphicsManager.Instance.Pixel;
            if (pixel == null) return;

            // ═══════════════════════════════════════════════════════════
            // TOOLTIP BACKGROUND
            // ═══════════════════════════════════════════════════════════

            // Drop shadow
            var shadowRect = new Rectangle(tooltipRect.X + 4, tooltipRect.Y + 4, tooltipRect.Width, tooltipRect.Height);
            spriteBatch.Draw(pixel, shadowRect, Color.Black * 0.5f);

            // Main background
            UiDrawHelper.DrawVerticalGradient(spriteBatch, tooltipRect, new Color(20, 24, 32, 252), new Color(12, 14, 18, 254));

            // Border color based on item rarity
            bool isExcellent = _hoveredItem.Details.IsExcellent;
            bool isAncient = _hoveredItem.Details.IsAncient;
            bool isHighLevel = _hoveredItem.Details.Level >= 7;

            Color borderColor = isExcellent ? Theme.GlowExcellent :
                                isAncient ? Theme.GlowAncient :
                                isHighLevel ? Theme.Accent :
                                Theme.TextWhite;

            // Uniform border all around
            const int borderThickness = 2;
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X, tooltipRect.Y, tooltipRect.Width, borderThickness), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X, tooltipRect.Bottom - borderThickness, tooltipRect.Width, borderThickness), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X, tooltipRect.Y, borderThickness, tooltipRect.Height), borderColor);
            spriteBatch.Draw(pixel, new Rectangle(tooltipRect.Right - borderThickness, tooltipRect.Y, borderThickness, tooltipRect.Height), borderColor);

            // ═══════════════════════════════════════════════════════════
            // TOOLTIP TEXT
            // ═══════════════════════════════════════════════════════════

            int textY = tooltipRect.Y + paddingY;
            bool isFirstLine = true;

            for (int row = 0; row < lines.Count; row++)
            {
                var (text, color) = lines[row];
                Vector2 textSize = _font.MeasureString(text) * scale;
                int textX = tooltipRect.X + (tooltipRect.Width - (int)textSize.X) / 2;

                // Shadow
                spriteBatch.DrawString(_font, text, new Vector2(textX + 1, textY + 1), Color.Black * 0.7f,
                                       0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                // Text
                Color lineColor = color;
                ItemUiHelper.DrawTooltipRow(spriteBatch, _font, lines, row, text, new Vector2(textX, textY), lineColor, scale,
                    new Rectangle(tooltipRect.X + 4, textY, tooltipRect.Width - 8, (int)MathF.Ceiling(textSize.Y)));

                textY += (int)textSize.Y + lineSpacing;

                // Separator after item name
                if (isFirstLine)
                {
                    textY += 2;
                    spriteBatch.Draw(pixel, new Rectangle(tooltipRect.X + 8, textY, tooltipRect.Width - 16, 1), borderColor * 0.3f);
                    textY += 4;
                    isFirstLine = false;
                }
            }
        }

        private Rectangle Translate(Rectangle rect)
        {
            return new Rectangle(LayoutRectangle.X + rect.X, LayoutRectangle.Y + rect.Y, rect.Width, rect.Height);
        }

        private void ReleasePickedItem()
        {
            _pickedItemRenderer.ReleaseItem();
            ResetPickedState();
        }

        private void ResetPickedState()
        {
            _pickedItemOriginalGrid = new Point(-1, -1);
            _pickedFromEquipSlot = -1;
            _itemDragMoved = false;
            _touchPickupStarted = -1;
        }

        private bool IsMouseOverGrid()
        {
            Point mousePos = ToLayout(MuGame.Instance.UiMouseState.Position);
            Rectangle gridScreenRect = Translate(_gridRect);

            return gridScreenRect.Contains(PointerForHitTest(mousePos));
        }

        private bool IsMouseOverDragArea()
        {
            Point mousePos = ToLayout(MuGame.Instance.UiMouseState.Position);
            return Translate(_headerRect).Contains(PointerForHitTest(mousePos));
        }

        private Point GetSlotAtScreenPosition(Point screenPos)
        {
            Point slot = ItemGridRenderHelper.GetSlotAtScreenPosition(LayoutRectangle, _gridRect, Columns, PageRows,
                INVENTORY_SQUARE_WIDTH, INVENTORY_SQUARE_HEIGHT, screenPos);
            return slot.X < 0 ? slot : new Point(slot.X, slot.Y + FirstRow);
        }

        /// <summary>
        /// The free equipment slot under the mouse, for items dropped from another window (vault, chaos machine),
        /// or -1. Whether the item may be worn there is decided by the server.
        /// </summary>
        internal int GetFreeEquipSlotAtScreenPosition(Point screenPos)
        {
            if (!Visible) return -1;
            int slot = GetEquipSlotAtScreenPosition(ToLayout(screenPos));
            return slot >= 0 && !_equippedItems.ContainsKey((byte)slot) ? slot : -1;
        }

        private bool TryUseFruit(InventoryItem item)
        {
            if (item.Definition is not { Group: 13, Id: 15 } ||
                _networkManager?.GetCharacterService() is not { } service)
                return false;

            var keyboard = MuGame.Instance.Keyboard;
            bool remove = keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift);
            byte slot = (byte)(InventorySlotOffsetConstant + item.GridPosition.Y * Columns + item.GridPosition.X);

            void UseFruit()
            {
                var inventory = _networkManager.GetCharacterState().GetInventoryItems();
                if (!inventory.TryGetValue(slot, out var current) || !current.AsSpan().SequenceEqual(item.RawData))
                    return;

                SoundController.Instance.PlayBuffer("Sound/pEatApple.wav");
                _ = service.SendConsumeItemRequestAsync(slot, fruitUsage: remove ? FruitUsage.RemovePoints : FruitUsage.AddPoints);
            }

            if (remove)
            {
                RequestDialog.Show("Use this fruit to remove stat points?", onAccept: UseFruit,
                    acceptText: "Remove", rejectText: "Cancel");
            }
            else
            {
                UseFruit();
            }
            return true;
        }

        private int GetEquipSlotAtScreenPosition(Point screenPos)
        {
            if (_showPets) return -1;
            foreach (var layout in _equipSlots.Values)
            {
                var slotRect = Translate(layout.Rect);
                if (slotRect.Contains(screenPos))
                {
                    return layout.Slot;
                }
            }
            return -1;
        }
    }
}
