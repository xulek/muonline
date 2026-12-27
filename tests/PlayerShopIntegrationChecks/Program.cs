using Client.Main.Core.Client;
using Client.Main.Configuration;
using Client.Main.Controls.UI;
using Client.Main.Controls.UI.Game;
using Client.Main.Networking;
using Microsoft.Xna.Framework;
using Client.Main.Core.Utilities;
using Client.Main.Networking.PacketHandling.Handlers;
using Microsoft.Extensions.Logging.Abstractions;
using Client.Main.Controls.UI.Game.Inventory;
using Client.Main.Networking.PacketHandling;
using System.Reflection;
using System.Buffers;
using MUnique.OpenMU.Network.Packets;

// The last classic storage page has four real rows. Its coordinates are local to the page.
UiThemeManager.Initialize("Classic");
var vault = VaultControl.Instance;
var setPage = typeof(VaultControl).GetMethod("SetSeason6Page", BindingFlags.Instance | BindingFlags.NonPublic)!;
var mapSlot = typeof(VaultControl).GetMethod("GetServerSlotForVisualSlot", BindingFlags.Instance | BindingFlags.NonPublic)!;
int ServerSlot(int x, int y) => (int)mapSlot.Invoke(vault, new object[] { new Point(x, y) })!;
var oneCell = new InventoryItem(new ItemDefinition(1, "Single", 1, 1, ""), Point.Zero);
var twoRows = new InventoryItem(new ItemDefinition(2, "Tall", 1, 2, ""), Point.Zero);
if (ServerSlot(0, 0) != 0 || ServerSlot(7, 10) != 87)
    throw new Exception("Classic storage page one changed slot numbering.");
setPage.Invoke(vault, new object[] { 1 });
if (ServerSlot(0, 0) != 88 || ServerSlot(7, 3) != 119 || !vault.CanPlaceAt(new Point(7, 3), oneCell) ||
    vault.CanPlaceAt(new Point(0, 4), oneCell) || vault.CanPlaceAt(new Point(0, 3), twoRows))
    throw new Exception("Classic page two aliases page one or accepts an item past the last server row.");
UiThemeManager.Initialize("Modern");
if (ServerSlot(7, 14) != 119 || !vault.CanPlaceAt(new Point(7, 14), oneCell))
    throw new Exception("Modern storage no longer addresses all 15 rows on one page.");

var closeWriter = new ArrayBufferWriter<byte>();
var closeLength = PacketBuilder.BuildPlayerShopClosePacket(closeWriter);
if (!closeWriter.WrittenMemory.IsEmpty) throw new Exception("PacketBuilder must leave advancing to the connection.");
var closeBytes = closeWriter.GetMemory(closeLength).Span[..closeLength];
if (!closeBytes.SequenceEqual(new byte[] { 0xC3, 4, 0x3F, 0x03 }))
    throw new Exception("The shop close request did not initialize its protocol header.");
var moveWriter = new ArrayBufferWriter<byte>();
var moveLength = PacketBuilder.BuildPlayerShopMovePacket(moveWriter, 12, 204);
var moveBytes = moveWriter.GetMemory(moveLength).Span[..moveLength];
if (!moveBytes.SequenceEqual(new byte[] { 0xC3, 7, 0x24, 0, 12, 4, 204 }))
    throw new Exception("Shop move did not use the extended Season 6 protocol and absolute slots.");
var returnWriter = new ArrayBufferWriter<byte>();
var returnLength = PacketBuilder.BuildPlayerShopMovePacket(returnWriter, 204, 12);
if (!returnWriter.GetMemory(returnLength).Span[..returnLength].SequenceEqual(new byte[] { 0xC3, 7, 0x24, 4, 204, 0, 12 }))
    throw new Exception("Returning a shop item used the wrong source or destination storage.");

foreach (var (methodName, expected) in new[] { ("HandlePlayerShopListAsync", (byte)0x05), ("HandlePlayerShopListUpdateAsync", (byte)0x13), ("HandlePlayerShopBuyResultAsync", (byte)0x06) })
{
    var attribute = typeof(ShopHandler).GetMethod(methodName)!.GetCustomAttribute<PacketHandlerAttribute>();
    if (attribute == null || attribute.MainCode != 0x3F || attribute.SubCode != expected)
        throw new Exception($"Incorrect router registration for {methodName}.");
}

