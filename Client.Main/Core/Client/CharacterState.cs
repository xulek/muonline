using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets;
using MUnique.OpenMU.Network.Packets.ServerToClient;
using Client.Main.Core.Utilities;

namespace Client.Main.Core.Client
{
    /// <summary>
    /// Represents the state of a learned skill, including its ID, level, and display values.
    /// </summary>
    public class SkillEntryState
    {
        /// <summary>
        /// Gets or sets the unique identifier of the skill.
        /// </summary>
        public ushort SkillId { get; set; }
        /// <summary>
        /// Gets or sets the current level of the skill.
        /// </summary>
        public byte SkillLevel { get; set; }
        /// <summary>
        /// Gets or sets the current display value of the skill, if applicable.
        /// This could represent a percentage or a numerical value shown to the player.
        /// </summary>
        public float? DisplayValue { get; set; }
        /// <summary>
        /// Gets or sets the next display value of the skill, often shown in tooltips to indicate the value after leveling up.
        /// </summary>
        public float? NextDisplayValue { get; set; }
    }

    /// <summary>
    /// Represents an active buff/effect on the character.
    /// </summary>
    public class ActiveBuffState
    {
        /// <summary>
        /// Gets or sets the effect ID (from MagicEffectStatus packet).
        /// </summary>
        public byte EffectId { get; set; }

        /// <summary>
        /// Gets or sets the raw player ID this effect is active on.
        /// </summary>
        public ushort PlayerIdRaw { get; set; }

        /// <summary>
        /// Gets or sets the masked player ID (ID &amp; 0x7FFF).
        /// </summary>
        public ushort PlayerIdMasked { get; set; }

        /// <summary>
        /// Gets or sets when this effect was activated.
        /// </summary>
        public DateTime ActivatedAt { get; set; } = DateTime.UtcNow;

        public string Name { get; set; } = string.Empty;

        public string ValueText { get; set; } = string.Empty;

        public TimeSpan? Duration { get; set; }

        public DateTime? ExpiresAt { get; set; }

        /// <summary>
        /// The duration was sent by the server (item effects): the buff may expire locally. Otherwise it is an
        /// estimate for display only and the buff stays until the server ends it.
        /// </summary>
        public bool DurationFromServer { get; set; }

