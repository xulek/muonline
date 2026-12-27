using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets.ServerToClient;
using Client.Main.Core.Utilities;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Client.Main.Core.Client;
using Client.Main.Controllers;
using Client.Main.Controls.UI;
using Client.Main.Models;
using Client.Main.Controls;
using Client.Main.Controls.UI.Game;
using Client.Main.Objects;
using MUnique.OpenMU.Network.Packets;

namespace Client.Main.Networking.PacketHandling.Handlers
{
    /// <summary>
    /// Handles packets related to inventory, items, and money updates.
    /// </summary>
    public class InventoryHandler : IGamePacketHandler
    {
        // ──────────────────────────── Fields ────────────────────────────
        private readonly ILogger<InventoryHandler> _logger;
        private readonly CharacterState _characterState;
        private readonly NetworkManager _networkManager;
        private readonly TargetProtocolVersion _targetVersion;
        private readonly bool _useExtendedItemFormat;

        // ───────────────────────── Constructors ─────────────────────────
        public InventoryHandler(
            ILoggerFactory loggerFactory,
            CharacterState characterState,
            NetworkManager networkManager,
            TargetProtocolVersion targetVersion)
        {
            _logger = loggerFactory.CreateLogger<InventoryHandler>();
            _characterState = characterState;
            _networkManager = networkManager;
            _targetVersion = targetVersion;
            _useExtendedItemFormat = networkManager?.GetCharacterService()?.UseExtendedItemFormat ?? true;
        }

        // ─────────────────────── Packet Handlers ────────────────────────