var state = new CharacterState(NullLoggerFactory.Instance);
var handler = new ShopHandler(NullLoggerFactory.Instance, state, null, TargetProtocolVersion.Season6);
byte[] success = [0xC1, 13, 0x3F, 0x06, 0x34, 0x12, 1, 25, 0x44, 0, 0, 0, 0];
await handler.HandlePlayerShopBuyResultAsync(success);
if (!state.GetInventoryItems().TryGetValue(25, out var item) || !item.SequenceEqual(success[8..]))
    throw new Exception("Successful purchase did not add the server item to the inventory.");
var paddedSuccess = new byte[23];
success.CopyTo(paddedSuccess, 0);
paddedSuccess[1] = (byte)paddedSuccess.Length;
await handler.HandlePlayerShopBuyResultAsync(paddedSuccess);
if (!state.GetInventoryItems().TryGetValue(25, out item) || !item.SequenceEqual(success[8..]))
    throw new Exception("Fixed-size purchase response did not preserve the actual item data.");
byte[] failure = [0xC1, 8, 0x3F, 0x06, 0x34, 0x12, 7, 0];
await handler.HandlePlayerShopBuyResultAsync(failure);
await handler.HandlePlayerShopBuyResultAsync(success[..12]);
if (state.GetInventoryItems().Count != 1)
    throw new Exception("Failed or malformed response changed the inventory.");
foreach (var version in new[] { TargetProtocolVersion.Version075, TargetProtocolVersion.Version097 })
{
    var legacyState = new CharacterState(NullLoggerFactory.Instance);
    var legacyHandler = new ShopHandler(NullLoggerFactory.Instance, legacyState, null, version);
    byte[] raw = version == TargetProtocolVersion.Version075 ? [0xE3, 0, 9] : [0xC3, 0, 9, 0x80];
    byte[] legacyPurchase = [0xC1, 21, 0x3F, 6, 1, 0x12, 0x34, .. new byte[13], 30];
    legacyPurchase.AsSpan(7, 13).Fill(0xFF); // OpenMU only overwrites the active serializer's prefix.
    raw.CopyTo(legacyPurchase, 7);
    await legacyHandler.HandlePlayerShopBuyResultAsync(legacyPurchase);
    if (!legacyState.GetInventoryItems().TryGetValue(30, out var legacyItem) ||
        !ItemDatabase.TryGetItemGroupAndNumber(legacyItem, out var group, out var number) || group != 14 || number != 3)
        throw new Exception($"{version} purchase lost the compact item identity.");
    var writer = new ArrayBufferWriter<byte>();
    writer.Advance(PacketBuilder.BuildItemMoveRequestPacket(writer, ItemStorageKind.Inventory, 30, legacyItem,
        ItemStorageKind.Vault, 8, version));
    byte[] expected = [0xC3, (byte)(7 + raw.Length), 0x24, 0, 30, .. raw, (byte)ItemStorageKind.Vault, 8];
    if (!writer.WrittenSpan.SequenceEqual(expected))
        throw new Exception($"{version} shop padding shifted the destination of the next move.");
}
var window = new PlayerShopControl();
var offers = new List<(byte Slot, byte[] ItemData, uint Price)> { (204, [0x44, 0, 0, 0, 0], 100) };
window.ExpectShop(10);
if (window.AcceptList(11, "Other", "Other", offers, false))
    throw new Exception("An unsolicited shop response opened a different seller's offer.");
if (!window.AcceptList(10, "Seller", "Shop", offers, false) || !window.Visible)
    throw new Exception("Requested shop did not open.");
if (window.AcceptList(11, "Other", "Other", offers, true))
    throw new Exception("An unrelated update replaced the visible shop.");