        public TimeSpan? GetRemainingTime(DateTime now)
        {
            if (!ExpiresAt.HasValue)
                return null;

            var remaining = ExpiresAt.Value - now;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Holds the state of the currently logged-in character, including basic info, stats, inventory, and skills.
    /// This class is responsible for tracking and updating the character's attributes as received from the server.
    /// </summary>
    public class CharacterState
    {
        private readonly ILogger<CharacterState> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="CharacterState"/> class.
        /// </summary>
        /// <param name="loggerFactory">The logger factory for creating a logger.</param>
        public CharacterState(ILoggerFactory loggerFactory)
        {
            _logger = loggerFactory.CreateLogger<CharacterState>();
        }

        // Basic Character Information
        public string Name { get; set; } = "???";
        public ushort Id { get; set; } = 0xFFFF;
        public bool IsInGame { get; set; } = false;
        public CharacterClassNumber Class { get; set; } = CharacterClassNumber.DarkWizard;
        public CharacterStatus Status { get; set; } = CharacterStatus.Normal;
        public CharacterHeroState HeroState { get; set; } = CharacterHeroState.Normal;

        // Level and Experience Information
        public ushort Level { get; set; } = 1;
        public ulong Experience { get; set; } = 0;
        public ulong ExperienceForNextLevel { get; set; } = 1;
        public ushort LevelUpPoints { get; set; } = 0;
        public ushort MasterLevel { get; set; } = 0;
        public ulong MasterExperience { get; set; } = 0;
        public ulong MasterExperienceForNextLevel { get; set; } = 1;
        public ushort MasterLevelUpPoints { get; set; } = 0;

        // Position and Map Information
        public byte PositionX { get; set; } = 0;
        public byte PositionY { get; set; } = 0;
        public ushort MapId { get; set; } = 0;
        public byte Direction { get; set; } = 0; // Default direction, e.g., West

        /// <summary>
        /// True while teleport skill is in progress (hero hidden, movement blocked until server responds).
        /// </summary>
        public bool IsTeleporting { get; private set; } = false;

        public void BeginTeleport()
        {
            IsTeleporting = true;
        }

        public void EndTeleport()
        {
            IsTeleporting = false;
        }

        /// <summary>
        /// Last area skill cast point (client-side), used as fallback for VFX positioning
        /// when the server animation packet doesn't include coordinates.
        /// </summary>
        public ushort LastAreaSkillId { get; set; } = 0;
        public byte LastAreaSkillTargetX { get; set; } = 0;
        public byte LastAreaSkillTargetY { get; set; } = 0;
        public ushort LastAreaSkillTargetId { get; set; } = 0;
        public byte LastAreaSkillAnimationCounter { get; set; } = 0;
        public double LastAreaSkillSentAtMs { get; set; } = 0;

        public ushort GetRecentAreaSkillTarget(ushort skillId, double nowMs)
        {
            double elapsedMs = nowMs - LastAreaSkillSentAtMs;
            return LastAreaSkillId == skillId && elapsedMs >= 0 && elapsedMs <= 1500
                ? LastAreaSkillTargetId : (ushort)0;
        }

        // Core Stats (HP, Mana, SD, AG)
        public uint CurrentHealth { get; set; } = 0;
        public uint MaximumHealth { get; set; } = 1;
        public uint CurrentShield { get; set; } = 0;
        public uint MaximumShield { get; set; } = 0;
        public uint CurrentMana { get; set; } = 0;
        public uint MaximumMana { get; set; } = 1;
        public uint CurrentAbility { get; set; } = 0;
        public uint MaximumAbility { get; set; } = 0;

        // Base Stats (Strength, Agility, Vitality, Energy, Leadership)
        public ushort Strength { get; set; } = 0;
        public ushort Agility { get; set; } = 0;
        public ushort Vitality { get; set; } = 0;
        public ushort Energy { get; set; } = 0;
        public ushort Leadership { get; set; } = 0;

        // Fruit points reported by CharacterInformation (F3/03).
        public ushort UsedFruitPoints { get; private set; } = 0;
        public ushort MaxFruitPoints { get; private set; } = 0;
        public ushort UsedNegativeFruitPoints { get; private set; } = 0;
        public ushort MaxNegativeFruitPoints { get; private set; } = 0;
        public ushort? Resets { get; internal set; }

        // Combat speeds (provided by server, Season 6)
        public ushort AttackSpeed { get; private set; } = 0;
        public ushort MagicSpeed { get; private set; } = 0;
        public ushort MaximumAttackSpeed { get; private set; } = 0;

        // Inventory and Money
        private volatile ConcurrentDictionary<byte, byte[]> _inventoryItems = new();
        private readonly ConcurrentDictionary<byte, DateTime> _itemExpirations = new();
        internal void ClearItemExpirations() => _itemExpirations.Clear();
        internal void SetItemExpiration(byte slot, DateTime expiresAtUtc) => _itemExpirations[slot] = expiresAtUtc;
        public bool TryGetItemExpiration(byte slot, out DateTime expiresAtUtc) => _itemExpirations.TryGetValue(slot, out expiresAtUtc);
        public byte InventoryExpansionState { get; set; } = 0;
        public uint InventoryZen { get; set; } = 0;
        public event Action MoneyChanged;
        private byte? _pendingSellSlot;

        // NPC Shop items
        private readonly ConcurrentDictionary<byte, byte[]> _shopItems = new();
        public event Action ShopItemsChanged;
        private readonly ConcurrentDictionary<byte, byte[]> _vaultItems = new();
        private readonly ConcurrentDictionary<byte, byte[]> _chaosMachineItems = new();

        // Last interacted NPC (for repair mode detection)
        public ushort LastNpcNetworkId { get; set; } = 0;
        public ushort LastNpcTypeNumber { get; set; } = 0;
        public event Action VaultItemsChanged;
        public event Action ChaosMachineItemsChanged;
        public sealed record ChaosCraftingPreview(byte MixType, byte SuccessRate, uint Price);

        private volatile ChaosCraftingPreview _craftingPreview;
        public ChaosCraftingPreview CraftingPreview => _craftingPreview;

        // Legacy quest state (A0/A1/A2/A3/A4) - used for class change quests (Sebina/Marlon/Devin)
        private readonly object _legacyQuestStateLock = new();
        private readonly byte[] _legacyQuestStateBytes = new byte[2];
        public bool HasLegacyQuestStateList { get; private set; }
        public event Action LegacyQuestStateChanged;

        public LegacyQuestState GetLegacyQuestState(byte questIndex)
        {
            lock (_legacyQuestStateLock)
            {
                int group = questIndex / 4;
                int offset = (questIndex % 4) * 2;
                if (group < 0 || group >= _legacyQuestStateBytes.Length)
                {
                    return LegacyQuestState.Undefined;
                }

                return (LegacyQuestState)((_legacyQuestStateBytes[group] >> offset) & 0x03);
            }
        }

        public void SetLegacyQuestStates(LegacyQuestStateList list)
        {
            if (list.Equals(default(LegacyQuestStateList)))
            {
                return;
            }

            lock (_legacyQuestStateLock)
            {
                _legacyQuestStateBytes[0] = PackLegacyQuestGroup(
                    list.ScrollOfEmperorState,
                    list.ThreeTreasuresOfMuState,
                    list.GainHeroStatusState,
                    list.SecretOfDarkStoneState);

                _legacyQuestStateBytes[1] = PackLegacyQuestGroup(
                    list.CertificateOfStrengthState,
                    list.InfiltrationOfBarrackState,
                    list.InfiltrationOfRefugeState,
                    list.UnusedQuestState);

                HasLegacyQuestStateList = true;
            }

            LegacyQuestStateChanged?.Invoke();
        }

        public void UpdateLegacyQuestStateGroup(byte questIndex, byte packedStates)
        {
            lock (_legacyQuestStateLock)
            {
                int group = questIndex / 4;
                if (group < 0 || group >= _legacyQuestStateBytes.Length)
                {
                    return;
                }

                _legacyQuestStateBytes[group] = packedStates;
                HasLegacyQuestStateList = true;
            }

            LegacyQuestStateChanged?.Invoke();
        }

        private static byte PackLegacyQuestGroup(LegacyQuestState q0, LegacyQuestState q1, LegacyQuestState q2, LegacyQuestState q3)
        {
            return (byte)(
                ((byte)q0 & 0x03) |
                (((byte)q1 & 0x03) << 2) |
                (((byte)q2 & 0x03) << 4) |
                (((byte)q3 & 0x03) << 6));
        }

        // Trade State
        private volatile bool _isTradeActive;
        private ushort _tradePartnerId;
        private string _tradePartnerName = string.Empty;
        private ushort _tradePartnerLevel;
        private string _tradePartnerGuild = string.Empty;
        private readonly ConcurrentDictionary<byte, byte[]> _tradePartnerItems = new();
        private uint _tradePartnerMoney;
        private readonly ConcurrentDictionary<byte, byte[]> _myTradeItems = new();
        private uint _myTradeMoney;
        private MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState _myButtonState;
        private MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState _partnerButtonState;

        public event Action TradeWindowOpened;
        public event Action<TradeFinished.TradeResult> TradeFinished;
        public event Action TradeItemsChanged;
        public event Action TradeMoneyChanged;
        public event Action TradeButtonStateChanged;

        // Duel State
        public enum DuelPlayerType
        {
            Hero = 0,
            Enemy = 1,
        }

        private sealed class DuelPlayerInfo
        {
            public ushort Id;
            public string Name = string.Empty;
            public int Score;
            public float HpRate;
            public float SdRate;
        }

        private sealed class DuelChannelInfo
        {
            public bool Enabled;
            public bool Joinable;
            public string Player1Name = string.Empty;
            public string Player2Name = string.Empty;
        }

        private readonly object _duelLock = new();
        private bool _isDuelActive;
        private bool _isPetDuelActive;
        private readonly DuelPlayerInfo[] _duelPlayers = new DuelPlayerInfo[] { new DuelPlayerInfo(), new DuelPlayerInfo() };
        private readonly DuelChannelInfo[] _duelChannels = new DuelChannelInfo[] { new DuelChannelInfo(), new DuelChannelInfo(), new DuelChannelInfo(), new DuelChannelInfo() };
        private int _currentDuelChannel = -1;
        private bool _duelFightersRegenerated;
        private readonly List<string> _duelWatchUserList = new();

        public event Action DuelStateChanged;
        public event Action DuelChannelsChanged;
        public event Action DuelWatchUsersChanged;

        // Constants for Item Data Parsing (based on ItemSerializer.cs, Season 6 assumed)
        private const byte LuckFlagBit = 4;
        private const byte SkillFlagBit = 128;
        private const byte LevelMask = 0x78;
        private const byte LevelShift = 3;
        private const byte OptionLevelMask = 0x03;
        private const byte Option3rdBitShift = 4; // For the 3rd option level bit in ExcByte
        private const byte Option3rdBitMask = 0x40; // The 3rd option level bit in ExcByte
        private const byte GuardianOptionFlag = 0x08; // In Item Group Byte
        private const byte AncientBonusLevelMask = 0b1100;
        private const byte AncientBonusLevelShift = 2;
        private const byte AncientDiscriminatorMask = 0b0011;

        // Excellent Option Bits (in ExcByte)
        private const byte ExcManaInc = 0b0000_0001;
        private const byte ExcLifeInc = 0b0000_0010;
        private const byte ExcDmgInc = 0b0000_0100;
        private const byte ExcSpeedInc = 0b0000_1000;
        private const byte ExcRateInc = 0b0001_0000;
        private const byte ExcZenInc = 0b0010_0000;

        // Skills
        private readonly ConcurrentDictionary<ushort, SkillEntryState> _skillList = new();
        private volatile bool _darkRavenEquipped;

        // Active Buffs/Effects
        private readonly ConcurrentDictionary<(byte EffectId, ushort PlayerIdMasked), ActiveBuffState> _activeBuffs = new();
        public event Action ActiveBuffsChanged;

        // --- Update Methods ---

        public uint CurrentHp => CurrentHealth;
        public uint MaxHp => MaximumHealth;
        public uint CurrentMp => CurrentMana;
        public uint MaxMp => MaximumMana;

        public event Action<uint, uint> HealthChanged; // (current, max)
        public event Action<uint, uint> ManaChanged;
        public event Action AttackSpeedsChanged;

        public ushort AddedStrength { get; set; } = 0;
        public ushort AddedAgility { get; set; } = 0;
        public ushort AddedVitality { get; set; } = 0;
        public ushort AddedEnergy { get; set; } = 0;
        public ushort AddedLeadership { get; set; } = 0;

        public ushort TotalStrength => (ushort)(Strength + AddedStrength);
        public ushort TotalAgility => (ushort)(Agility + AddedAgility);
        public ushort TotalVitality => (ushort)(Vitality + AddedVitality);
        public ushort TotalEnergy => (ushort)(Energy + AddedEnergy);
        public ushort TotalLeadership => (ushort)(Leadership + AddedLeadership);

        public event Action InventoryChanged;
        public event Action EquipmentChanged; // Raised only when slots 0-11 change

        private byte[] _pendingPickedItem;
        internal sealed record StorageMove(ItemStorageKind Source, byte From, ItemStorageKind Target, byte To)
        {
            public long StartedAt { get; } = Environment.TickCount64;
            public bool IsShop => Source == ItemStorageKind.PlayerShop || Target == ItemStorageKind.PlayerShop;
            public ItemStorageKind ExternalStorage => Source == ItemStorageKind.Inventory ? Target : Source;
            public bool IsExternal => !IsShop && ExternalStorage != ItemStorageKind.Inventory;
            public bool IsMix => IsExternal && ExternalStorage is not (ItemStorageKind.Vault or ItemStorageKind.Trade);
        }

        private sealed record ShopPrice(byte From, byte To, uint Price)
        {
            public long StartedAt { get; } = Environment.TickCount64;
        }

        // A rejection contains no coordinates. Keep exactly one outstanding move across all storages.
        private readonly object _playerShopMoveLock = new();
        private volatile ShopPrice _pendingPlayerShopPrice;
        private volatile StorageMove _pendingMove;
        private volatile bool _invalidInventory;
        public bool IsStorageMovePending => _pendingMove != null || _invalidInventory || IsPlayerShopPricePending;
        internal StorageMove PendingStorageMove => _pendingMove;
        public bool InventoryRefreshRequired => _invalidInventory ||
            (_pendingMove is { } move && Environment.TickCount64 - move.StartedAt >= 1200) ||
            (_pendingPlayerShopPrice is { } price && Environment.TickCount64 - price.StartedAt >= 1200);

        internal void RequireInventoryRefresh() => _invalidInventory = true;

        /// <summary>
        /// Gets the raw ID of the item currently being picked up, if any.
        /// </summary>
        public ushort? PendingPickupRawId { get; private set; }

        /// <summary>
        /// Gets the inventory slot that has a pending move (item being transferred somewhere).
        /// Used to hide items that are being moved to vault/trade.
        /// </summary>
        public byte? PendingMoveFromSlot => _pendingMove is { Source: ItemStorageKind.Inventory } move ? move.From : null;

        /// <summary>
        /// Sets the raw ID of the item currently being picked up.
        /// </summary>
        public void SetPendingPickupRawId(ushort rawId) => PendingPickupRawId = rawId;

        /// <summary>
        /// Clears the stored raw ID of the item pickup attempt.
        /// </summary>
        public void ClearPendingPickupRawId() => PendingPickupRawId = null;

        /// <summary>
        /// Stores item data temporarily before a pickup attempt.
        /// </summary>
        public void StashPickedItem(byte[] rawItemData)
        {
            _pendingPickedItem = rawItemData;
            if (_logger.IsEnabled(LogLevel.Trace))
                _logger.LogTrace("Stashed item data for pending pickup: {ItemDataHex}", Convert.ToHexString(rawItemData ?? Array.Empty<byte>()));
        }

        /// <summary>
        /// Commits the stashed item to the specified inventory slot.
        /// Clears the stash on success.
        /// </summary>
        public bool CommitStashedItem(byte slot)
        {
            if (_pendingPickedItem == null)
            {
                _logger.LogWarning("CommitStashedItem called for slot {Slot}, but no item was stashed.", slot);
                return false;
            }

            AddOrUpdateInventoryItem(slot, _pendingPickedItem);
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Committed stashed item '{ItemName}' to slot {Slot}.", ItemDatabase.GetItemName(_pendingPickedItem) ?? "Unknown Item", slot);
            _pendingPickedItem = null; // Clear after successful commit
            return true;
        }

        /// <summary>
        /// Clears any stashed item data. Call this if a pickup attempt definitively fails.
        /// </summary>
        public void ClearPendingPickedItem()
        {
            if (_pendingPickedItem != null)
            {
                _logger.LogTrace("Cleared stashed pending picked item.");
                _pendingPickedItem = null;
            }
        }

        // ─────────────── Daily gameplay state (vault lock, pets, summons, key configuration) ───────────────

        /// <summary>
        /// Event ticket used from the inventory while waiting for MiniGameOpeningState (0x91):
        /// (mini game type, item level, inventory slot). Original: g_pMyInventory->SetStandbyItemKey.
        /// </summary>
        public (byte Type, byte Level, byte Slot)? PendingEventTicket { get; set; }

#nullable enable annotations
        /// <summary>MiniGameOpeningState (0x91): (mini game type, minutes until opening, participants).</summary>
        public event Action<byte, int, byte>? MiniGameOpeningStateReceived;
        public void RaiseMiniGameOpeningState(byte type, int minutes, byte users) => MiniGameOpeningStateReceived?.Invoke(type, minutes, users);

        /// <summary>VaultProtectionInformation (0x83) state: 0 unprotected, 1 locked, 10-13 results, 12 unlocked.</summary>
        public byte VaultProtectionState { get; private set; }
        public event Action<byte>? VaultProtectionChanged;
#nullable restore annotations

        public void SetVaultProtectionState(byte state)
        {
            VaultProtectionState = state;
            VaultProtectionChanged?.Invoke(state);
        }

        /// <summary>Health of the own summoned monster in percent (0xF3/0x20), null when there is none.</summary>
        public byte? SummonHealthPercent { get; set; }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<(byte Storage, byte Slot), (byte Level, uint Experience, byte Health)> _petInfos = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(byte Storage, byte Slot), DateTime> _petInfoRequests = new();

        /// <summary>PetInfoResponse (0xA9): Dark Horse / Dark Raven level, experience and health of an item.</summary>
        public void SetPetInfo(byte storage, byte slot, byte level, uint experience, byte health)
        {
            // OpenMU announces a level-up under InventoryPetSlot, but the equipped
            // item still occupies the same inventory slot as a normal A9 response.
            if (storage == 0xFE) storage = 0;
            _petInfos[(storage, slot)] = (level, experience, health);
        }

        public bool TryGetPetInfo(byte storage, byte slot, out (byte Level, uint Experience, byte Health) info)
            => _petInfos.TryGetValue((storage, slot), out info);

        /// <summary>True when the pet info of the slot should be requested (at most every 5 seconds per slot).</summary>
        public bool ShouldRequestPetInfo(byte storage, byte slot)
        {
            var now = DateTime.UtcNow;
            if (_petInfoRequests.TryGetValue((storage, slot), out var last) && now - last < TimeSpan.FromSeconds(5))
                return false;
            _petInfoRequests[(storage, slot)] = now;
            return true;
        }

        // The server identifies pet details by slot, not by the individual pet.
        private void InvalidateInventoryPet(byte slot)
        {
            _petInfos.TryRemove((0, slot), out _);
            _petInfoRequests.TryRemove((0, slot), out _);
        }

#nullable enable annotations
        /// <summary>Key configuration stored on the server (0xF3/0x30), null until received.</summary>
        public KeyConfiguration? ServerKeyConfiguration { get; private set; }
        public event Action<KeyConfiguration>? KeyConfigurationReceived;
#nullable restore annotations

        public void SetServerKeyConfiguration(KeyConfiguration configuration)
        {
            ServerKeyConfiguration = configuration;
            KeyConfigurationReceived?.Invoke(configuration);
        }

        internal volatile ushort[] PlayerShopCurrencies = Array.Empty<ushort>();
        public bool IsPlayerShopOpen { get; private set; }
        public event Action<bool> PlayerShopOpenChanged;

        /// <summary>Titles of the open personal shops in scope (own shop included).</summary>
        public PlayerShopTitleRegistry PlayerShopTitles { get; } = new();

        /// <summary>Title sent with the last shop open request; shown above the hero once the server confirms.</summary>
        public string PendingPlayerShopTitle { get; set; }

        public void SetPlayerShopOpen(bool value)
        {
            if (IsPlayerShopOpen == value) return;
            IsPlayerShopOpen = value;
            if (value)
                PlayerShopTitles.Set(Id, PendingPlayerShopTitle);
            else
                PlayerShopTitles.Remove(Id);
            PlayerShopOpenChanged?.Invoke(value);
        }

        public event Action<byte, byte, uint, bool> PlayerShopPriceResult;
        public event Action<byte, byte, bool> PlayerShopMoveResult;

        public void NotifyPlayerShopMoveResult(byte fromSlot, byte toSlot, bool success)
            => PlayerShopMoveResult?.Invoke(fromSlot, toSlot, success);
        public bool IsPlayerShopPricePending => _pendingPlayerShopPrice != null;

        public bool TryBeginPlayerShopPrice(byte fromSlot, byte toSlot, uint price)
        {
            lock (_playerShopMoveLock)
            {
                if (IsPlayerShopOpen || price == 0 || price > int.MaxValue || fromSlot < 12 || fromSlot >= 236 ||
                    toSlot < 204 || toSlot >= 236 || IsStorageMovePending || !_inventoryItems.ContainsKey(fromSlot)) return false;
                _pendingPlayerShopPrice = new ShopPrice(fromSlot, toSlot, price);
                return true;
            }
        }

        public bool CompletePlayerShopPrice(byte sourceSlot, bool success)
        {
            ShopPrice pending;
            lock (_playerShopMoveLock)
            {
                pending = _pendingPlayerShopPrice;
                if (pending == null || pending.From != sourceSlot) return false;
                _pendingPlayerShopPrice = null;
            }
            PlayerShopPriceResult?.Invoke(pending.From, pending.To, pending.Price, success);
            return true;
        }

        public bool IsPlayerShopMovePending => _pendingMove?.IsShop == true;

        public bool TryBeginPlayerShopMove(byte fromSlot, byte toSlot)
            => fromSlot >= 12 && toSlot >= 12 && (fromSlot >= 204 || toSlot >= 204) &&
                TryBeginStorageMove(fromSlot >= 204 ? ItemStorageKind.PlayerShop : ItemStorageKind.Inventory, fromSlot,
                toSlot >= 204 ? ItemStorageKind.PlayerShop : ItemStorageKind.Inventory, toSlot);

        public bool TryFinishPlayerShopMove(byte? targetSlot, out byte fromSlot)
        {
            lock (_playerShopMoveLock)
            {
                if (_pendingMove is not { IsShop: true } move || (targetSlot.HasValue && move.To != targetSlot.Value))
                {
                    fromSlot = 0;
                    return false;
                }
                fromSlot = move.From;
                _pendingMove = null;
                return true;
            }
        }

        public bool TryBeginStorageMove(ItemStorageKind source, byte from, ItemStorageKind target, byte to)
        {
            lock (_playerShopMoveLock)
            {
                if (IsStorageMovePending || !IsStorageSlot(source, from) || !IsStorageSlot(target, to) ||
                    (source != target && source != ItemStorageKind.Inventory && target != ItemStorageKind.Inventory) ||
                    !GetMoveStorage(source).ContainsKey(from) ||
                    (IsPlayerShopOpen && (source == ItemStorageKind.PlayerShop || target == ItemStorageKind.PlayerShop)))
                    return false;

                _pendingMove = new StorageMove(source, from, target, to);
                return true;
            }
        }

        // The 0.11.0 packet library predates David's two Season 6 storage names.
        internal const ItemStorageKind LuckyItemTrade = (ItemStorageKind)15;
        internal const ItemStorageKind LuckyItemRefinery = (ItemStorageKind)16;

        private static bool IsStorageSlot(ItemStorageKind storage, byte slot) => storage switch
        {
            ItemStorageKind.Inventory => slot < 204,
            ItemStorageKind.PlayerShop => slot is >= 204 and < 236,
            ItemStorageKind.Vault => slot < 240, // two 8 x 15 grids on an extended account
            LuckyItemTrade or LuckyItemRefinery => slot < 32,
            _ => System.Enum.IsDefined(storage) && slot < 32 // trade and crafting share an 8 x 4 grid
        };

        private ConcurrentDictionary<byte, byte[]> GetMoveStorage(ItemStorageKind storage) => storage switch
        {
            ItemStorageKind.Inventory or ItemStorageKind.PlayerShop => _inventoryItems,
            ItemStorageKind.Vault => _vaultItems,
            ItemStorageKind.Trade => _myTradeItems,
            _ => _chaosMachineItems
        };

        internal bool TryFinishStorageMove(ItemStorageKind? target, byte slot, byte[] data, out StorageMove move,
            StorageMove expected = null)
        {
            bool inventoryChanged = false, equipmentChanged = false;
            lock (_playerShopMoveLock)
            {
                move = _pendingMove;
                if (move == null || (expected != null && !ReferenceEquals(move, expected))) return false;

                // OpenMU reports a personal shop destination as an absolute inventory slot.
                if (target.HasValue && (move.To != slot || (move.Target != target.Value &&
                    !(move.Target == ItemStorageKind.PlayerShop && target.Value == ItemStorageKind.Inventory))))
                    return false;

                if (target.HasValue)
                {
                    // Commit both sides before releasing the request or notifying any view.
                    var source = GetMoveStorage(move.Source);
                    var destination = GetMoveStorage(move.Target);
                    if (!source.TryGetValue(move.From, out var item) ||
                        (ItemDatabase.TryGetItemGroupAndNumber(item, out var group, out var number) &&
                         ItemDatabase.TryGetItemGroupAndNumber(data, out var receivedGroup, out var receivedNumber) &&
                         (group != receivedGroup || number != receivedNumber)))
                        return false;

                    if (source != destination || move.From != move.To)
                        source.TryRemove(move.From, out _);
                    destination[move.To] = data;
                    // This path bypasses the inventory setters. Slots may now refer to different pets.
                    if (source == _inventoryItems) InvalidateInventoryPet(move.From);
                    if (destination == _inventoryItems) InvalidateInventoryPet(move.To);
                    if (source == _inventoryItems && _itemExpirations.TryRemove(move.From, out var expiration) &&
                        destination == _inventoryItems)
                        _itemExpirations[move.To] = expiration;
                    if (move.IsMix) _craftingPreview = null;
                    inventoryChanged = source == _inventoryItems || destination == _inventoryItems;
                    equipmentChanged = (source == _inventoryItems && move.From < 12) ||
                                       (destination == _inventoryItems && move.To < 12);
                }
                _pendingMove = null;
            }

            if (equipmentChanged)
            {
                RecalculateAttackSpeedsFromEquipment();
                EquipmentChanged?.Invoke();
            }
            if (inventoryChanged || !target.HasValue) InventoryChanged?.Invoke();
            if (move.Source == ItemStorageKind.Trade || move.Target == ItemStorageKind.Trade) TradeItemsChanged?.Invoke();
            if (move.Source == ItemStorageKind.Vault || move.Target == ItemStorageKind.Vault) RaiseVaultItemsChanged();
            if (move.IsMix) RaiseChaosMachineItemsChanged();
            if (move.IsShop) NotifyPlayerShopMoveResult(move.From, move.To, target.HasValue);
            return true;
        }

        private void InvalidateExternalMove(ItemStorageKind storage)
        {
            if (_pendingMove?.ExternalStorage != storage) return;
            _invalidInventory = true;
            _pendingMove = null;
        }

        internal void ResetInventoryMoves()
        {
            lock (_playerShopMoveLock)
            {
                _pendingMove = null;
                _pendingPlayerShopPrice = null;
                _invalidInventory = false;
                _pendingSellSlot = null;
                _pendingPickedItem = null;
                PendingPickupRawId = null;
                _inventoryItems = new();
                ClearItemExpirations();
                _shopItems.Clear();
                _vaultItems.Clear();
                _chaosMachineItems.Clear();
                _craftingPreview = null;
                ClearTradeState();
            }
            SetPlayerShopOpen(false);
        }

        /// <summary>
        /// Drops state that only makes sense on a live game server connection: pending requests
        /// awaiting a response, the own shop flag and shop titles of the old scope.
        /// </summary>
        public void ResetAfterDisconnect()
        {
            IsInGame = false;
            ResetInventoryMoves();
            PlayerShopTitles.Clear();
            PlayerShopCurrencies = Array.Empty<ushort>();
            _petInfos.Clear();
            _petInfoRequests.Clear();
            SummonHealthPercent = null;
            ServerKeyConfiguration = null;
            _logger.LogDebug("Transient session state reset after disconnect.");
        }

        public bool StashPendingInventoryMove(byte fromSlot, byte toSlot)
            => TryBeginStorageMove(ItemStorageKind.Inventory, fromSlot, ItemStorageKind.Inventory, toSlot);

        /// <summary>
        /// Triggers the InventoryChanged event without modifying items.
        /// Useful to force UI refresh on client-side optimistic UI fallback.
        /// </summary>
        public void RaiseInventoryChanged()
        {
            InventoryChanged?.Invoke();
            _logger.LogTrace("InventoryChanged event raised explicitly.");
        }

        /// <summary>
        /// Raises EquipmentChanged event.
        /// </summary>
        public void RaiseEquipmentChanged()
        {
            EquipmentChanged?.Invoke();
            _logger.LogTrace("EquipmentChanged event raised.");
        }

        /// <summary>
        /// Stashes the inventory slot of an item for which a sell request was sent, until the server responds.
        /// </summary>
        public void StashPendingSellSlot(byte slot)
        {
            _pendingSellSlot = slot;
            _logger.LogTrace("Stashed pending sell for slot {Slot}", slot);
        }

        /// <summary>
        /// Tries to consume the stashed sell slot; returns true if one was available.
        /// </summary>
        public bool TryConsumePendingSellSlot(out byte slot)
        {
            if (_pendingSellSlot.HasValue)
            {
                slot = _pendingSellSlot.Value;
                _pendingSellSlot = null;
                _logger.LogTrace("Consumed pending sell for slot {Slot}", slot);
                return true;
            }
            slot = 0;
            return false;
        }

        /// <summary>
        /// Clears the current NPC shop items and notifies listeners.
        /// </summary>
        public void ClearShopItems()
        {
            lock (_playerShopMoveLock)
                _shopItems.Clear();
            ShopItemsChanged?.Invoke();
            _logger.LogTrace("ShopItemsChanged raised after ClearShopItems.");
        }

        internal void ReplaceShopItems(IReadOnlyList<(byte Slot, byte[] Data)> items)
        {
            lock (_playerShopMoveLock)
            {
                _shopItems.Clear();
                foreach (var (slot, data) in items) _shopItems[slot] = data;
            }
            RaiseShopItemsChanged();
        }

        /// <summary>
        /// Adds or updates an item in the NPC shop list (by local shop slot).
        /// </summary>
        public void AddOrUpdateShopItem(byte slot, byte[] itemData)
        {
            lock (_playerShopMoveLock)
                _shopItems[slot] = itemData;
        }

        /// <summary>
        /// Notifies that shop items were updated. Call after bulk updates.
        /// </summary>
        public void RaiseShopItemsChanged()
        {
            ShopItemsChanged?.Invoke();
            _logger.LogTrace("ShopItemsChanged event raised.");
        }

        /// <summary>
        /// Snapshot of current NPC shop items.
        /// </summary>
        public IReadOnlyDictionary<byte, byte[]> GetShopItems()
        {
            lock (_playerShopMoveLock)
                return new ReadOnlyDictionary<byte, byte[]>(_shopItems.ToDictionary(k => k.Key, v => v.Value));
        }

        /// <summary>
        /// Vault items API.
        /// </summary>
        public void ClearVaultItems()
        {
            lock (_playerShopMoveLock)
            {
                InvalidateExternalMove(ItemStorageKind.Vault);
                _vaultItems.Clear();
            }
            VaultItemsChanged?.Invoke();
            _logger.LogTrace("VaultItemsChanged raised after ClearVaultItems.");
        }

        internal bool ReplaceVaultItems(IReadOnlyList<(byte Slot, byte[] Data)> items)
        {
            lock (_playerShopMoveLock)
            {
                if (_pendingMove?.ExternalStorage == ItemStorageKind.Vault) return false;
                _vaultItems.Clear();
                foreach (var (slot, data) in items) _vaultItems[slot] = data;
            }
            RaiseVaultItemsChanged();
            return true;
        }

        public void AddOrUpdateVaultItem(byte slot, byte[] itemData)
        {
            lock (_playerShopMoveLock)
                _vaultItems[slot] = itemData;
        }

        public void RemoveVaultItem(byte slot)
        {
            lock (_playerShopMoveLock)
                _vaultItems.TryRemove(slot, out _);
        }

        public void RaiseVaultItemsChanged()
        {
            VaultItemsChanged?.Invoke();
            _logger.LogTrace("VaultItemsChanged event raised.");
        }

        public IReadOnlyDictionary<byte, byte[]> GetVaultItems()
        {
            lock (_playerShopMoveLock)
                return new ReadOnlyDictionary<byte, byte[]>(_vaultItems.ToDictionary(k => k.Key, v => v.Value));
        }

        /// <summary>
        /// Chaos machine items API.
        /// </summary>
        public void ClearChaosMachineItems()
        {
            lock (_playerShopMoveLock)
            {
                if (_pendingMove is { IsMix: true } move)
                    InvalidateExternalMove(move.ExternalStorage);
                _craftingPreview = null;
                _chaosMachineItems.Clear();
            }
            ChaosMachineItemsChanged?.Invoke();
            _logger.LogTrace("ChaosMachineItemsChanged raised after ClearChaosMachineItems.");
        }

        internal bool ReplaceChaosMachineItems(IReadOnlyList<(byte Slot, byte[] Data)> items)
        {
            lock (_playerShopMoveLock)
            {
                if (_pendingMove?.IsMix == true) return false;
                _craftingPreview = null;
                _chaosMachineItems.Clear();
                foreach (var (slot, data) in items) _chaosMachineItems[slot] = data;
            }
            RaiseChaosMachineItemsChanged();
            return true;
        }

        public void AddOrUpdateChaosMachineItem(byte slot, byte[] itemData)
        {
            lock (_playerShopMoveLock)
            {
                _craftingPreview = null;
                _chaosMachineItems[slot] = itemData;
            }
        }

        public void RemoveChaosMachineItem(byte slot)
        {
            lock (_playerShopMoveLock)
            {
                _craftingPreview = null;
                _chaosMachineItems.TryRemove(slot, out _);
            }
        }

        public void UpdateCraftingPreview(byte mixType, byte successRate, uint price)
        {
            _craftingPreview = mixType == 0 ? null : new ChaosCraftingPreview(mixType, successRate, price);
            RaiseChaosMachineItemsChanged();
        }

        public void RaiseChaosMachineItemsChanged()
        {
            ChaosMachineItemsChanged?.Invoke();
            _logger.LogTrace("ChaosMachineItemsChanged event raised.");
        }

        public IReadOnlyDictionary<byte, byte[]> GetChaosMachineItems()
        {
            lock (_playerShopMoveLock)
                return new ReadOnlyDictionary<byte, byte[]>(_chaosMachineItems.ToDictionary(k => k.Key, v => v.Value));
        }

        /// <summary>
        /// Trade state API.
        /// </summary>
        public bool IsTradeActive => _isTradeActive;
        public ushort TradePartnerId => _tradePartnerId;
        public string TradePartnerName => _tradePartnerName;
        public ushort TradePartnerLevel => _tradePartnerLevel;
        public string TradePartnerGuild => _tradePartnerGuild;
        public uint TradePartnerMoney => _tradePartnerMoney;
        public uint MyTradeMoney => _myTradeMoney;
        public MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState MyTradeButtonState => _myButtonState;
        public MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState PartnerTradeButtonState => _partnerButtonState;

        public void StartTrade(ushort partnerId, string partnerName, ushort partnerLevel, string partnerGuild = "")
        {
            _isTradeActive = true;
            _tradePartnerId = partnerId;
            _tradePartnerName = partnerName ?? string.Empty;
            _tradePartnerLevel = partnerLevel;
            _tradePartnerGuild = partnerGuild ?? string.Empty;
            _tradePartnerItems.Clear();
            _myTradeItems.Clear();
            _tradePartnerMoney = 0;
            _myTradeMoney = 0;
            _myButtonState = MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState.Unchecked;
            _partnerButtonState = MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState.Unchecked;
            _logger.LogInformation("Trade started with {Partner} (Level {Level})", partnerName, partnerLevel);
            TradeWindowOpened?.Invoke();
        }

        public void EndTrade(TradeFinished.TradeResult result)
        {
            lock (_playerShopMoveLock)
            {
                InvalidateExternalMove(ItemStorageKind.Trade);
                ClearTradeState();
            }
            _logger.LogInformation("Trade ended with result: {Result}", result);
            TradeFinished?.Invoke(result);
        }

        private void ClearTradeState()
        {
            _isTradeActive = false;
            _tradePartnerId = 0;
            _tradePartnerName = string.Empty;
            _tradePartnerLevel = 0;
            _tradePartnerGuild = string.Empty;
            _tradePartnerItems.Clear();
            _myTradeItems.Clear();
            _tradePartnerMoney = 0;
            _myTradeMoney = 0;
            _myButtonState = MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState.Unchecked;
            _partnerButtonState = MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState.Unchecked;
        }

        public void AddOrUpdatePartnerTradeItem(byte slot, byte[] itemData)
        {
            _tradePartnerItems[slot] = itemData;
            TradeItemsChanged?.Invoke();
        }

        public void RemovePartnerTradeItem(byte slot)
        {
            _tradePartnerItems.TryRemove(slot, out _);
            TradeItemsChanged?.Invoke();
        }

        public void AddOrUpdateMyTradeItem(byte slot, byte[] itemData)
        {
            lock (_playerShopMoveLock)
                _myTradeItems[slot] = itemData;
            TradeItemsChanged?.Invoke();
        }

        public void RemoveMyTradeItem(byte slot)
        {
            lock (_playerShopMoveLock)
                _myTradeItems.TryRemove(slot, out _);
            TradeItemsChanged?.Invoke();
        }

        public void SetPartnerTradeMoney(uint amount)
        {
            _tradePartnerMoney = amount;
            TradeMoneyChanged?.Invoke();
        }

        public void SetMyTradeMoney(uint amount)
        {
            _myTradeMoney = amount;
            TradeMoneyChanged?.Invoke();
        }

        public void SetMyTradeButtonState(MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState state)
        {
            _myButtonState = state;
            TradeButtonStateChanged?.Invoke();
        }

        public void SetPartnerTradeButtonState(MUnique.OpenMU.Network.Packets.ServerToClient.TradeButtonStateChanged.TradeButtonState state)
        {
            _partnerButtonState = state;
            TradeButtonStateChanged?.Invoke();
        }

        public IReadOnlyDictionary<byte, byte[]> GetPartnerTradeItems()
        {
            return new ReadOnlyDictionary<byte, byte[]>(_tradePartnerItems.ToDictionary(k => k.Key, v => v.Value));
        }

        public IReadOnlyDictionary<byte, byte[]> GetMyTradeItems()
        {
            lock (_playerShopMoveLock)
                return new ReadOnlyDictionary<byte, byte[]>(_myTradeItems.ToDictionary(k => k.Key, v => v.Value));
        }

        /// <summary>
        /// Duel state API (mirrors SourceMain5.2 DuelMgr).
        /// </summary>
        public bool IsDuelActive
        {
            get
            {
                lock (_duelLock)
                {
                    return _isDuelActive;
                }
            }
        }

        public bool IsPetDuelActive
        {
            get
            {
                lock (_duelLock)
                {
                    return _isPetDuelActive;
                }
            }
        }

        public int CurrentDuelChannel
        {
            get
            {
                lock (_duelLock)
                {
                    return _currentDuelChannel;
                }
            }
        }

        public void EnableDuel(bool enabled)
        {
            bool changed;
            lock (_duelLock)
            {
                changed = _isDuelActive != enabled;
                _isDuelActive = enabled;
                if (!enabled)
                {
                    ResetDuel_NoEvent();
                }
                else
                {
                    // Start with full bars until server sends the first updates.
                    _duelPlayers[(int)DuelPlayerType.Hero].HpRate = 1f;
                    _duelPlayers[(int)DuelPlayerType.Hero].SdRate = 1f;
                    _duelPlayers[(int)DuelPlayerType.Enemy].HpRate = 1f;
                    _duelPlayers[(int)DuelPlayerType.Enemy].SdRate = 1f;
                }
            }

            if (changed || !enabled)
            {
                DuelStateChanged?.Invoke();
                DuelChannelsChanged?.Invoke();
                DuelWatchUsersChanged?.Invoke();
            }
        }

        public void EnablePetDuel(bool enabled)
        {
            bool changed;
            lock (_duelLock)
            {
                changed = _isPetDuelActive != enabled;
                _isPetDuelActive = enabled;
            }

            if (changed)
            {
                DuelStateChanged?.Invoke();
            }
        }

        public void SetHeroAsDuelPlayer(DuelPlayerType playerType)
        {
            SetDuelPlayer(playerType, Id, Name);
        }

        public void SetDuelPlayer(DuelPlayerType playerType, ushort id, string name)
        {
            lock (_duelLock)
            {
                var info = _duelPlayers[(int)playerType];
                info.Id = NormalizeDuelObjectId(id);
                info.Name = name ?? string.Empty;
            }
            DuelStateChanged?.Invoke();
        }

        public void SetDuelScore(DuelPlayerType playerType, int score)
        {
            lock (_duelLock)
            {
                _duelPlayers[(int)playerType].Score = score;
            }
            DuelStateChanged?.Invoke();
        }

        public void SetDuelHp(DuelPlayerType playerType, int percentage)
        {
            lock (_duelLock)
            {
                _duelPlayers[(int)playerType].HpRate = percentage * 0.01f;
            }
            DuelStateChanged?.Invoke();
        }

        public void SetDuelSd(DuelPlayerType playerType, int percentage)
        {
            lock (_duelLock)
            {
                _duelPlayers[(int)playerType].SdRate = percentage * 0.01f;
            }
            DuelStateChanged?.Invoke();
        }

        public ushort GetDuelPlayerId(DuelPlayerType playerType)
        {
            lock (_duelLock)
            {
                return _duelPlayers[(int)playerType].Id;
            }
        }

        public string GetDuelPlayerName(DuelPlayerType playerType)
        {
            lock (_duelLock)
            {
                return _duelPlayers[(int)playerType].Name;
            }
        }

        public int GetDuelScore(DuelPlayerType playerType)
        {
            lock (_duelLock)
            {
                return _duelPlayers[(int)playerType].Score;
            }
        }

        public float GetDuelHpRate(DuelPlayerType playerType)
        {
            lock (_duelLock)
            {
                return _duelPlayers[(int)playerType].HpRate;
            }
        }

        public float GetDuelSdRate(DuelPlayerType playerType)
        {
            lock (_duelLock)
            {
                return _duelPlayers[(int)playerType].SdRate;
            }
        }

        public bool IsDuelPlayer(ushort id, DuelPlayerType playerType)
        {
            lock (_duelLock)
            {
                return _duelPlayers[(int)playerType].Id == NormalizeDuelObjectId(id);
            }
        }

        // AA/07 initializes participants as well as spectators. Watching must not enable PvP targeting.
        public bool IsDuelSpectator
        {
            get
            {
                lock (_duelLock)
                {
                    return _currentDuelChannel >= 0 && !_isDuelActive &&
                           _duelPlayers[0].Id != NormalizeDuelObjectId(Id) &&
                           _duelPlayers[1].Id != NormalizeDuelObjectId(Id);
                }
            }
        }

        public (bool Running, bool Joinable, string First, string Second) GetDuelChannel(int index)
        {
            lock (_duelLock)
            {
                var room = _duelChannels[index];
                return (room.Enabled, room.Joinable, room.Player1Name, room.Player2Name);
            }
        }

        public void SetDuelChannel(int channelIndex, bool enabled, bool joinable, string player1Name, string player2Name)
        {
            if (channelIndex < 0 || channelIndex >= _duelChannels.Length)
            {
                return;
            }

            lock (_duelLock)
            {
                var channel = _duelChannels[channelIndex];
                channel.Enabled = enabled;
                channel.Joinable = joinable;
                channel.Player1Name = player1Name ?? string.Empty;
                channel.Player2Name = player2Name ?? string.Empty;
            }

            DuelChannelsChanged?.Invoke();
        }

        public void SetCurrentDuelChannel(int channelIndex)
        {
            lock (_duelLock)
            {
                _currentDuelChannel = channelIndex;
            }
            DuelChannelsChanged?.Invoke();
        }

        public void RemoveAllDuelWatchUsers()
        {
            lock (_duelLock)
            {
                _duelWatchUserList.Clear();
            }
            DuelWatchUsersChanged?.Invoke();
        }

        public void AddDuelWatchUser(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            lock (_duelLock)
            {
                if (!_duelWatchUserList.Contains(name))
                {
                    _duelWatchUserList.Add(name);
                }
            }
            DuelWatchUsersChanged?.Invoke();
        }

        public void RemoveDuelWatchUser(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            lock (_duelLock)
            {
                _duelWatchUserList.Remove(name);
            }
            DuelWatchUsersChanged?.Invoke();
        }

        public IReadOnlyList<string> GetDuelWatchUsers()
        {
            lock (_duelLock)
            {
                return _duelWatchUserList.ToArray();
            }
        }

        public void SetDuelFightersRegenerated(bool regenerated)
        {
            lock (_duelLock)
            {
                _duelFightersRegenerated = regenerated;
            }
            DuelStateChanged?.Invoke();
        }

        private void ResetDuel_NoEvent()
        {
            _isDuelActive = false;
            _isPetDuelActive = false;
            _currentDuelChannel = -1;
            _duelFightersRegenerated = false;

            for (int i = 0; i < _duelPlayers.Length; i++)
            {
                _duelPlayers[i].Id = 0;
                _duelPlayers[i].Name = string.Empty;
                _duelPlayers[i].Score = 0;
                _duelPlayers[i].HpRate = 0;
                _duelPlayers[i].SdRate = 0;
            }

            for (int i = 0; i < _duelChannels.Length; i++)
            {
                _duelChannels[i].Enabled = false;
                _duelChannels[i].Joinable = false;
                _duelChannels[i].Player1Name = string.Empty;
                _duelChannels[i].Player2Name = string.Empty;
            }

            _duelWatchUserList.Clear();
        }

        private static ushort NormalizeDuelObjectId(ushort id) => (ushort)(id & 0x7FFF);

        /// <summary>
        /// Checks if an item exists at the given slot in the current state.
        /// </summary>
        public bool HasInventoryItem(byte slot) => _inventoryItems.ContainsKey(slot);

        // A short-lived, read-only view for decoding one slot on the update thread.
        internal ReadOnlySpan<byte> GetInventorySlot(byte slot) =>
            _inventoryItems.TryGetValue(slot, out var data) ? data : ReadOnlySpan<byte>.Empty;

        private void RaiseHealth() => HealthChanged?.Invoke(CurrentHealth, MaximumHealth);
        private void RaiseMana() => ManaChanged?.Invoke(CurrentMana, MaximumMana);

        /// <summary>
        /// Updates core character identification data. More detailed stats (HP, MP, attributes etc.)
        /// are expected to be updated by specific server packets like CharacterInformation or individual stat updates.
        /// </summary>
        public void UpdateCoreCharacterInfo(
            ushort id,
            string name,
            CharacterClassNumber characterClass,
            ushort level,
            byte posX, byte posY, ushort mapId)
        {
            _logger.LogInformation("Updating CORE CharacterState for: {Name}, Level: {Level}, Class: {Class}", name, level, characterClass);

            if (id != 0 && id != 0xFFFF) this.Id = id;
            this.Name = name;
            this.Class = characterClass;
            this.Level = level;
            this.PositionX = posX;
            this.PositionY = posY;
            this.MapId = mapId;
            this.IsInGame = true;

            _logger.LogInformation("CORE CharacterState updated for {Name}. HP/MP/Stats/Zen will be updated by subsequent packets.", name);
        }

        public void UpdateCurrentHealthShield(uint currentHealth, uint currentShield)
        {
            CurrentHealth = currentHealth;
            CurrentShield = currentShield;
            RaiseHealth();
            _logger.LogInformation("❤️ HP: {Current}/{Max} | 🛡️ SD: {Shield}/{MaxShield}",
                                   CurrentHealth, MaximumHealth, CurrentShield, MaximumShield);
        }

        public void UpdateMaximumHealthShield(uint maximumHealth, uint maximumShield)
        {
            MaximumHealth = Math.Max(1, maximumHealth);
            MaximumShield = maximumShield;
            RaiseHealth();
            _logger.LogInformation("❤️ Max HP: {Max} | 🛡️ Max SD: {MaxShield}",
                                   MaximumHealth, MaximumShield);
        }

        public void UpdateCurrentManaAbility(uint currentMana, uint currentAbility)
        {
            CurrentMana = currentMana;
            CurrentAbility = currentAbility;
            RaiseMana();
            _logger.LogInformation("💧 Mana: {Current}/{Max} | ✨ AG: {Ability}/{MaxAbility}",
                                   CurrentMana, MaximumMana, CurrentAbility, MaximumAbility);
        }

        public void UpdateMaximumManaAbility(uint maximumMana, uint maximumAbility)
        {
            MaximumMana = Math.Max(1, maximumMana);
            MaximumAbility = maximumAbility;
            RaiseMana();
            _logger.LogInformation("💧 Max Mana: {Max} | ✨ Max AG: {MaxAbility}",
                                   MaximumMana, MaximumAbility);
        }

        public void UpdateFruitPoints(
            ushort usedFruitPoints,
            ushort maxFruitPoints,
            ushort usedNegativeFruitPoints,
            ushort maxNegativeFruitPoints)
        {
            UsedFruitPoints = usedFruitPoints;
            MaxFruitPoints = maxFruitPoints;
            UsedNegativeFruitPoints = usedNegativeFruitPoints;
            MaxNegativeFruitPoints = maxNegativeFruitPoints;
        }

        /// <summary>
        /// Updates the character's position coordinates.
        /// </summary>
        public void UpdatePosition(byte x, byte y)
        {
            PositionX = x;
            PositionY = y;
            _logger.LogDebug("Character position updated to X: {X}, Y: {Y}", x, y);
        }

        /// <summary>
        /// Updates the character's direction.
        /// </summary>
        public void UpdateDirection(byte direction)
        {
            Direction = direction;
            _logger.LogDebug("Character direction updated to: {Direction}", direction);
        }

        /// <summary>
        /// Updates the character's current map ID.
        /// </summary>
        public void UpdateMap(ushort mapId)
        {
            if (MapId == 64 && mapId != MapId && IsDuelSpectator)
                EnableDuel(false);
            MapId = mapId;
            _logger.LogInformation("Character map changed to ID: {MapId}", mapId);
        }

        /// <summary>
        /// Updates the character's level, experience, and level up points.
        /// </summary>
        public void UpdateLevelAndExperience(ushort level, ulong currentExperience, ulong nextLevelExperience, ushort levelUpPoints)
        {
            Level = level;
            Experience = currentExperience;
            ExperienceForNextLevel = Math.Max(1, nextLevelExperience);
            LevelUpPoints = levelUpPoints;
            _logger.LogInformation("Level and experience updated. Level: {Level}, Exp: {Experience}, Next Level Exp: {NextLevelExperience}, LevelUpPoints: {LevelUpPoints}", level, currentExperience, nextLevelExperience, levelUpPoints);
        }

        /// <summary>
        /// Updates the character's master level, master experience, and master level up points.
        /// </summary>
        public void UpdateMasterLevelAndExperience(ushort masterLevel, ulong currentMasterExperience, ulong nextMasterLevelExperience, ushort masterLevelUpPoints)
        {
            MasterLevel = masterLevel;
            MasterExperience = currentMasterExperience;
            MasterExperienceForNextLevel = Math.Max(1, nextMasterLevelExperience);
            MasterLevelUpPoints = masterLevelUpPoints;
            _logger.LogInformation("Master level and experience updated. Master Level: {MasterLevel}, Master Exp: {MasterExperience}, Next Master Level Exp: {NextMasterLevelExperience}, Master LevelUpPoints: {MasterLevelUpPoints}", masterLevel, currentMasterExperience, nextMasterLevelExperience, masterLevelUpPoints);
        }

        /// <summary>
        /// Adds experience points to the character's current experience.
        /// </summary>
        public void AddExperience(uint addedExperience)
        {
            Experience += addedExperience;
            _logger.LogDebug("Added experience: {AddedExperience}. Total Experience: {Experience}", addedExperience, Experience);
        }

        /// <summary>
        /// Updates the character's base stats (Strength, Agility, Vitality, Energy, Leadership).
        /// </summary>
        public void UpdateStats(ushort strength, ushort agility, ushort vitality, ushort energy, ushort leadership)
        {
            Strength = strength;
            Agility = agility;
            Vitality = vitality;
            Energy = energy;
            Leadership = leadership;
            _logger.LogInformation("📊 Stats: Str={Str}, Agi={Agi}, Vit={Vit}, Ene={Ene}, Cmd={Cmd}",
                Strength, Agility, Vitality, Energy, Leadership);
        }

        /// <summary>
        /// Updates attack/magic speeds (server-provided in Season 6).
        /// If the server sends 0, falls back to stat-based calculation.
        /// </summary>
        public void UpdateAttackSpeeds(ushort attackSpeed, ushort magicSpeed, ushort? maximumAttackSpeed = null)
        {
            // Fallback to calculated values when server sends 0
            if (attackSpeed == 0)
            {
                attackSpeed = CalculateAttackSpeed();
                _logger.LogDebug("Server sent AttackSpeed=0, calculated fallback: {AttackSpeed}", attackSpeed);
            }

            if (magicSpeed == 0)
            {
                magicSpeed = CalculateMagicSpeed();
                _logger.LogDebug("Server sent MagicSpeed=0, calculated fallback: {MagicSpeed}", magicSpeed);
            }

            bool changed = AttackSpeed != attackSpeed || MagicSpeed != magicSpeed;

            AttackSpeed = attackSpeed;
            MagicSpeed = magicSpeed;
            if (maximumAttackSpeed.HasValue)
                MaximumAttackSpeed = maximumAttackSpeed.Value;

            _logger.LogDebug("Attack speeds updated. Attack={AttackSpeed}, Magic={MagicSpeed}, MaxAttack={MaxAttackSpeed}",
                AttackSpeed, MagicSpeed, MaximumAttackSpeed);

            if (changed)
                AttackSpeedsChanged?.Invoke();
        }

        /// <summary>
        /// Calculates attack speed based on agility, character class, and equipped items.
        /// Used as fallback when server doesn't provide attack speed.
        /// </summary>
        private ushort CalculateAttackSpeed()
        {
            var agi = TotalAgility;

            // Base attack speed from agility and class
            int baseSpeed = Class switch
            {
                CharacterClassNumber.DarkKnight or CharacterClassNumber.BladeKnight or CharacterClassNumber.BladeMaster =>
                    agi / 15,
                CharacterClassNumber.DarkWizard or CharacterClassNumber.SoulMaster or CharacterClassNumber.GrandMaster =>
                    agi / 10,
                CharacterClassNumber.FairyElf or CharacterClassNumber.MuseElf or CharacterClassNumber.HighElf =>
                    agi / 50,
                CharacterClassNumber.MagicGladiator or CharacterClassNumber.DuelMaster =>
                    agi / 15,
                CharacterClassNumber.DarkLord or CharacterClassNumber.LordEmperor =>
                    agi / 10,
                CharacterClassNumber.Summoner or CharacterClassNumber.BloodySummoner or CharacterClassNumber.DimensionMaster =>
                    agi / 20,
                CharacterClassNumber.RageFighter or CharacterClassNumber.FistMaster =>
                    agi / 9,
                _ => 0
            };

            // Add equipment bonuses (weapon speed, excellent options, Wizard's Ring)
            int equipmentBonus = CalculateEquipmentAttackSpeedBonus();
            int totalSpeed = baseSpeed + equipmentBonus;

            return (ushort)Math.Max(0, totalSpeed);
        }

        /// <summary>
        /// Calculates magic speed based on agility and character class.
        /// Used as fallback when server doesn't provide magic speed.
        /// For most classes, magic speed equals attack speed.
        /// </summary>
        private ushort CalculateMagicSpeed()
        {
            // For wizard/summoner classes, magic speed might differ
            // For now, use the same formula as attack speed
            // This can be adjusted if different formulas are needed
            return CalculateAttackSpeed();
        }

        /// <summary>
        /// Calculates total attack speed bonus from equipped items.
        /// Includes: weapon attack speed (max from dual-wield), excellent speed options, and Wizard's Ring.
        /// </summary>
        public int CalculateEquipmentAttackSpeedBonus()
        {
            int totalBonus = 0;

            // Equipment slots: 0 = Right Hand, 1 = Left Hand, 10-11 = Rings, 9 = Pendant
            const byte SLOT_RIGHT_HAND = 0;
            const byte SLOT_LEFT_HAND = 1;
            const byte SLOT_RING_LEFT = 10;
            const byte SLOT_RING_RIGHT = 11;
            const byte SLOT_PENDANT = 9;

            const byte WIZARD_RING_GROUP = 13;
            const byte WIZARD_RING_ID = 20;

            const byte EXC_SPEED_BIT = 0b0000_1000;
            const int EXC_SPEED_BONUS = 7; // Excellent Speed option gives +7 attack speed

            // 1. Get max weapon attack speed (from right or left hand)
            int maxWeaponSpeed = 0;

            if (_inventoryItems.TryGetValue(SLOT_RIGHT_HAND, out byte[] rightHandData))
            {
                var weaponDef = Core.Utilities.ItemDatabase.GetItemDefinition(rightHandData);
                if (weaponDef != null)
                {
                    maxWeaponSpeed = Math.Max(maxWeaponSpeed, weaponDef.AttackSpeed);
                }
            }

            if (_inventoryItems.TryGetValue(SLOT_LEFT_HAND, out byte[] leftHandData))
            {
                var weaponDef = Core.Utilities.ItemDatabase.GetItemDefinition(leftHandData);
                if (weaponDef != null)
                {
                    maxWeaponSpeed = Math.Max(maxWeaponSpeed, weaponDef.AttackSpeed);
                }
            }

            totalBonus += maxWeaponSpeed;

            // 2. Check all equipment slots for Excellent Speed option
            foreach (var kvp in _inventoryItems)
            {
                byte slot = kvp.Key;
                byte[] itemData = kvp.Value;

                // Only check equipment slots (0-11)
                if (slot > 11 || itemData.Length < 4)
                    continue;

                if (Core.Utilities.ItemDatabase.TryGetExcellentFlags(itemData, out byte excByte) && (excByte & EXC_SPEED_BIT) != 0)
                {
                    totalBonus += EXC_SPEED_BONUS;
                }
            }

            // 3. Check for Wizard's Ring (+10 attack speed)
            if (_inventoryItems.TryGetValue(SLOT_RING_LEFT, out byte[] leftRingData))
            {
                if (Core.Utilities.ItemDatabase.TryGetItemGroupAndNumber(leftRingData, out var group, out var id)
                    && group == WIZARD_RING_GROUP
                    && id == WIZARD_RING_ID)
                {
                    totalBonus += 10;
                }
            }

            if (_inventoryItems.TryGetValue(SLOT_RING_RIGHT, out byte[] rightRingData))
            {
                if (Core.Utilities.ItemDatabase.TryGetItemGroupAndNumber(rightRingData, out var group, out var id)
                    && group == WIZARD_RING_GROUP
                    && id == WIZARD_RING_ID)
                {
                    totalBonus += 10;
                }
            }

            // Also check pendant slot (some servers allow Wizard's Ring in pendant slot)
            if (_inventoryItems.TryGetValue(SLOT_PENDANT, out byte[] pendantData) && pendantData.Length >= 6)
            {
                byte group = (byte)(pendantData[5] >> 4);
                short id = pendantData[0];
                if (group == WIZARD_RING_GROUP && id == WIZARD_RING_ID)
                {
                    totalBonus += 10;
                }
            }

            return totalBonus;
        }

        /// <summary>
        /// Increments a specific character stat attribute by a given amount.
        /// </summary>
        public void IncrementStat(CharacterStatAttribute attribute, ushort amount = 1)
        {
            switch (attribute)
            {
                case CharacterStatAttribute.Strength:
                    Strength += amount;
                    break;
                case CharacterStatAttribute.Agility:
                    Agility += amount;
                    break;
                case CharacterStatAttribute.Vitality:
                    Vitality += amount;
                    break;
                case CharacterStatAttribute.Energy:
                    Energy += amount;
                    break;
                case CharacterStatAttribute.Leadership:
                    Leadership += amount;
                    break;
            }
            _logger.LogDebug("Incremented stat {Attribute} by {Amount}", attribute, amount);
        }

        /// <summary>
        /// Updates the amount of Zen in the character's inventory.
        /// </summary>
        public void UpdateInventoryZen(uint zen)
        {
            InventoryZen = zen;
            _logger.LogDebug("Inventory Zen updated to: {Zen}", zen);
            MoneyChanged?.Invoke();
        }

        /// <summary>
        /// Updates the character's status and hero state.
        /// </summary>
        public void UpdateStatus(CharacterStatus status, CharacterHeroState heroState)
        {
            Status = status;
            HeroState = heroState;
            _logger.LogInformation("Character status updated. Status: {Status}, Hero State: {HeroState}", status, heroState);
        }

        /// <summary>
        /// Clears all items from the character's inventory.
        /// </summary>
        public void ClearInventory()
        {
            TryReplaceInventory(new ConcurrentDictionary<byte, byte[]>(), clear: true);
        }

        internal bool TryReplaceInventory(ConcurrentDictionary<byte, byte[]> items, bool clear = false)
        {
            bool equipmentChanged = false;
            bool shopMoveConfirmed = false;
            StorageMove pending;
            ShopPrice price;
            lock (_playerShopMoveLock)
            {
                pending = clear ? null : _pendingMove;
                // F3/10 does not describe the partner offer, vault or crafting box. An
                // unsolicited list can also predate an unacknowledged inventory move.
                if (pending != null && (pending.IsExternal || !InventoryRefreshRequired))
                {
                    _invalidInventory = true;
                    return false;
                }

                for (byte slot = 0; slot < 12; slot++)
                {
                    _inventoryItems.TryGetValue(slot, out var before);
                    items.TryGetValue(slot, out var after);
                    if (!before.AsSpan().SequenceEqual(after))
                    {
                        equipmentChanged = true;
                        break;
                    }
                }

                // A full inventory contains no prices or shop open/close result.
                if (pending?.IsShop == true && !items.ContainsKey(pending.From) &&
                    _inventoryItems.TryGetValue(pending.From, out var original) &&
                    items.TryGetValue(pending.To, out var destination))
                    shopMoveConfirmed = original.AsSpan().SequenceEqual(destination);

                price = clear ? null : _pendingPlayerShopPrice;
                _pendingPlayerShopPrice = null;
                _petInfos.Clear();
                _petInfoRequests.Clear();
                _inventoryItems = items;
                ClearItemExpirations();
                _pendingMove = null;
                _invalidInventory = false;
            }
            if (clear) SetPlayerShopOpen(false);
            if (equipmentChanged)
            {
                RecalculateAttackSpeedsFromEquipment();
                EquipmentChanged?.Invoke();
            }
            InventoryChanged?.Invoke();
            if (price != null)
                PlayerShopPriceResult?.Invoke(price.From, price.To, price.Price, false);
            if (pending?.IsShop == true)
                NotifyPlayerShopMoveResult(pending.From, pending.To, shopMoveConfirmed);
            return true;
        }

        /// <summary>
        /// Adds or updates an item in the character's inventory at a specific slot.
        /// </summary>
        public void AddOrUpdateInventoryItem(byte slot, byte[] itemData)
        {
            lock (_playerShopMoveLock)
            {
                InvalidateInventoryPet(slot);
                _inventoryItems[slot] = itemData;
            }
            InventoryChanged?.Invoke();
            if (slot < 12) // equipment slots 0..11
            {
                EquipmentChanged?.Invoke();

                // Recalculate attack speeds if equipment changes affect attack speed
                // (weapons, rings, pendants with excellent speed options)
                if (IsAttackSpeedAffectingSlot(slot))
                {
                    RecalculateAttackSpeedsFromEquipment();
                }
            }
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Inventory item added/updated at slot {Slot}: {ItemName}", slot, ItemDatabase.GetItemName(itemData) ?? "Unknown Item");
        }

        /// <summary>
        /// Removes an item from the character's inventory at a specific slot.
        /// </summary>
        public void RemoveInventoryItem(byte slot)
        {
            bool removed;
            lock (_playerShopMoveLock)
            {
                removed = _inventoryItems.TryRemove(slot, out _);
                _itemExpirations.TryRemove(slot, out _);
                InvalidateInventoryPet(slot);
            }
            if (removed)
            {
                InventoryChanged?.Invoke();
                if (slot < 12) // equipment slots 0..11
                {
                    EquipmentChanged?.Invoke();

                    // Recalculate attack speeds if equipment changes affect attack speed
                    if (IsAttackSpeedAffectingSlot(slot))
                    {
                        RecalculateAttackSpeedsFromEquipment();
                    }
                }
                _logger.LogDebug("Inventory item removed from slot {Slot}", slot);
            }
            else
            {
                _logger.LogWarning("Attempted to remove inventory item from slot {Slot}, but no item found.", slot);
            }
        }

        /// <summary>
        /// Checks if the given equipment slot can affect attack speed.
        /// This includes weapons (0-1), rings (10-11), and pendant (9).
        /// Any equipment slot can also have excellent speed options.
        /// </summary>
        private bool IsAttackSpeedAffectingSlot(byte slot)
        {
            // Weapons directly provide attack speed
            if (slot == 0 || slot == 1) return true;

            // Rings can be Wizard's Ring (+10 speed)
            if (slot == 10 || slot == 11) return true;

            // Pendant can also be Wizard's Ring
            if (slot == 9) return true;

            // Any equipment slot can have excellent speed option
            // So we check all equipment slots (0-11)
            return slot < 12;
        }

        /// <summary>
        /// Recalculates attack speeds from current equipment.
        /// Used when equipment changes and server hasn't sent updated speeds.
        /// </summary>
        private void RecalculateAttackSpeedsFromEquipment()
        {
            // Recalculate using current equipment
            ushort newAttackSpeed = CalculateAttackSpeed();
            ushort newMagicSpeed = CalculateMagicSpeed();

            // Only fire event if values actually changed
            bool changed = AttackSpeed != newAttackSpeed || MagicSpeed != newMagicSpeed;

            AttackSpeed = newAttackSpeed;
            MagicSpeed = newMagicSpeed;

            if (changed)
            {
                _logger.LogDebug("Attack speeds recalculated from equipment. Attack={AttackSpeed}, Magic={MagicSpeed}",
                    AttackSpeed, MagicSpeed);
                AttackSpeedsChanged?.Invoke();
            }
        }

        /// <summary>
        /// Updates the durability of an item in the inventory at a specific slot.
        /// Assumes durability is at index 2 in the item data byte array.
        /// </summary>
        public void UpdateItemDurability(byte slot, byte durability)
        {
            if (_inventoryItems.TryGetValue(slot, out byte[] itemData))
            {
                if (ItemDatabase.TrySetItemDurability(itemData, durability))
                {
                    _logger.LogDebug("Item durability updated for slot {Slot} to {Durability}", slot, durability);
                    RaiseInventoryChanged(); // Trigger UI refresh after durability update
                }
                else
                {
                    _logger.LogWarning("Could not update item durability for slot {Slot}, item data too short.", slot);
                }
            }
            else
            {
                _logger.LogWarning("Could not update item durability for slot {Slot}, item not found.", slot);
            }
        }

        // --- Skill List Methods ---

        /// <summary>
        /// Enables the four classic Dark Raven command skills in the client UI.
        /// They are protocol commands, not learned character skills, so they are kept
        /// outside the server-provided skill dictionary.
        /// </summary>
        public void SetDarkRavenEquipped(bool equipped)
        {
            _darkRavenEquipped = equipped;
        }

        public bool IsDarkRavenEquipped => _darkRavenEquipped;

        /// <summary>
        /// Clears the character's skill list.
        /// </summary>
        public void ClearSkillList()
        {
            _skillList.Clear();
            _logger.LogDebug("Skill list cleared.");
        }

        /// <summary>
        /// Adds or updates a skill in the character's skill list.
        /// </summary>
        public void AddOrUpdateSkill(SkillEntryState skill)
        {
            _skillList[skill.SkillId] = skill;
            _logger.LogDebug("Skill added/updated. Skill ID: {SkillId}, Level: {SkillLevel}", skill.SkillId, skill.SkillLevel);
        }

        /// <summary>
        /// Removes a skill from the character's skill list by its skill ID.
        /// </summary>
        public void RemoveSkill(ushort skillId)
        {
            bool removed = _skillList.TryRemove(skillId, out _);
            if (removed)
            {
                _logger.LogDebug("Skill removed. Skill ID: {SkillId}", skillId);
            }
            else
            {
                _logger.LogWarning("Attempted to remove skill with ID {SkillId}, but skill not found.", skillId);
            }
        }

        /// <summary>Looks up a helper skill without sorting the skill list, including equipped Dark Raven commands.</summary>
        public SkillEntryState FindSkill(int skillId)
        {
            if (skillId <= 0 || skillId > ushort.MaxValue)
                return null;

            if (_skillList.TryGetValue((ushort)skillId, out var skill))
                return skill;

            return _darkRavenEquipped && skillId is >= 120 and <= 123
                ? new SkillEntryState { SkillId = (ushort)skillId, SkillLevel = 1 }
                : null;
        }

        /// <summary>
        /// Gets all skills in the skill list as an enumerable collection, ordered by skill ID.
        /// </summary>
        public IEnumerable<SkillEntryState> GetSkills()
        {
            foreach (var skill in _skillList.Values.OrderBy(s => s.SkillId))
                yield return skill;

            if (!_darkRavenEquipped)
                yield break;

            for (ushort skillId = 120; skillId <= 123; skillId++)
            {
                if (!_skillList.ContainsKey(skillId))
                {
                    yield return new SkillEntryState
                    {
                        SkillId = skillId,
                        SkillLevel = 1
                    };
                }
            }
        }

        // --- Active Buffs/Effects Methods ---

        private static readonly TimeSpan LocalCastBuffWindow = TimeSpan.FromSeconds(3);
        private ushort _lastLocalSkillCastId;
        private DateTime _lastLocalSkillCastAt = DateTime.MinValue;

        /// <summary>The hero sent a skill request: a buff it applies within a moment uses the hero's energy.</summary>
        public void NoteLocalSkillCast(ushort skillId)
        {
            _lastLocalSkillCastId = skillId;
            _lastLocalSkillCastAt = DateTime.UtcNow;
        }

        // The confirmation may outlive the buff or its original slot.
        internal ushort GetCancelSkill(ActiveBuffState buff)
        {
            if (buff == null || Id == 0xFFFF || buff.PlayerIdMasked != (Id & 0x7FFF) ||
                !_activeBuffs.TryGetValue((buff.EffectId, buff.PlayerIdMasked), out var active) ||
                !ReferenceEquals(active, buff))
                return 0;

            ushort skillId = buff.EffectId switch
            {
                6 when FindSkill(77) != null => 77,
                6 => 441,
                82 => 233,
                138 => 380,
                139 => 383,
                _ => 0
            };
            return skillId != 0 && FindSkill(skillId) != null ? skillId : (ushort)0;
        }

        /// <summary>
        /// Adds or activates a buff/effect.
        /// </summary>
        public void ActivateBuff(byte effectId, ushort playerId)
            => ActivateBuff(effectId, playerId, null, null);

#nullable enable annotations
        /// <summary>
        /// Adds or activates a buff/effect with a server-provided duration (e.g. item effects, 0x2D / 0x29)
        /// and an optional display name for effects unknown to the buff registry.
        /// </summary>
        public void ActivateBuff(byte effectId, ushort playerId, TimeSpan? duration, string? name)
        {
            ushort maskedId = (ushort)(playerId & 0x7FFF);
            var key = (effectId, maskedId);
            var definition = BuffDefinitionRegistry.Get((BuffEffectId)effectId);
            var activatedAt = DateTime.UtcNow;
            ushort? heroCast = maskedId == (ushort)(Id & 0x7FFF) && activatedAt - _lastLocalSkillCastAt <= LocalCastBuffWindow
                ? _lastLocalSkillCastId
                : null;
            var effectiveDuration = duration ??
                BuffDefinitionRegistry.EstimateDuration((BuffEffectId)effectId, heroCast, TotalEnergy);
            _activeBuffs[key] = new ActiveBuffState
            {
                EffectId = effectId,
                PlayerIdRaw = playerId,
                PlayerIdMasked = maskedId,
                ActivatedAt = activatedAt,
                Name = string.IsNullOrEmpty(name) ? definition.Name : name,
                ValueText = BuffDefinitionRegistry.Describe(definition, heroCast, this),
                Duration = effectiveDuration,
                ExpiresAt = effectiveDuration.HasValue ? activatedAt + effectiveDuration.Value : null,
                DurationFromServer = duration.HasValue
            };
            ActiveBuffsChanged?.Invoke();
            _logger.LogDebug("Buff activated. Effect ID: {EffectId}, Player ID: {PlayerId} (masked {MaskedId})", effectId, playerId, maskedId);
        }
#nullable restore annotations

        /// <summary>
        /// Removes/deactivates a buff/effect.
        /// </summary>
        public void DeactivateBuff(byte effectId, ushort playerId)
        {
            ushort maskedId = (ushort)(playerId & 0x7FFF);
            var key = (effectId, maskedId);
            bool removed = _activeBuffs.TryRemove(key, out _);
            if (removed)
            {
                ActiveBuffsChanged?.Invoke();
                _logger.LogDebug("Buff deactivated. Effect ID: {EffectId}, Player ID: {PlayerId} (masked {MaskedId})", effectId, playerId, maskedId);
            }
            else
            {
                _logger.LogWarning("Attempted to deactivate buff with ID {EffectId} for player {PlayerId} (masked {MaskedId}), but buff not found.", effectId, playerId, maskedId);
            }
        }

        /// <summary>
        /// Gets all active buffs.
        /// </summary>
        public IEnumerable<ActiveBuffState> GetActiveBuffs()
        {
            ushort selfMasked = (ushort)(Id & 0x7FFF);
            return _activeBuffs.Values
                .Where(b => b.PlayerIdMasked == selfMasked)
                .OrderBy(b => b.ActivatedAt);
        }

        public void ExpireActiveBuffs()
        {
            if (_activeBuffs.IsEmpty)
                return;

            DateTime now = DateTime.UtcNow;
            bool changed = false;

            foreach (var kv in _activeBuffs)
            {
                var buff = kv.Value;
                // Estimated durations are only shown: the server ends those effects itself.
                if (!buff.DurationFromServer || !buff.ExpiresAt.HasValue || buff.ExpiresAt.Value > now)
                    continue;

                changed |= _activeBuffs.TryRemove(kv.Key, out _);
            }

            if (changed)
                ActiveBuffsChanged?.Invoke();
        }

        public bool HasActiveBuff(byte effectId, ushort playerId)
        {
            ushort maskedId = (ushort)(playerId & 0x7FFF);
            return _activeBuffs.ContainsKey((effectId, maskedId));
        }

        /// <summary>
        /// Clears all active buffs.
        /// </summary>
        public void ClearActiveBuffs()
        {
            _lastLocalSkillCastId = 0;
            _lastLocalSkillCastAt = DateTime.MinValue;
            _activeBuffs.Clear();
            ActiveBuffsChanged?.Invoke();
            _logger.LogDebug("All active buffs cleared.");
        }

        // --- Display Methods ---

        /// <summary>
        /// Gets a formatted string representation of the character's inventory.
        /// </summary>
        public string GetInventoryDisplay()
        {
            var sb = new StringBuilder();
            sb.AppendLine("\n--- Inventory ---");
            sb.AppendLine($"  Zen: {InventoryZen}");
            if (_inventoryItems.IsEmpty)
            {
                sb.AppendLine(" (Inventory is empty)");
            }
            else
            {
                foreach (var kvp in _inventoryItems.OrderBy(kv => kv.Key))
                {
                    byte slot = kvp.Key;
                    byte[] itemData = kvp.Value;
                    string itemName = ItemDatabase.GetItemName(itemData) ?? "Unknown Item";

                    // Użycie nowej logiki do wyświetlania
                    var details = ItemDatabase.ParseItemDetails(itemData);
                    var sbDetails = new StringBuilder();
                    if (details.Level > 0) sbDetails.Append($" +{details.Level}");
                    if (details.HasSkill) sbDetails.Append(" +Skill");
                    if (details.HasLuck) sbDetails.Append(" +Luck");
                    if (details.OptionLevel > 0) sbDetails.Append($" +{details.OptionLevel * 4} Opt");
                    if (details.IsExcellent) sbDetails.Append(" +Exc");
                    if (details.IsAncient) sbDetails.Append(" +Anc");

                    sb.AppendLine($"  Slot {slot,3}: {itemName}{sbDetails}");
                }
            }
            sb.AppendLine($"  Expansion State: {InventoryExpansionState}");
            sb.AppendLine("-----------------\n");
            return sb.ToString();
        }

        /// <summary>
        /// Gets a list of key-value pairs representing character stats for UI display.
        /// </summary>
        public List<KeyValuePair<string, string>> GetFormattedStatsList()
        {
            var stats = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Name", Name),
                new KeyValuePair<string, string>("Class", CharacterClassDatabase.GetClassName(Class)),
                new KeyValuePair<string, string>("Level", $"{Level} ({LevelUpPoints} Points)"),
            };

            if (MasterLevel > 0)
            {
                stats.Add(new KeyValuePair<string, string>("Master Level", $"{MasterLevel} ({MasterLevelUpPoints} Points)"));
                stats.Add(new KeyValuePair<string, string>("Exp", $"{Experience} / {ExperienceForNextLevel}"));
                stats.Add(new KeyValuePair<string, string>("M.Exp", $"{MasterExperience} / {MasterExperienceForNextLevel}"));
            }
            else
            {
                stats.Add(new KeyValuePair<string, string>("Exp", $"{Experience} / {ExperienceForNextLevel}"));
            }

            stats.Add(new KeyValuePair<string, string>("Map", $"{MapDatabase.GetMapName(MapId)} ({MapId})"));
            stats.Add(new KeyValuePair<string, string>("Position", $"({PositionX},{PositionY})"));
            stats.Add(new KeyValuePair<string, string>("Status", $"{Status}"));
            stats.Add(new KeyValuePair<string, string>("Hero State", $"{HeroState}"));
            stats.Add(new KeyValuePair<string, string>("HP", $"{CurrentHealth}/{MaximumHealth}"));
            stats.Add(new KeyValuePair<string, string>("Mana", $"{CurrentMana}/{MaximumMana}"));
            stats.Add(new KeyValuePair<string, string>("SD", $"{CurrentShield}/{MaximumShield}"));
            stats.Add(new KeyValuePair<string, string>("AG", $"{CurrentAbility}/{MaximumAbility}"));
            stats.Add(new KeyValuePair<string, string>("Strength", $"{Strength}"));
            stats.Add(new KeyValuePair<string, string>("Agility", $"{Agility}"));
            stats.Add(new KeyValuePair<string, string>("Vitality", $"{Vitality}"));
            stats.Add(new KeyValuePair<string, string>("Energy", $"{Energy}"));
            stats.Add(new KeyValuePair<string, string>("Command", $"{Leadership}"));

            return stats;
        }


        /// <summary>
        /// Gets a formatted string representation of the character's stats.
        /// </summary>
        public string GetStatsDisplay()
        {
            var sb = new StringBuilder();
            sb.AppendLine("\n--- Character Stats ---");
            sb.AppendLine($"  Name: {Name} (ID: {Id:X4})");
            sb.AppendLine($"  Class: {CharacterClassDatabase.GetClassName(Class)}");
            sb.AppendLine($"  Level: {Level} ({LevelUpPoints} Points)");
            if (MasterLevel > 0)
            {
                sb.AppendLine($"  Master Level: {MasterLevel} ({MasterLevelUpPoints} Points)");
            }
            sb.AppendLine($"  Exp: {Experience} / {ExperienceForNextLevel}");
            if (MasterLevel > 0)
            {
                sb.AppendLine($"  M.Exp: {MasterExperience} / {MasterExperienceForNextLevel}");
            }
            sb.AppendLine($"  Map: {MapDatabase.GetMapName(MapId)} ({MapId}) at ({PositionX},{PositionY})");
            sb.AppendLine($"  Status: {Status}, Hero State: {HeroState}");
            sb.AppendLine($"  HP: {CurrentHealth}/{MaximumHealth}");
            sb.AppendLine($"  Mana: {CurrentMana}/{MaximumMana}");
            sb.AppendLine($"  SD: {CurrentShield}/{MaximumShield}");
            sb.AppendLine($"  AG: {CurrentAbility}/{MaximumAbility}");
            sb.AppendLine($"  Strength: {Strength}");
            sb.AppendLine($"  Agility: {Agility}");
            sb.AppendLine($"  Vitality: {Vitality}");
            sb.AppendLine($"  Energy: {Energy}");
            sb.AppendLine($"  Command: {Leadership}");
            sb.AppendLine("-----------------------\n");
            return sb.ToString();
        }

        /// <summary>
        /// Gets a read-only dictionary representation of the current inventory items.
        /// Key is the slot number, Value is the raw item data.
        /// </summary>
        public IReadOnlyDictionary<byte, byte[]> GetInventoryItems()
        {
            lock (_playerShopMoveLock)
                return new ReadOnlyDictionary<byte, byte[]>(_inventoryItems.ToDictionary(kv => kv.Key, kv => kv.Value));
        }

        /// <summary>
        /// Formats item data from a specific slot into a display string.
        /// </summary>
        public string FormatInventoryItem(byte slot, byte[] itemData)
        {
            string itemName = ItemDatabase.GetItemName(itemData) ?? "Unknown Item";
            string itemDetails = ParseItemDetails(itemData);
            return $"Slot {slot,3}: {itemName}{itemDetails}";
        }

        /// <summary>
        /// Gets a formatted string representation of the character's skill list.
        /// </summary>
        public string GetSkillListDisplay()
        {
            var sb = new StringBuilder();
            sb.AppendLine("\n--- Skill List ---");
            if (_skillList.IsEmpty)
            {
                sb.AppendLine(" (No skills learned/equipped)");
            }
            else
            {
                foreach (var skill in GetSkills())
                {
                    sb.Append($"  ID: {skill.SkillId,-5} Level: {skill.SkillLevel,-2}");
                    if (skill.DisplayValue.HasValue)
                    {
                        sb.Append($" Value: {skill.DisplayValue.Value:F1}");
                    }
                    if (skill.NextDisplayValue.HasValue)
                    {
                        sb.Append($" Next: {skill.NextDisplayValue.Value:F1}");
                    }
                    sb.AppendLine();
                }
            }
            sb.AppendLine("------------------\n");
            return sb.ToString();
        }

        // --- Item Data Parsing Helpers ---

        /// <summary>
        /// Parses item data bytes based on common item structure (Season 6 assumed).
        /// Extracts item level, skill, luck, option, excellent options, ancient options, level 380 option, harmony option, socket bonus, and socket options.
        /// </summary>
        /// <param name="itemData">Byte array of item data (typically 8, 12, or more bytes).</param>
        /// <returns>String containing parsed item details, or an empty string if no details are parsed.</returns>
        private string ParseItemDetails(byte[] itemData)
        {
            if (itemData == null) return " (Null Data)";
            int dataLength = itemData.Length;
            if (dataLength < 3) return " (Data Too Short)";

            var details = new StringBuilder();

            if (ItemDataParser.TryParseExtendedItemData(itemData, out var ext) && ext.Length <= dataLength)
            {
                if (ext.Level > 0) details.Append($" +{ext.Level}");
                if (ext.HasSkill) details.Append(" +Skill");
                if (ext.HasLuck) details.Append(" +Luck");
                if (ext.OptionLevel > 0) details.Append($" +{ext.OptionLevel * 4} Opt");

                var excellentOptions = ParseExcellentOptions(ext.ExcellentFlags);
                if (excellentOptions.Any()) details.Append($" +Exc({string.Join(",", excellentOptions)})");

                if (ext.HasAncient && ext.AncientDiscriminator > 0)
                {
                    details.Append($" +Anc(Set:{ext.AncientDiscriminator}");
                    if (ext.AncientBonusOption > 0) details.Append($",Lvl:{ext.AncientBonusOption}");
                    details.Append(")");
                }

                if (ext.HasGuardian) details.Append(" +PvP");

                if (ext.HasHarmony)
                {
                    byte harmonyType = (byte)((ext.HarmonyOption >> 4) & 0x0F);
                    byte harmonyLevel = (byte)(ext.HarmonyOption & 0x0F);
                    if (harmonyType > 0)
                    {
                        details.Append($" +Har(T:{harmonyType},L:{harmonyLevel})");
                    }
                }

                if (ext.HasSockets && ext.SocketCount > 0)
                {
                    details.Append($" +Socket({ext.SocketCount})");
                }

                details.Append($" (Dur: {ext.Durability})");
                string resultExt = details.ToString().Trim();
                return string.IsNullOrEmpty(resultExt) ? string.Empty : $" {resultExt}";
            }

            byte optionLevelByte = itemData[1]; // Contains level, skill, luck, option bits 0-1
            byte durability = itemData[2];
            byte excByte = dataLength > 3 ? itemData[3] : (byte)0; // Contains excellent options + option bit 2 + item group high bit
            byte ancientByte = dataLength > 4 ? itemData[4] : (byte)0; // Contains ancient set info
            byte groupByte = dataLength > 5 ? itemData[5] : (byte)0; // Contains item group high nibble + 380 option flag
            byte harmonyByte = dataLength > 6 ? itemData[6] : (byte)0; // Contains harmony type + socket bonus type
            byte harmonyLevelByte = dataLength > 7 ? itemData[7] : (byte)0; // Contains harmony level

            // Level
            int level = (optionLevelByte & LevelMask) >> LevelShift;
            if (level > 0) details.Append($" +{level}");

            // Skill
            if ((optionLevelByte & SkillFlagBit) != 0) details.Append(" +Skill");

            // Luck
            if ((optionLevelByte & LuckFlagBit) != 0) details.Append(" +Luck");

            // Option
            int optionLevel = (optionLevelByte & OptionLevelMask);
            if ((excByte & Option3rdBitMask) != 0) optionLevel |= 0b100; // Add the 3rd bit
            if (optionLevel > 0) details.Append($" +{optionLevel * 4} Opt");

            // Excellent Options
            var legacyExcellentOptions = ParseExcellentOptions(excByte);
            if (legacyExcellentOptions.Any()) details.Append($" +Exc({string.Join(",", legacyExcellentOptions)})");

            // Ancient Options
            if ((ancientByte & 0x0F) > 0)
            {
                int setId = ancientByte & AncientDiscriminatorMask;
                int bonusLevel = (ancientByte & AncientBonusLevelMask) >> AncientBonusLevelShift;
                details.Append($" +Anc(Set:{setId}");
                if (bonusLevel > 0) details.Append($",Lvl:{bonusLevel}");
                details.Append(")");
            }

            // Level 380 Option (PvP Option)
            if ((groupByte & GuardianOptionFlag) != 0) details.Append(" +PvP");

            // Harmony Option
            byte legacyHarmonyType = (byte)(harmonyByte & 0xF0);
            byte legacyHarmonyLevel = harmonyLevelByte;
            if (legacyHarmonyType > 0)
            {
                // Placeholder: Mapping harmonyType to name requires a lookup table
                details.Append($" +Har(T:{(legacyHarmonyType >> 4)},L:{legacyHarmonyLevel})");
            }

            // Socket Bonus Option
            byte socketBonusType = (byte)(harmonyByte & 0x0F);
            if (socketBonusType > 0)
            {
                // Placeholder: Mapping socketBonusType to name requires a lookup table
                details.Append($" +SockBonus({socketBonusType})");
            }

            // Socket Options (Assuming S6 item structure)
            if (dataLength >= 12) // Need up to byte 11 for 5 sockets
            {
                var sockets = new List<string>();
                // Socket bytes are typically at indices 7, 8, 9, 10, 11
                for (int i = 7; i < Math.Min(dataLength, 12); i++)
                {
                    byte socketByte = itemData[i];
                    if (socketByte != 0xFF && socketByte != 0xFE)
                    {
                        sockets.Add(ParseSocketOption(socketByte)); // 0xFF=Empty, 0xFE=No Socket
                    }
                }
                if (sockets.Any()) details.Append($" +Socket({string.Join(",", sockets)})");
            }

            // Durability
            details.Append($" (Dur: {durability})");

            string result = details.ToString().Trim();
            return string.IsNullOrEmpty(result) ? string.Empty : $" {result}";
        }

        /// <summary>
        /// Parses the excellent options byte to extract enabled excellent options flags.
        /// </summary>
        /// <param name="excByte">The excellent options byte (typically itemData[3] in S6).</param>
        /// <returns>A list of strings representing the enabled excellent options.</returns>
        private List<string> ParseExcellentOptions(byte excByte)
        {
            var options = new List<string>();
            if ((excByte & ExcManaInc) != 0) options.Add("MP/8");
            if ((excByte & ExcLifeInc) != 0) options.Add("HP/8");
            if ((excByte & ExcSpeedInc) != 0) options.Add("Speed");
            if ((excByte & ExcDmgInc) != 0) options.Add("Dmg%");
            if ((excByte & ExcRateInc) != 0) options.Add("Rate");
            if ((excByte & ExcZenInc) != 0) options.Add("Zen");
            return options;
        }

        /// <summary>
        /// Parses a socket option byte into a readable string (placeholder).
        /// Requires a lookup table mapping byte values to seed sphere types.
        /// </summary>
        /// <param name="socketByte">The socket option byte.</param>
        /// <returns>A string representing the socket option (placeholder).</returns>
        private string ParseSocketOption(byte socketByte)
        {
            // TODO: Implement mapping from socketByte value to actual Seed Sphere name/effect
            return $"S:{socketByte}"; // Placeholder
        }
    }
}