        [PacketHandler(0x34, PacketRouter.NoSubCode)] // Repair result (S2C)
        public Task HandleRepairResultAsync(Memory<byte> packet)
        {
            // PRECEIVE_REPAIR_GOLD can include padding after its three-byte header.
            if (packet.Length < 7)
            {
                _logger.LogWarning("Repair result packet too short: {Length}", packet.Length);
                return Task.CompletedTask;
            }

            int goldOffset = packet.Length >= 8 ? 4 : 3;
            uint gold = BinaryPrimitives.ReadUInt32LittleEndian(packet.Span.Slice(goldOffset, 4));
            if (gold != 0)
            {
                _characterState.UpdateInventoryZen(gold);
                MuGame.ScheduleOnMainThread(() => SoundController.Instance.PlayBuffer("Sound/iRepair.wav"));
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x10)]  // CharacterInventory
        public Task HandleCharacterInventoryAsync(Memory<byte> packet)
        {
            try
            {
                UpdateInventoryFromPacket(packet.Span);
            }
            catch (Exception ex)
            {
                _characterState.RequireInventoryRefresh();
                _logger.LogError(ex, "Error processing CharacterInventory packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x22, 0xFE)]  // InventoryMoneyUpdate
        public Task HandleInventoryMoneyUpdateAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < InventoryMoneyUpdate.Length)
                {
                    _logger.LogWarning("InventoryMoneyUpdate packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }
                var moneyUpdate = new InventoryMoneyUpdate(packet);
                _logger.LogInformation("Inventory Zen Updated: {Amount}", moneyUpdate.Money);
                _characterState.UpdateInventoryZen(moneyUpdate.Money);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing InventoryMoneyUpdate packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x81, PacketRouter.NoSubCode)]  // VaultMoneyUpdate
        public Task HandleVaultMoneyUpdateAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < VaultMoneyUpdate.Length)
                {
                    _logger.LogWarning("VaultMoneyUpdate packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                var update = new VaultMoneyUpdate(packet);
                _logger.LogInformation("VaultMoneyUpdate: Success={Success}, Vault={Vault}, Inventory={Inventory}", update.Success, update.VaultMoney, update.InventoryMoney);

                _characterState.UpdateInventoryZen(update.InventoryMoney);

                MuGame.ScheduleOnMainThread(() =>
                {
                    VaultControl.Instance.SetVaultZen(update.VaultMoney);

                    if (!update.Success)
                    {
                        RequestDialog.ShowInfo("Vault money transfer failed.");
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing VaultMoneyUpdate packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x22, 0x01)]  // ItemAddedToInventory
        public Task HandleItemAddedToInventoryAsync(Memory<byte> packet)
        {
            if (_targetVersion == TargetProtocolVersion.Season6)
            {
                // Season 6 extended client uses 0x22 without subcodes (slot is in header value).
                return Task.CompletedTask;
            }

            try
            {
                if (packet.Length < 5)
                {
                    _characterState.RequireInventoryRefresh();
                    _logger.LogWarning("ItemAddedToInventory packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                ItemAddedToInventory itemAdded = packet;
                var data = itemAdded.ItemData;
                if (itemAdded.InventorySlot >= 236 || !IsCompleteItem(data))
                {
                    _characterState.RequireInventoryRefresh();
                    _logger.LogWarning("Invalid item added to inventory.");
                    return Task.CompletedTask;
                }

                var item = ItemDataParser.ReadStoredItem(data, _targetVersion);
                _characterState.AddOrUpdateInventoryItem(itemAdded.InventorySlot, item);
                if (_logger.IsEnabled(LogLevel.Information))
                    _logger.LogInformation("Picked up '{ItemName}' into slot {Slot}.", ItemDatabase.GetItemName(item) ?? "Unknown Item", itemAdded.InventorySlot);
                SoundController.Instance.PlayBuffer("Sound/pGetItem.wav");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing ItemAddedToInventory packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x22, PacketRouter.NoSubCode)]  // Catches 0x22 with subcodes not 0x01, or if no subcode, effectively 0xFF
        public Task HandleItemPickupFailedAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < 4) // Header + value/result byte
                {
                    _logger.LogWarning("ItemPickupFailed-like packet (0x22) too short: {Length}", packet.Length);
                    _characterState.ClearPendingPickedItem(); // Clean up just in case
                    ResetPendingPickupObject();
                    return Task.CompletedTask;
                }

                if (_targetVersion == TargetProtocolVersion.Season6 || packet.Span[0] == 0xC3)
                {
                    byte value = packet.Span[3];
                    const byte NotGetItem = 0xFF;
                    const byte GetItemZen = 0xFE;
                    const byte GetItemStacked = 0xFD;

                    if (value == NotGetItem)
                    {
                        _logger.LogInformation("Item pick-up failed (0x22 value=0xFF).");
                        ShowPickupChatMessage("Item pick-up failed.");
                        _characterState.ClearPendingPickedItem();
                        ResetPendingPickupObject();
                        return Task.CompletedTask;
                    }

                    if (value == GetItemZen)
                    {
                        if (packet.Length == ItemPickUpRequestFailed.Length)
                        {
                            ShowPickupChatMessage("Your inventory is full (money limit reached).");
                        }
                        else if (packet.Length >= InventoryMoneyUpdate.Length)
                        {
                            var moneyUpdate = new InventoryMoneyUpdate(packet);
                            bool hadPendingPickup = _characterState.PendingPickupRawId.HasValue;
                            _characterState.UpdateInventoryZen(moneyUpdate.Money);
                            if (hadPendingPickup)
                            {
                                ShowPickupChatMessage($"Picked up Zen. Total: {moneyUpdate.Money:N0}");
                            }
                            else
                            {
                                _logger.LogDebug("Inventory money update (0x22/0xFE) without pending pickup. Suppressing pickup chat message.");
                            }
                        }
                        else
                        {
                            _logger.LogWarning("InventoryMoneyUpdate (0x22 value=0xFE) packet too short: {Length}", packet.Length);
                        }

                        _characterState.ClearPendingPickedItem();
                        ResetPendingPickupObject();
                        return Task.CompletedTask;
                    }

                    if (value == GetItemStacked)
                    {
                        _logger.LogInformation("Item pick-up reported as stacked (0x22 value=0xFD).");
                        _characterState.ClearPendingPickedItem();
                        ResetPendingPickupObject();
                        SoundController.Instance.PlayBuffer("Sound/pGetItem.wav");
                        return Task.CompletedTask;
                    }

                    byte targetSlot = value;
                    int itemDataOffset = 4;
                    if (targetSlot >= 236 || !IsCompleteItem(packet.Span[itemDataOffset..]))
                    {
                        _characterState.RequireInventoryRefresh();
                        _logger.LogWarning("Invalid item data for pick-up into slot {Slot}.", targetSlot);
                        ShowPickupChatMessage("Item pick-up error (invalid item data).");
                        _characterState.ClearPendingPickedItem();
                        ResetPendingPickupObject();
                        return Task.CompletedTask;
                    }

                    var itemData = ItemDataParser.ReadStoredItem(packet.Span[itemDataOffset..], _targetVersion);
                    _characterState.AddOrUpdateInventoryItem(targetSlot, itemData);
                    _characterState.ClearPendingPickedItem();
                    string itemName = ItemDatabase.GetItemName(itemData) ?? "Item";
                    _logger.LogInformation("Item '{ItemName}' picked up successfully into slot {Slot}.", itemName, targetSlot);
                    ShowPickupChatMessage($"Picked up '{itemName}'.");
                    SoundController.Instance.PlayBuffer("Sound/pGetItem.wav");
                    ResetPendingPickupObject();
                    return Task.CompletedTask;
                }

                // Legacy behavior: sub-code indicates failure reason or slot.
                byte subCodeOrSlotByte = packet.Span[3];
                var failReasonEnum = (ItemPickUpRequestFailed.ItemPickUpFailReason)subCodeOrSlotByte;

                string messageToUser = string.Empty;
                MessageType uiMessageType = MessageType.System;

                if (failReasonEnum == ItemPickUpRequestFailed.ItemPickUpFailReason.ItemStacked) // 0xFD
                {
                    _logger.LogInformation("Item pick-up reported as 'Stacked'. Item should be updated by another packet (e.g., durability or inventory list).");
                    _characterState.ClearPendingPickedItem();
                    ResetPendingPickupObject();
                    SoundController.Instance.PlayBuffer("Sound/pGetItem.wav");
                }
                else if (failReasonEnum == ItemPickUpRequestFailed.ItemPickUpFailReason.General) // 0xFF
                {
                    messageToUser = "Item pick-up failed.";
                    _characterState.ClearPendingPickedItem();
                    ResetPendingPickupObject();
                }
                else if (failReasonEnum == ItemPickUpRequestFailed.ItemPickUpFailReason.__MaximumInventoryMoneyReached) // 0xFE
                {
                    messageToUser = "Your inventory is full (money limit reached).";
                    _characterState.ClearPendingPickedItem();
                    ResetPendingPickupObject();
                }
                else // The byte is NOT a known FailReason enum value, assume it's a slot index for SUCCESS.
                {
                    byte targetSlot = subCodeOrSlotByte;
                    ReadOnlySpan<byte> itemDataSpan = packet.Span.Slice(4);

                    if (itemDataSpan.IsEmpty)
                    {
                        _logger.LogWarning("Item pickup 'success' (0x22, Slot: {Slot}) received, but item data is empty.", targetSlot);
                        messageToUser = "Item pick-up error (missing item data).";
                        _characterState.ClearPendingPickedItem();
                        ResetPendingPickupObject();
                    }
                    else if (_characterState.CommitStashedItem(targetSlot))
                    {
                        string itemName = "Unknown Item";
                        if (_characterState.GetInventoryItems().TryGetValue(targetSlot, out var committedItemData))
                        {
                            itemName = ItemDatabase.GetItemName(committedItemData) ?? "Item";
                        }
                        _logger.LogInformation("Item '{ItemName}' picked up successfully into slot {Slot} (via 0x22, SubCode={SubCode:X2} interpreted as slot).", itemName, targetSlot, targetSlot);
                        SoundController.Instance.PlayBuffer("Sound/pGetItem.wav");
                        messageToUser = $"Item '{itemName}' picked up successfully into slot {targetSlot}";
                        ResetPendingPickupObject();
                    }
                    else
                    {
                        _logger.LogError("Failed to commit stashed item for slot {Slot} after receiving 'success' type message (0x22, SubCode={SubCode:X2}). No pending item data was stashed by client?", targetSlot, targetSlot);
                        messageToUser = "Item pick-up error (client state issue).";
                        _characterState.ClearPendingPickedItem();
                        ResetPendingPickupObject();
                    }
                }

                if (!string.IsNullOrEmpty(messageToUser))
                {
                    _logger.LogWarning("Item Pickup Issue: {Message}", messageToUser);
                    ShowPickupChatMessage(messageToUser, uiMessageType);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing ItemPickupFailed-like packet (0x22).");
                _characterState.ClearPendingPickedItem(); // Ensure cleanup on any exception.
                ResetPendingPickupObject();
            }
            return Task.CompletedTask;
        }

        private void ShowPickupChatMessage(string message, MessageType messageType = MessageType.System)
        {
            MuGame.ScheduleOnMainThread(() =>
            {
                var gameScene = MuGame.Instance?.ActiveScene as Client.Main.Scenes.GameScene;
                gameScene?.ChatLog?.AddMessage("System", message, messageType);
            });
        }

        private void ResetPendingPickupObject()
        {
            ushort? rawId = _characterState.PendingPickupRawId;
            _characterState.ClearPendingPickupRawId();
            if (!rawId.HasValue)
                return;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (MuGame.Instance?.ActiveScene?.World is not WalkableWorldControl world)
                    return;

                ushort masked = (ushort)(rawId.Value & 0x7FFF);
                DroppedItemObject obj = null;
                var droppedItems = world.DroppedItems;
                for (int i = 0; i < droppedItems.Count; i++)
                {
                    var candidate = droppedItems[i];
                    if (candidate != null && candidate.NetworkId == masked)
                    {
                        obj = candidate;
                        break;
                    }
                }
                obj?.ResetPickupState();
            });
        }

        [PacketHandler(0x28, PacketRouter.NoSubCode)]  // ItemRemoved
        public Task HandleItemRemovedAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < ItemRemoved.Length)
                {
                    _logger.LogWarning("ItemRemoved packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }
                var removed = new ItemRemoved(packet);
                _characterState.RemoveInventoryItem(removed.InventorySlot);
                _logger.LogInformation("Removed item from slot {Slot}.", removed.InventorySlot);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing ItemRemoved packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x24, PacketRouter.NoSubCode)]  // ItemMoved / ItemMoveRequestFailed
        public Task HandleItemMovedOrFailedAsync(Memory<byte> packet)
        {
            try
            {
                var span = packet.Span;
                if (span.Length < 4 || span[0] is not (0xC1 or 0xC3) || span[1] != span.Length || span[2] != 0x24)
                {
                    _logger.LogWarning("Invalid item move header.");
                    return Task.CompletedTask;
                }

                if (span[3] == 0xFF)
                {
                    // The client keeps the original item until confirmation. A rejection may
                    // carry no item data, so rebuild the preview from the unchanged storage.
                    if (!_characterState.TryFinishStorageMove(null, 0, null, out var failed))
                        return Task.CompletedTask;

                    MuGame.ScheduleOnMainThread(() =>
                    {
                        if (failed.IsShop)
                            RequestDialog.ShowInfo("The server rejected the shop item move.");
                        else if (MuGame.Instance?.ActiveScene is Client.Main.Scenes.GameScene scene)
                            scene.ChatLog?.AddMessage("System", "Moving the item failed.", MessageType.Error);
                    });
                    return Task.CompletedTask;
                }

                if (span.Length <= 5)
                {
                    _logger.LogWarning("Item move confirmation has no item data.");
                    return Task.CompletedTask;
                }

                ItemMoved moved = packet;
                var target = moved.TargetStorageType;
                byte slot = moved.TargetSlot;
                if (target is not (ItemStorageKind.Inventory or ItemStorageKind.PlayerShop or ItemStorageKind.Vault or ItemStorageKind.Trade)
                    && !ChaosMixControl.IsMixStorage(target))
                {
                    _logger.LogWarning("Unknown move destination {Storage}.", target);
                    return Task.CompletedTask;
                }

                var data = span[5..];
                if (!IsCompleteItem(data))
                {
                    _logger.LogWarning("Invalid item data in move confirmation.");
                    return Task.CompletedTask;
                }

                // 0x24 is an acknowledgement. Independent inventory updates have their own handlers.
                if (!_characterState.TryFinishStorageMove(target, slot, ItemDataParser.ReadStoredItem(data, _targetVersion), out _))
                    _logger.LogWarning("Unmatched move confirmation for {Storage}[{Slot}].", target, slot);
            }
            catch (Exception ex)
            {
                _characterState.RequireInventoryRefresh();
                _logger.LogError(ex, "Error parsing ItemMoved/Failed (0x24) packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x23, PacketRouter.NoSubCode)]  // DropItemRequest result (ack)
        public Task HandleDropItemAckAsync(Memory<byte> packet)
        {
            try
            {
                var span = packet.Span;
                if (span.Length < 5 || span[0] != 0xC1 || span[2] != 0x23)
                {
                    if (_logger.IsEnabled(LogLevel.Warning))
                        _logger.LogWarning("Unexpected DropItem ack format. Data: {Data}", Convert.ToHexString(span));
                    return Task.CompletedTask;
                }

                bool success = span[3] != 0;
                byte slot = span[4];
                if (success)
                {
                    _characterState.RemoveInventoryItem(slot);
                    _logger.LogInformation("DropItem ACK: Removed slot {Slot} from inventory.", slot);
                }
                else
                {
                    _logger.LogWarning("DropItem ACK: Server reported failure for slot {Slot}", slot);
                    // Force refresh to re-show the item and inform user
                    MuGame.ScheduleOnMainThread(() =>
                    {
                        _characterState.RaiseInventoryChanged();
                        var gameScene = MuGame.Instance?.ActiveScene as Client.Main.Scenes.GameScene;
                        gameScene?.ChatLog?.AddMessage("System", "Dropping the item failed.", Client.Main.Models.MessageType.Error);
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing DropItem ack (0x23).");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x2A, PacketRouter.NoSubCode)]  // ItemDurabilityChanged
        public Task HandleItemDurabilityChangedAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < ItemDurabilityChanged.Length)
                {
                    _logger.LogWarning("ItemDurabilityChanged packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }
                var update = new ItemDurabilityChanged(packet);
                _characterState.UpdateItemDurability(update.InventorySlot, update.Durability);
                _logger.LogInformation("Durability updated for slot {Slot}: {Durability}", update.InventorySlot, update.Durability);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing ItemDurabilityChanged packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x26, 0xFD)]  // ItemConsumptionFailed
        public Task HandleItemConsumptionFailedAsync(Memory<byte> packet)
        {
            try
            {
                uint hp = 0, sd = 0;
                bool extended = packet.Length >= ItemConsumptionFailedExtended.Length && _targetVersion == TargetProtocolVersion.Season6;
                if (extended)
                {
                    var stats = new ItemConsumptionFailedExtended(packet);
                    hp = stats.Health;
                    sd = stats.Shield;
                    _logger.LogDebug("Parsing ItemConsumptionFailed (Extended).");
                }
                else if (packet.Length >= ItemConsumptionFailed.Length)
                {
                    var stats = new ItemConsumptionFailed(packet);
                    hp = stats.Health;
                    sd = stats.Shield;
                    _logger.LogDebug("Parsing ItemConsumptionFailed (Standard).");
                }
                else
                {
                    _logger.LogWarning("ItemConsumptionFailed packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.UpdateCurrentHealthShield(hp, sd);
                _logger.LogWarning("Item consumption failed. Current HP: {HP}, SD: {SD}", hp, sd);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing ItemConsumptionFailed packet.");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x14)]  // InventoryItemUpgraded
        public Task HandleInventoryItemUpgradedAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < 6 || packet.Span[4] >= 236 || !IsCompleteItem(packet.Span[5..]))
                {
                    _characterState.RequireInventoryRefresh();
                    _logger.LogWarning("Invalid InventoryItemUpgraded packet ({Length} bytes).", packet.Length);
                    return Task.CompletedTask;
                }

                byte slot = packet.Span[4];
                var data = ItemDataParser.ReadStoredItem(packet.Span[5..], _targetVersion);
                _characterState.AddOrUpdateInventoryItem(slot, data);
                if (_logger.IsEnabled(LogLevel.Information))
                    _logger.LogInformation("Item upgraded in slot {Slot}: {ItemName}", slot, ItemDatabase.GetItemName(data) ?? "Unknown Item");
                if (_targetVersion == TargetProtocolVersion.Season6 && GetModifiedItemSound(data) is { } sound)
                    MuGame.ScheduleOnMainThread(() => SoundController.Instance.PlayBuffer(sound));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing InventoryItemUpgraded packet.");
            }

            return Task.CompletedTask;
        }

        // ────────────────────────── Helpers ────────────────────────────

        // ReceiveModifyItemExtended: Lost Map and the related event item have
        // a distinct sound. The original suppresses the default in its gamble
        // shop, which is not implemented in this client.
        private static string GetModifiedItemSound(byte[] itemData)
        {
            if (!ItemDatabase.TryGetItemGroupAndNumber(itemData, out byte group, out short number))
                return null;
            return group == 14 && number is 28 or 111 ? "Sound/kundunitem.wav" : "Sound/eGem.wav";
        }

        /// <summary>
        /// Parses the inventory packet and updates CharacterState accordingly.
        /// </summary>
        private void UpdateInventoryFromPacket(ReadOnlySpan<byte> span)
        {
            if (!TryReadInventory(span, out var items))
            {
                _characterState.RequireInventoryRefresh();
                _logger.LogWarning("Rejected incomplete or inconsistent inventory snapshot ({Length} bytes).", span.Length);
                return;
            }

            if (!_characterState.TryReplaceInventory(items))
            {
                _logger.LogWarning("Inventory snapshot deferred while an item move is pending.");
                return;
            }
            _logger.LogInformation("Updated inventory ({Version}): {Count} items.", _targetVersion, items.Count);
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                foreach (var (slot, data) in items)
                    _logger.LogDebug("Slot {Slot}: {Name} (DataLen: {Len})", slot, ItemDatabase.GetItemName(data) ?? "Unknown Item", data.Length);
            }
        }

        private bool IsCompleteItem(ReadOnlySpan<byte> data) =>
            ItemDataParser.IsCompleteItem(data, _targetVersion, _useExtendedItemFormat);

        private bool TryReadInventory(ReadOnlySpan<byte> span, out ConcurrentDictionary<byte, byte[]> items)
        {
            items = null;
            if (span.Length < 5) return false;

            int pos, count;
            bool wide = span[0] is 0xC2 or 0xC4;
            if (wide)
            {
                if (span.Length < 6 || span[3] != 0xF3 || span[4] != 0x10 ||
                    BinaryPrimitives.ReadUInt16BigEndian(span[1..]) != span.Length) return false;
                count = span[5];
                pos = 6;
            }
            else if (_targetVersion == TargetProtocolVersion.Season6)
            {
                if (span.Length < 6 || span[0] is not (0xC1 or 0xC3) || span[1] != span.Length ||
                    span[2] != 0xF3 || span[3] != 0x10) return false;
                count = BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);
                pos = 6;
            }
            else
            {
                if (span[0] != 0xC1 || span[1] != span.Length ||
                    (span[2] != 0x10 && !(span[2] == 0xF3 && span[3] == 0x10))) return false;
                count = span[4];
                pos = 5;
            }

            // An 11-byte and a 13-byte extended item have the same total length as
            // two fixed-size items. OpenMU uses wide lists for its compact items too.
            int dataSize = _targetVersion switch
            {
                TargetProtocolVersion.Season6 => _useExtendedItemFormat ? 0 : 12,
                TargetProtocolVersion.Version097 => wide && span.Length - pos != count * 12 ? 4 : 11,
                TargetProtocolVersion.Version075 => wide && span.Length - pos != count * 8 ? 3 : 7,
                _ => -1
            };
            if (dataSize < 0 || count > 236) return false;

            items = new ConcurrentDictionary<byte, byte[]>();
            for (int i = 0; i < count; i++)
            {
                if (pos >= span.Length) return false;
                byte slot = span[pos++];
                if (slot >= 236) return false;
                int length = dataSize;
                if (length == 0 && !ItemDataParser.TryGetExtendedItemLength(span[pos..], out length))
                    return false;
                if (length > span.Length - pos) return false;
                var data = span.Slice(pos, length);
                if (!items.TryAdd(slot, ItemDataParser.ReadStoredItem(data, _targetVersion))) return false;
                pos += length;
            }
            return pos == span.Length;
        }
    }
}