window.PurchaseFinished(11, true);
if (!window.Visible) throw new Exception("Unrelated purchase closed the shop.");
window.PurchaseFinished(10, true);
if (window.Visible) throw new Exception("Successful purchase left a stale offer open.");
if (window.AcceptList(10, "Seller", "Shop", offers, true))
    throw new Exception("Late update reopened a closed shop.");

var inventoryHandler = new InventoryHandler(NullLoggerFactory.Instance, state, null, TargetProtocolVersion.Season6);
byte[] movingItem = [0x44, 0, 0, 0, 0];
state.AddOrUpdateInventoryItem(12, movingItem);
if (!state.TryBeginPlayerShopMove(12, 204)) throw new Exception("Could not begin shop move.");
if (state.TryBeginPlayerShopMove(13, 205)) throw new Exception("Concurrent shop move accepted.");
await inventoryHandler.HandleItemMovedOrFailedAsync(new byte[] { 0xC3, 5, 0x24, 0, 204 });
if (!state.IsPlayerShopMovePending || !state.GetInventoryItems().ContainsKey(12))
    throw new Exception("A truncated acknowledgement consumed the move or lost the source item.");
byte[] moveAck = [0xC3, 10, 0x24, 0, 204, 0x44, 0, 0, 0, 0];
await inventoryHandler.HandleItemMovedOrFailedAsync(moveAck);
if (state.GetInventoryItems().ContainsKey(12) || !state.GetInventoryItems().ContainsKey(204))
    throw new Exception("Confirmed move did not transfer the item to the shop slot.");
if (!state.TryBeginPlayerShopMove(204, 12)) throw new Exception("Could not begin returning item.");
byte[] rejectMove = [0xC3, 9, 0x24, 0xFF, 0x44, 0, 0, 0, 0];
await inventoryHandler.HandleItemMovedOrFailedAsync(rejectMove);
if (!state.GetInventoryItems().ContainsKey(204) || state.GetInventoryItems().ContainsKey(12))
    throw new Exception("Rejected move changed the authoritative item location.");
if (!state.TryBeginPlayerShopMove(204, 12)) throw new Exception("Rejected move did not release pending state.");
byte[] returnAck = [0xC3, 10, 0x24, 0, 12, 0x44, 0, 0, 0, 0];
await inventoryHandler.HandleItemMovedOrFailedAsync(returnAck);
if (state.GetInventoryItems().ContainsKey(204) || !state.GetInventoryItems().ContainsKey(12))
    throw new Exception("Confirmed return did not restore the inventory item.");
var results = new List<(byte From, byte To, uint Price, bool Success)>();
state.PlayerShopPriceResult += (from, to, price, ok) => results.Add((from, to, price, ok));
if (state.TryBeginPlayerShopPrice(12, 204, 0)) throw new Exception("Zero price accepted.");
if (!state.TryBeginPlayerShopPrice(12, 204, 123456)) throw new Exception("Could not begin pricing.");
if (state.TryBeginPlayerShopPrice(12, 205, 100)) throw new Exception("Concurrent pricing accepted.");
await handler.HandlePlayerShopPriceResponseAsync(new byte[] { 0xC3, 6, 0x3F, 0x01, 1, 13 });
if (results.Count != 0) throw new Exception("Price acknowledgement for another item was accepted.");
await handler.HandlePlayerShopPriceResponseAsync(new byte[] { 0xC3, 5, 0x3F, 0x01, 1 });
if (results.Count != 0) throw new Exception("Truncated price acknowledgement was accepted.");
await handler.HandlePlayerShopPriceResponseAsync(new byte[] { 0xC3, 6, 0x3F, 0x01, 1, 12 });
if (results.Count != 1 || results[0] != (12, 204, 123456u, true)) throw new Exception("Price confirmation did not preserve the intended move.");
if (!state.TryBeginPlayerShopPrice(12, 204, 9)) throw new Exception("Price confirmation did not release pending state.");
await handler.HandlePlayerShopPriceResponseAsync(new byte[] { 0xC3, 6, 0x3F, 0x01, 3, 12 });
if (results.Count != 2 || results[1].Success) throw new Exception("Price rejection was not reported.");
state.Id = 0x1234;
await handler.HandlePlayerShopOpenResponseAsync(new byte[] { 0xC1, 5, 0x3F, 2, 1 });
if (!state.IsPlayerShopOpen) throw new Exception("Successful shop opening not reflected in state.");
await inventoryHandler.HandleCharacterInventoryAsync(new byte[] { 0xC4, 0, 12, 0xF3, 0x10, 1, 12, 0x44, 0, 0, 0, 0 });
if (!state.IsPlayerShopOpen) throw new Exception("Refreshing inventory closed an active shop without a close response.");
if (state.TryBeginPlayerShopPrice(12, 204, 100)) throw new Exception("An open shop permitted a price change.");
if (state.TryBeginPlayerShopMove(12, 204)) throw new Exception("An open shop permitted an item move.");
await handler.HandlePlayerShopClosedAsync(new byte[] { 0xC1, 7, 0x3F, 3, 1, 0x12, 0x35 });
if (!state.IsPlayerShopOpen) throw new Exception("Closing another player's shop closed our shop.");
await handler.HandlePlayerShopClosedAsync(new byte[] { 0xC1, 7, 0x3F, 3, 0, 0x12, 0x34 });
if (!state.IsPlayerShopOpen) throw new Exception("Failed close changed shop state.");
await handler.HandlePlayerShopClosedAsync(new byte[] { 0xC1, 7, 0x3F, 3, 1, 0x12, 0x34 });
if (state.IsPlayerShopOpen) throw new Exception("Successful shop close not reflected in state.");
using (var sellerWindow = new OwnPlayerShopControl(state))
{
    if (sellerWindow.Visible) throw new Exception("Seller window unexpectedly starts open.");
    sellerWindow.Show();
    if (!sellerWindow.Visible) throw new Exception("Seller window did not open.");
}
using (var emptySeller = new OwnPlayerShopControl(new CharacterState(NullLoggerFactory.Instance)))
{
    var canPlace = typeof(OwnPlayerShopControl).GetMethod("CanPlace", BindingFlags.Instance | BindingFlags.NonPublic)!;
    bool Fits(int x, int y, int width, int height) => (bool)canPlace.Invoke(emptySeller, new object[] { x, y, width, height })!;
    if (!Fits(6, 2, 2, 2) || Fits(7, 2, 2, 2) || Fits(6, 3, 2, 2) || Fits(0, 0, 0, 1))
        throw new Exception("Shop placement accepted an item outside the grid or rejected a valid boundary placement.");
}
var shopUi = typeof(OwnPlayerShopControl).Assembly.GetType("Client.Main.Controls.UI.Game.Inventory.PlayerShopUi")!;
var tryParseZen = shopUi.GetMethod("TryParseZen", BindingFlags.Static | BindingFlags.Public)!;
uint? ParseZen(string text)
{
    var args = new object[] { text, 0u };
    return (bool)tryParseZen.Invoke(null, args)! ? (uint)args[1] : null;
}
if (ParseZen("1500") != 1500 || ParseZen("2,000,000") != 2_000_000 || ParseZen("2 000 000") != 2_000_000 ||
    ParseZen("500k") != 500_000 || ParseZen("1.5kk") != 1_500_000 || ParseZen("1,5kk") != 1_500_000 ||
    ParseZen("2m") != 2_000_000 || ParseZen("1kkk") != 1_000_000_000 || ParseZen("2147483647") != int.MaxValue)
    throw new Exception("Valid Zen amounts were parsed incorrectly.");
if (ParseZen("") != null || ParseZen("0") != null || ParseZen("k") != null || ParseZen("abc") != null ||
    ParseZen("2147483648") != null || ParseZen("3kkk") != null || ParseZen("0.0001k") != null)
    throw new Exception("Invalid Zen amounts were accepted.");
var formatShort = shopUi.GetMethod("FormatZenShort", BindingFlags.Static | BindingFlags.Public)!;
string Short(uint value) => (string)formatShort.Invoke(null, new object[] { value })!;
if (Short(950) != "950" || Short(25_000) != "25k" || Short(1_500_000) != "1.5kk" || Short(1_999_999) != "1.9kk" || Short(2_000_000_000) != "2kkk")
    throw new Exception("Compact Zen formatting is wrong.");
// A trade slot and an equipped slot may have the same number. Neither an acknowledgement
// nor a rejection may replace the weapon or recalculate server-provided speeds.
var moves = new CharacterState(NullLoggerFactory.Instance);
var mover = new InventoryHandler(NullLoggerFactory.Instance, moves, null, TargetProtocolVersion.Season6);
byte[] weapon = [0x10, 0x01, 0, 50, 0];
byte[] other = [0xE0, 0x0F, 0, 1, 0];
moves.AddOrUpdateInventoryItem(0, weapon);
moves.AddOrUpdateInventoryItem(12, movingItem);
moves.AddOrUpdateInventoryItem(13, other);
moves.UpdateAttackSpeeds(77, 88);
int equipmentChanges = 0;
moves.EquipmentChanged += () => equipmentChanges++;
byte[] Moved(ItemStorageKind target, byte slot, byte[] raw)
    => [0xC3, (byte)(5 + raw.Length), 0x24, (byte)target, slot, .. raw];
void CheckWeapon()
{
    if (!moves.GetInventoryItems()[0].SequenceEqual(weapon) || equipmentChanges != 0 ||
        moves.AttackSpeed != 77 || moves.MagicSpeed != 88)
        throw new Exception("A storage operation overwrote equipped gear or changed combat speeds.");
}

if (!moves.TryBeginStorageMove(ItemStorageKind.Inventory, 12, ItemStorageKind.Trade, 0))
    throw new Exception("Could not begin a trade offer.");
await mover.HandleItemMovedOrFailedAsync(rejectMove);
if (moves.IsStorageMovePending || !moves.HasInventoryItem(12) || moves.GetMyTradeItems().Count != 0)
    throw new Exception("A rejected offer left the item in trade.");
CheckWeapon();
if (!moves.TryBeginStorageMove(ItemStorageKind.Inventory, 12, ItemStorageKind.Trade, 0))
    throw new Exception("Rejecting an offer blocked the next trade move.");
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 0, movingItem));
await mover.HandleItemMovedOrFailedAsync(Moved((ItemStorageKind)0xFE, 0, movingItem));
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Trade, 0, other));
if (!moves.IsStorageMovePending || !moves.HasInventoryItem(12))
    throw new Exception("A different storage or item consumed the pending offer.");
bool? tradeHasItemWhenInventoryChanges = null;
void ObserveOffer() => tradeHasItemWhenInventoryChanges = moves.GetMyTradeItems().ContainsKey(0);
moves.InventoryChanged += ObserveOffer;
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Trade, 0, movingItem));
moves.InventoryChanged -= ObserveOffer;
if (tradeHasItemWhenInventoryChanges != true || moves.HasInventoryItem(12) || !moves.GetMyTradeItems()[0].SequenceEqual(movingItem))
    throw new Exception("Views must see both sides of the transfer when inventory removal is published.");
CheckWeapon();
if (!moves.TryBeginStorageMove(ItemStorageKind.Trade, 0, ItemStorageKind.Inventory, 12))
    throw new Exception("Could not begin a trade return.");
await mover.HandleItemMovedOrFailedAsync(rejectMove);
if (!moves.GetMyTradeItems().ContainsKey(0) || moves.HasInventoryItem(12))
    throw new Exception("A rejected trade return changed ownership.");
if (!moves.TryBeginStorageMove(ItemStorageKind.Trade, 0, ItemStorageKind.Inventory, 12))
    throw new Exception("Could not retry the return.");
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 12, movingItem));
if (moves.GetMyTradeItems().Count != 0 || !moves.GetInventoryItems()[12].SequenceEqual(movingItem))
    throw new Exception("Returning the offer must remove the trade entry.");
CheckWeapon();

foreach (var crafting in new[] { ItemStorageKind.SeedSphereCrafting, ItemStorageKind.SeedUnmountCrafting,
                                 ItemStorageKind.LuckyItemTrade, ItemStorageKind.LuckyItemRefinery })
{
    if (!moves.TryBeginStorageMove(ItemStorageKind.Inventory, 12, crafting, 0))
        throw new Exception($"Could not begin a move into {crafting}.");
    await mover.HandleItemMovedOrFailedAsync(Moved(crafting, 0, movingItem));
    if (moves.IsStorageMovePending || moves.HasInventoryItem(12) || !moves.GetChaosMachineItems().ContainsKey(0))
        throw new Exception($"An acknowledgement for {crafting} must work even when its NPC shares a window.");
    if (!moves.TryBeginStorageMove(crafting, 0, ItemStorageKind.Inventory, 12))
        throw new Exception($"Could not return the item from {crafting}.");
    await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 12, movingItem));
    if (moves.IsStorageMovePending || !moves.HasInventoryItem(12) || moves.GetChaosMachineItems().Count != 0)
        throw new Exception($"Returning from {crafting} must remove the crafting entry.");
}

if (!moves.StashPendingInventoryMove(12, 14) || moves.StashPendingInventoryMove(13, 15) ||
    moves.TryBeginStorageMove(ItemStorageKind.Vault, 0, ItemStorageKind.Inventory, 15) ||
    moves.TryBeginPlayerShopMove(13, 204))
    throw new Exception("A second request was allowed to overwrite the unresolved source slot.");
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 15, other));
if (moves.PendingMoveFromSlot != 12 || moves.HasInventoryItem(15))
    throw new Exception("An out-of-order acknowledgement consumed the wrong move.");
var observedCounts = new List<int>();
moves.InventoryChanged += () => observedCounts.Add(moves.GetInventoryItems().Count);
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 14, movingItem));
if (observedCounts is not [3] || moves.StashPendingInventoryMove(12, 15))
    throw new Exception("A move published an empty source before writing its destination or allowed dragging a stale item.");
if (!moves.StashPendingInventoryMove(13, 15)) throw new Exception("The confirmed move did not release its slot.");
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 14, movingItem));
await mover.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 15, other));
var resolved = moves.GetInventoryItems();
if (resolved.Count != 3 || !resolved[14].SequenceEqual(movingItem) || !resolved[15].SequenceEqual(other))
    throw new Exception("Late confirmations duplicated an item or removed another item's source.");
CheckWeapon();

// One complete snapshot must trigger one refresh, including when a previous move never replied.
var imported = new CharacterState(NullLoggerFactory.Instance);
var importer = new InventoryHandler(NullLoggerFactory.Instance, imported, null, TargetProtocolVersion.Season6);
int inventoryEvents = 0, equipmentEvents = 0;
imported.InventoryChanged += () => inventoryEvents++;
imported.EquipmentChanged += () => equipmentEvents++;
byte[] full = new byte[6 + 64 * 6];
full[0] = 0xC4;
full[1] = (byte)(full.Length >> 8);
full[2] = (byte)full.Length;
full[3] = 0xF3;
full[4] = 0x10;
full[5] = 64;
for (int i = 0; i < 64; i++)
{
    full[6 + i * 6] = (byte)(i == 0 ? 0 : i + 11);
    movingItem.CopyTo(full, 7 + i * 6);
}
await importer.HandleCharacterInventoryAsync(full);
if (inventoryEvents != 1 || equipmentEvents != 1 || imported.GetInventoryItems().Count != 64)
    throw new Exception("A full inventory must be published once after all 64 entries are ready.");
if (!imported.StashPendingInventoryMove(12, 80)) throw new Exception("Could not stage a delayed move.");
var truncated = full[..^1];
truncated[2] = (byte)truncated.Length;
truncated[6] = 90;
await importer.HandleCharacterInventoryAsync(truncated);
var duplicate = full.ToArray();
duplicate[^6] = 0;
await importer.HandleCharacterInventoryAsync(duplicate);
var invalidSlot = full.ToArray();
invalidSlot[^6] = 236;
await importer.HandleCharacterInventoryAsync(invalidSlot);
if (inventoryEvents != 1 || equipmentEvents != 1 || imported.GetInventoryItems().Count != 64 ||
    !imported.HasInventoryItem(0) || imported.HasInventoryItem(90) || !imported.InventoryRefreshRequired ||
    imported.PendingMoveFromSlot != 12)
    throw new Exception("A partial or duplicate snapshot replaced a valid inventory or cleared the pending move.");
await importer.HandleCharacterInventoryAsync(full);
if (imported.IsStorageMovePending || imported.InventoryRefreshRequired || inventoryEvents != 2 || equipmentEvents != 1)
    throw new Exception("A complete refresh must restore interaction without publishing unchanged gear.");
await importer.HandleCharacterInventoryAsync(new byte[] { 0xC4, 0, 6, 0xF3, 0x10, 0 });
if (inventoryEvents != 3 || equipmentEvents != 2 || imported.GetInventoryItems().Count != 0)
    throw new Exception("An authoritative empty inventory must remove all items and notify the equipment view.");

// Extended items do not have a fixed stride, even when their average length happens to be 12.
byte[] eleven = [0x10, 0x20, 0, 50, 0x80, 5, 1, 2, 3, 4, 5];
byte[] thirteen = [0x10, 0x21, 0, 50, 0x89, 1, 2, 5, 1, 2, 3, 4, 5];
byte[] variable = [0xC4, 0, 32, 0xF3, 0x10, 2, 12, .. eleven, 13, .. thirteen];
await importer.HandleCharacterInventoryAsync(variable);
if (!imported.GetInventoryItems()[12].SequenceEqual(eleven) || !imported.GetInventoryItems()[13].SequenceEqual(thirteen))
    throw new Exception("Variable-length items were split at a fixed stride and swallowed the following slot.");
byte[] incomplete = [0xC4, 0, 19, 0xF3, 0x10, 1, 14, .. thirteen[..^1]];
await importer.HandleCharacterInventoryAsync(incomplete);
if (!imported.InventoryRefreshRequired || imported.HasInventoryItem(14) || !imported.HasInventoryItem(13))
    throw new Exception("A truncated extended item masqueraded as a fixed-size item.");
await importer.HandleCharacterInventoryAsync(variable);
if (!imported.StashPendingInventoryMove(13, 14)) throw new Exception("Could not begin the socket item move.");
await importer.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 14, thirteen[..^1]));
if (imported.PendingMoveFromSlot != 13 || imported.HasInventoryItem(14))
    throw new Exception("A truncated socket item consumed the move.");
await importer.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 14, thirteen));
await importer.HandleInventoryItemUpgradedAsync(new byte[] { 0xC1, 8, 0xF3, 0x14, 14, 1, 2, 3 });
if (!imported.InventoryRefreshRequired || !imported.GetInventoryItems()[14].SequenceEqual(thirteen))
    throw new Exception("A partial item update replaced an intact socket item.");
await importer.HandleCharacterInventoryAsync(variable);
bool? priceConfirmed = null;
imported.PlayerShopPriceResult += (_, _, _, ok) => priceConfirmed = ok;
if (!imported.TryBeginPlayerShopPrice(12, 204, 100)) throw new Exception("Could not start a price request.");
await importer.HandleCharacterInventoryAsync(variable);
if (priceConfirmed != false || imported.IsStorageMovePending || imported.CompletePlayerShopPrice(12, true))
    throw new Exception("A refreshed inventory left the price operation blocked or accepted its stale response.");
bool? shopMoveConfirmed = null;
imported.PlayerShopMoveResult += (_, _, ok) => shopMoveConfirmed = ok;
if (!imported.TryBeginPlayerShopMove(12, 204)) throw new Exception("Could not start a shop move.");
await importer.HandleCharacterInventoryAsync(incomplete);
byte[] otherListing = [0xC4, 0, 20, 0xF3, 0x10, 1, 204, .. thirteen];
await importer.HandleCharacterInventoryAsync(otherListing);
if (shopMoveConfirmed != false || imported.IsStorageMovePending)
    throw new Exception("A replacement listing must not inherit the price of an unrelated, unconfirmed shop item.");

// The same payload length can also represent a pair of classic 12-byte records.
var classicState = new CharacterState(NullLoggerFactory.Instance);
var classicSettings = new MuOnlineSettings { ProtocolVersion = "Season6", ClientVersion = "1.04d" };
await using (var classicNetwork = new NetworkManager(NullLoggerFactory.Instance, classicSettings, classicState,
    new ScopeManager(NullLoggerFactory.Instance, classicState)))
{
    var classicHandler = new InventoryHandler(NullLoggerFactory.Instance, classicState, classicNetwork, TargetProtocolVersion.Season6);
    byte[] classicItem = [3, 0, 9, 0, 0, 0xE0, 0, 0, 0, 0, 0, 0];
    byte[] classicList = [0xC4, 0, 32, 0xF3, 0x10, 2, 12, .. classicItem, 13, .. classicItem];
    await classicHandler.HandleCharacterInventoryAsync(classicList);
    if (!classicState.GetInventoryItems()[13].SequenceEqual(classicItem) || !classicState.StashPendingInventoryMove(12, 14))
        throw new Exception("A fixed-size item was decoded as a shorter extended record.");
    await classicHandler.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 14, classicItem));
    if (!classicState.GetInventoryItems()[14].SequenceEqual(classicItem) || classicState.HasInventoryItem(12))
        throw new Exception("The fixed-size move response did not match the inventory format.");
}

foreach (var version in new[] { TargetProtocolVersion.Version075, TargetProtocolVersion.Version097 })
{
    var compact = new CharacterState(NullLoggerFactory.Instance);
    var reader = new InventoryHandler(NullLoggerFactory.Instance, compact, null, version);
    byte[] raw = version == TargetProtocolVersion.Version075 ? [0xE3, 0, 9] : [0xC3, 0, 9, 0x80];
    byte[] list = [0xC4, 0, (byte)(7 + raw.Length), 0xF3, 0x10, 1, 12, .. raw];
    await reader.HandleCharacterInventoryAsync(list);
    if (!compact.StashPendingInventoryMove(12, 14)) throw new Exception("A compact inventory record was discarded.");
    await reader.HandleItemMovedOrFailedAsync(Moved(ItemStorageKind.Inventory, 14, raw));
    var stored = compact.GetInventoryItems()[14];
    if (compact.HasInventoryItem(12) || !ItemDatabase.TryGetItemGroupAndNumber(stored, out var group, out var number) ||
        group != 14 || number != 3 || ItemDatabase.GetItemDurability(stored) != 9)
        throw new Exception("Compact inventory and move records must preserve the same group, number and durability.");
}

// The inventory list does not contain the vault. Its arrival alone cannot unlock an unresolved withdrawal.
var external = new CharacterState(NullLoggerFactory.Instance);
var storageHandler = new InventoryHandler(NullLoggerFactory.Instance, external, null, TargetProtocolVersion.Season6);
external.AddOrUpdateVaultItem(88, eleven);
if (!external.TryBeginStorageMove(ItemStorageKind.Vault, 88, ItemStorageKind.Inventory, 12))
    throw new Exception("Could not begin a withdrawal.");
await storageHandler.HandleCharacterInventoryAsync(variable);
if (!external.IsStorageMovePending || external.HasInventoryItem(12) || !external.GetVaultItems().ContainsKey(88))
    throw new Exception("An inventory-only snapshot duplicated an item still present in storage.");
external.ClearVaultItems();
if (!external.InventoryRefreshRequired || external.StashPendingInventoryMove(12, 14))
    throw new Exception("Discarding an unresolved vault must require a fresh inventory before further moves.");
await storageHandler.HandleCharacterInventoryAsync(variable);
if (external.IsStorageMovePending || !external.HasInventoryItem(12) || external.GetVaultItems().Count != 0)
    throw new Exception("Fresh storage and inventory state did not release a timed-out move.");
external.StartTrade(42, "Partner", 30);
external.AddOrUpdateMyTradeItem(0, movingItem);
external.ResetAfterDisconnect();
if (external.IsTradeActive || external.GetMyTradeItems().Count != 0 || external.GetInventoryItems().Count != 0)
    throw new Exception("The next character must not inherit the previous character's inventory or trade.");

Console.WriteLine("Player shop integration checks passed.");
