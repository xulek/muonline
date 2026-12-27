// Offline checks for the daily gameplay packets: packets built from the ServerPackets specification are routed
// through the real PacketRouter (so code/sub-code registration is covered) and the resulting client state is checked.
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Client.Main;
using Client.Main.Configuration;
using Client.Main.Controls.UI.Common;
using Client.Main.Controls.UI.Game;
using Client.Main.Controls.UI.Game.Party;
using BagLayout = Client.Main.Controls.UI.Game.Hud.InventoryLayout;
using MerchantLayout = Client.Main.Controls.UI.Game.Hud.NpcShopLayout;
using Client.Main.Controllers;
using Client.Main.Core.Client;
using Client.Main.Core.Client.CashShop;
using Client.Main.Core.Models;
using Client.Main.Core.Utilities;
using Client.Main.Data;
using Client.Main.Networking;
using Client.Main.Networking.PacketHandling;
using Client.Main.Networking.Services;
using Client.Main.Objects;
using Client.Main.Objects.Monsters;
using Microsoft.Extensions.Logging.Abstractions;
using MUnique.OpenMU.Network;
using CharacterClassNumber = MUnique.OpenMU.Network.Packets.CharacterClassNumber;
using FruitUsage = MUnique.OpenMU.Network.Packets.ClientToServer.ConsumeItemRequest.FruitUsage;
using ItemStorageKind = MUnique.OpenMU.Network.Packets.ItemStorageKind;
using LahapJewelMixRequest = MUnique.OpenMU.Network.Packets.ClientToServer.LahapJewelMixRequest;
using CharacterInformation = MUnique.OpenMU.Network.Packets.ServerToClient.CharacterInformation;
using CharacterInformationExtended = MUnique.OpenMU.Network.Packets.ServerToClient.CharacterInformationExtended;
using LegacyQuestState = MUnique.OpenMU.Network.Packets.LegacyQuestState;
using NpcWindowResponse = MUnique.OpenMU.Network.Packets.ServerToClient.NpcWindowResponse;

var logs = NullLoggerFactory.Instance;
var settings = new MuOnlineSettings { ProtocolVersion = "Season6" };
var state = new CharacterState(logs) { Id = 0x0042, Name = "Tester" };
var network = new NetworkManager(logs, settings, state, new ScopeManager(logs, state));
var router = (PacketRouter)typeof(NetworkManager).GetField("_packetRouter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(network)!;
var dispatcher = (MainThreadDispatcher)typeof(MuGame).GetField("_mainThreadDispatcher", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
router.SetRoutingMode(false);

int failures = 0;
void Check(bool ok, string name, string detail = "")
{
    if (!ok) failures++;
    Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}{(detail.Length > 0 ? " - " + detail : "")}");
}

async Task Route(byte[] packet)
{
    await router.RoutePacketAsync(new ReadOnlySequence<byte>(packet));
    dispatcher.ProcessPending();
}

byte[] C1(params byte[] body)
{
    var data = new byte[body.Length + 2];
    data[0] = 0xC1;
    data[1] = (byte)data.Length;
    body.CopyTo(data, 2);
    return data;
}

byte[] C2(byte code, byte[] body)
{
    var data = new byte[body.Length + 4];
    data[0] = 0xC2;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(1), (ushort)data.Length);
    data[3] = code;
    body.CopyTo(data, 4);
    return data;
}

// Every server cell must be visible and clickable, including Classic's last row and the last half page.
{
    Check(BagLayout.GridCols == 8 && BagLayout.GridRows == 8 &&
          BagLayout.GridX * 2 + BagLayout.GridCols * BagLayout.GridCellSize == BagLayout.PanelW &&
          BagLayout.GridY + BagLayout.GridRows * BagLayout.GridCellSize <= BagLayout.FooterY,
        "All 64 backpack cells fit between the equipment and footer in Classic");
    Check(MerchantLayout.GridRows == 15 && MerchantLayout.GridY + MerchantLayout.GridRows * 32 <= MerchantLayout.RepairButtonY,
        "The bottom two merchant rows remain accessible above Repair");

    using var bag = new Client.Main.Controls.UI.Game.Inventory.InventoryControl(network, logs);
    const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
    var grid = (Microsoft.Xna.Framework.Rectangle)bag.GetType().GetField("_gridRect", fields)!.GetValue(bag)!;
    var refresh = bag.GetType().GetMethod("RefreshInventoryContent", fields)!;
    var pageField = bag.GetType().GetField("_page", fields)!;
    var fits = bag.GetType().GetMethod("FitsBag", BindingFlags.Static | BindingFlags.NonPublic)!;
    bool Fits(int y, int height) => (bool)fits.Invoke(null, [y, height, 24])!;
    Check(Fits(4, 4) && Fits(8, 4) && Fits(20, 4) && !Fits(7, 2) && !Fits(11, 2) && !Fits(23, 2),
        "Tall items cannot straddle the backpack and extensions or two four-row extensions");

    byte original = state.InventoryExpansionState;
    for (byte extensions = 0; extensions <= 4; extensions++)
    {
        state.InventoryExpansionState = extensions;
        refresh.Invoke(bag, null);
        int rowCount = 8 + extensions * 4;
        bool mapped = true;
        for (int page = 0; page * 8 < rowCount; page++)
        {
            pageField.SetValue(bag, page);
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                var pixel = bag.DisplayRectangle.Location + new Microsoft.Xna.Framework.Point(
                    (int)((grid.X + x * 34 + 17) * bag.Scale), (int)((grid.Y + y * 34 + 17) * bag.Scale));
                var cell = bag.GetSlotAtScreenPositionPublic(pixel);
                int logicalRow = page * 8 + y;
                mapped &= logicalRow >= rowCount ? cell.X < 0 : cell.X == x && cell.Y == logicalRow;
            }
        }
        Check(mapped, $"Backpack pages map to distinct storage slots with {extensions} extensions");
    }
    state.InventoryExpansionState = original;
}

// Inventory controls are recreated on every character selection, while CharacterState survives.
{
    uint originalZen = state.InventoryZen;
    for (int cycle = 0; cycle < 3; cycle++)
    {
        var oldView = new Client.Main.Controls.UI.Game.Inventory.InventoryControl(network, logs);
        oldView.HookEvents();
        oldView.HookEvents();
        int before = dispatcher.PendingCount;
        state.RaiseInventoryChanged();
        state.UpdateInventoryZen((uint)(cycle + 1));
        Check(dispatcher.PendingCount == before + 2, "Only the active inventory view queues a refresh and a money update");
        oldView.Dispose();
        dispatcher.ProcessPending(64, TimeSpan.FromSeconds(1));
        Check(oldView.ZenAmount == 0, "A queued money update does not touch the disposed inventory view");
    }

    using var activeView = new Client.Main.Controls.UI.Game.Inventory.InventoryControl(network, logs);
    activeView.HookEvents();
    int queued = dispatcher.PendingCount;
    state.UpdateInventoryZen(345);
    Check(dispatcher.PendingCount == queued + 1, "Returning to character selection removes earlier subscriptions");
    dispatcher.ProcessPending(64, TimeSpan.FromSeconds(1));
    Check(activeView.ZenAmount == 345, "The new inventory view still receives money changes");
    state.UpdateInventoryZen(originalZen);
    dispatcher.ProcessPending(64, TimeSpan.FromSeconds(1));
}

// F5 uses the server's own warp indexes. Falling back after disconnect keeps retail servers usable.
{
    var maps = MoveCommandDataManager.Instance;
    var local = maps.GetMoveCommandDataList()[0];
    var list = new byte[2 + 88];
    list[0] = 0x09;
    list[1] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(list.AsSpan(2), (ushort)local.Index);
    BinaryPrimitives.WriteUInt16LittleEndian(list.AsSpan(6), 300);
    BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(10), 123456);
    Encoding.UTF8.GetBytes("Server name", list.AsSpan(14));
    BinaryPrimitives.WriteUInt16LittleEndian(list.AsSpan(46), 50001);
    Encoding.UTF8.GetBytes("Wieża", list.AsSpan(58));
    await Route(C2(0xF5, list));
    var warps = maps.GetMoveCommandDataList();
    Check(warps.Count == 2 && warps[0].DisplayName == local.DisplayName && warps[0].RequiredLevel == 300 &&
          warps[0].RequiredZen == 123456 && warps[1].Index == 50001 && warps[1].DisplayName == "Wieża",
          "F5/09 replaces local warps with the server indexes, prices and UTF-8 names");

    var requirements = new byte[] { 0x0B, 1, 0x51, 0xC3, 0x14, 0x01, 5, 0, 0, 0 };
    await Route(C2(0xF5, requirements));
    var restricted = maps.GetMoveCommandDataList()[1];
    Check(restricted.RequiredMasterLevel == 276 && restricted.RequiredResets == 5,
          "F5/0B joins a master level and reset requirement by server warp index");
    await Route(C2(0xF5, new byte[] { 0x09, 1 }));
    Check(maps.GetMoveCommandDataList().Count == 2, "A truncated warp update keeps the existing destinations");

    typeof(NetworkManager).GetMethod("ResetCharacterSession", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(network, null);
    dispatcher.ProcessPending();
    Check(maps.GetMoveCommandDataList().All(w => w.Index != 50001),
          "Leaving the character resets the warp list to the embedded data");
}

// A hit packet can contain both HP and shield fractions; updating those values
// must not play hit audio in addition to the packet's single hit reaction.
var hitProbe = new HitReactionProbe();
hitProbe.UpdateHealthFractions(0.75f, 0.50f, 10, 5);
Check(hitProbe.ReactionCount == 0, "HP and shield updates do not duplicate monster hit reactions");

// F3/05 omits the next threshold. OpenMU's curve changes above level 255.
state.UpdateLevelAndExperience(300, 377_963_080, 0, 0);
var levelUpdate = new byte[32];
levelUpdate[0] = 0xC1; levelUpdate[1] = 32; levelUpdate[2] = 0xF3; levelUpdate[3] = 0x05;
BinaryPrimitives.WriteUInt16LittleEndian(levelUpdate.AsSpan(4), 300);
await Route(levelUpdate);
Check(state.ExperienceForNextLevel == 387_450_000 &&
      ExperienceTable.TotalForLevel(255) == 169_677_080 && ExperienceTable.TotalForLevel(400) == 3_822_148_080,
      "F3/05 uses OpenMU's level curve without overflowing at level 400");
Check(ExperienceTable.ProgressPercent(300, 382_706_540, 387_450_000) == 50.0 &&
      ExperienceTable.ProgressPercent(300, 100, 387_450_000) == 0.0 &&
      ExperienceTable.ProgressPercent(300, 390_000_000, 387_450_000) == 100.0,
      "Experience display handles real progress and bounds transient values during a level update");

// Do not drain the dispatcher until both scope packets arrive, to model an unfinished resource load.
{
    const ushort dropId = 0x1234;
    var scopeHandler = typeof(PacketRouter).GetField("_scopeHandler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(router)!;
    var pending = (ConcurrentDictionary<ushort, ScopeObject>)scopeHandler.GetType()
        .GetField("_pendingDrops", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scopeHandler)!;
    var current = scopeHandler.GetType().GetMethod("IsCurrentDrop", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var drop = C1(0x2F, 1, 0x34, 0x12, 10, 11, 42, 0, 0, 0);
    await router.RoutePacketAsync(new ReadOnlySequence<byte>(drop));
    var previous = pending[dropId];
    Check(ReferenceEquals(previous, network.GetScopeManager().GetScopeObjectByMaskedId(dropId)),
        "An immediate Zen load and a simultaneous map import share one drop descriptor");
    bool wasCurrent = (bool)current.Invoke(scopeHandler, new object[] { dropId, previous })!;
    await router.RoutePacketAsync(new ReadOnlySequence<byte>(C2(0x21, new byte[] { 1, 0x12, 0x34 })));
    Check(wasCurrent && !pending.ContainsKey(dropId) && !(bool)current.Invoke(scopeHandler, new object[] { dropId, previous })!,
          "A pickup received during loading makes the unfinished ground drop stale");

    await router.RoutePacketAsync(new ReadOnlySequence<byte>(drop));
    Check(!(bool)current.Invoke(scopeHandler, new object[] { dropId, previous })! &&
          (bool)current.Invoke(scopeHandler, new object[] { dropId, pending[dropId] })!,
          "Reusing a removed drop ID cannot publish the previous item's resources");
    await Route(C2(0x21, new byte[] { 1, 0x12, 0x34 }));
}

// F3/04 from OpenMU's Season 6 respawn plugins: widened resources, then the
// original 16-bit layout with its big-endian master experience field.
state.Class = CharacterClassNumber.DarkKnight;
state.MasterExperience = 123;
var respawn = new byte[36];
respawn[0] = 0xC3; respawn[1] = 36; respawn[2] = 0xF3; respawn[3] = 0x04;
respawn[4] = 125; respawn[5] = 96; respawn[7] = 3;
BinaryPrimitives.WriteUInt32LittleEndian(respawn.AsSpan(8), 70_001);
BinaryPrimitives.WriteUInt32LittleEndian(respawn.AsSpan(12), 80_002);
BinaryPrimitives.WriteUInt32LittleEndian(respawn.AsSpan(16), 90_003);
BinaryPrimitives.WriteUInt32LittleEndian(respawn.AsSpan(20), 100_004);
BinaryPrimitives.WriteUInt64LittleEndian(respawn.AsSpan(24), 5_000_000_001);
BinaryPrimitives.WriteUInt32LittleEndian(respawn.AsSpan(32), 3_000_007);
await Route(respawn);
Check(state.CurrentHealth == 70_001 && state.CurrentMana == 80_002 &&
      state.CurrentShield == 90_003 && state.CurrentAbility == 100_004 &&
      state.InventoryZen == 3_000_007 && state.PositionX == 125 && state.PositionY == 96 && state.Direction == 3,
      "F3/04 extended respawn reads 32-bit resources and restores position");
Check(state.Experience == 5_000_000_001 && state.MasterExperience == 123,
      "F3/04 extended respawn updates regular experience for a base class");

state.Class = CharacterClassNumber.BladeMaster;
var standardRespawn = C1(0xF3, 0x04, 125, 96, 0, 3, 0xD2, 0x04, 0x2C, 0x01, 100, 0, 50, 0,
    0, 0, 0, 1, 0x2A, 0x05, 0xF2, 0x02, 0xC0, 0xC6, 0x2D, 0);
await Route(standardRespawn);
Check(state.MasterExperience == 5_000_000_002 && state.Experience == 5_000_000_001 &&
      state.CurrentHealth == 1234 && state.CurrentMana == 300 && state.CurrentShield == 100 &&
      state.CurrentAbility == 50 && state.InventoryZen == 3_000_000,
      "F3/04 standard Season 6 respawn updates master experience separately");
var legacyRespawn = C1(0xF3, 0x04, 125, 96, 0, 3, 0xD2, 0x04, 0x2C, 0x01, 50, 0,
    0x15, 0xCD, 0x5B, 0x07, 0x40, 0x42, 0x0F, 0);
state.Class = CharacterClassNumber.DarkKnight;
await Route(legacyRespawn);
Check(state.Experience == 123_456_789 && state.InventoryZen == 1_000_000 && state.CurrentAbility == 50,
      "F3/04 legacy layout retains its original experience and Zen fields");
await Route(new byte[] { 0xC3, 35, 0xF3, 0x04 }.Concat(respawn[4..35]).ToArray());
Check(state.Experience == 123_456_789 && state.InventoryZen == 1_000_000,
      "F3/04 truncated extended respawn leaves character state intact");

// A3 carries the authoritative class, left shifted by three by the server.
await Route(C1(0xA3, 0x80, 0x42, 201, 6 << 3));
Check(state.Class == CharacterClassNumber.BladeKnight, "A3 class-change reward takes effect immediately");
await Route(C1(0xA3, 0, 0x43, 204, 7 << 3));
await Route(C1(0xA3, 0, 0x42, 204, 6 << 3));
Check(state.Class == CharacterClassNumber.BladeKnight, "A3 ignores another player and rejects an invalid evolution stage");
await Route(C1(0xA3, 0, 0x42, 204, 7 << 3));
Check(state.Class == CharacterClassNumber.BladeMaster, "A3 master-class reward takes effect immediately");
state.Class = CharacterClassNumber.MagicGladiator;
await Route(C1(0xA3, 0, 0x42, 204, 13 << 3));
Check(state.Class == CharacterClassNumber.DuelMaster, "A3 master-class reward supports classes without a second job");
state.Class = CharacterClassNumber.DarkWizard;

// OpenMU's Kalima1-7 spawn tables reuse the same six monster families.
(Type Family, ushort[] Ids)[] kalimaFamilies =
[
    (typeof(DeathAngel), [174, 182, 190, 260, 268, 334]),
    (typeof(BloodSoldier), [176, 184, 192, 262, 270, 333]),
    (typeof(Aegis), [177, 185, 193, 263, 271, 331]),
    (typeof(LordCenturion), [148, 178, 186, 194, 264, 272, 332]),
    (typeof(Necron), [179, 187, 195, 265, 273, 335]),
    (typeof(Schriker), [180, 188, 196, 266, 274, 337]),
];
foreach (var (family, ids) in kalimaFamilies)
{
    var unresolved = ids.Where(id => !NpcDatabase.TryGetNpcType(id, out var type) ||
        !family.IsAssignableFrom(type) || Activator.CreateInstance(type) is not MonsterObject monster ||
        (family == typeof(LordCenturion) && monster.Scale != 1f)).ToArray();
    Check(unresolved.Length == 0, $"Kalima variants resolve to {family.Name}", string.Join(", ", unresolved));
}

// OpenMU ItemSerializerExtended writes the level at offset 2 and the stack count
// at offset 3. The chaos mix UI must preserve both for recipe matching.
var chaosMix = (ChaosMixControl)Activator.CreateInstance(typeof(ChaosMixControl),
    BindingFlags.Instance | BindingFlags.NonPublic, null, [network, logs], null)!;
state.AddOrUpdateChaosMachineItem(0, [0xE0, 0x0D, 0, 10, 0]);
state.RaiseChaosMachineItemsChanged();
dispatcher.ProcessPending();
var chaosItems = (List<InventoryItem>)typeof(ChaosMixControl)
    .GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(chaosMix)!;
Check(chaosItems.Count == 1 && chaosItems[0].Durability == 10 && chaosItems[0].Details.Level == 0,
      "Chaos mix refresh uses the extended durability byte for the stack size");
int previewChanges = 0;
state.ChaosMachineItemsChanged += () => previewChanges++;
await Route(C1(0x88, 3, 73, 0, 0, 0, 0x80, 0x96, 0x98, 0));
Check(state.CraftingPreview is { MixType: 3, SuccessRate: 73, Price: 10_000_000 } && previewChanges == 1,
      "88 crafting preview reads the server's rate and 32-bit Zen price");
await Route(C1(0x88, 3, 99));
Check(state.CraftingPreview?.SuccessRate == 73 && previewChanges == 1,
      "88 truncated crafting preview keeps the last valid preview");
state.RemoveChaosMachineItem(0);
Check(state.CraftingPreview == null, "Changing the mix box invalidates the previous crafting preview");
await Route(C1(0x88, 0, 0, 0, 0, 0, 0, 0, 0, 0));
Check(state.CraftingPreview == null, "88 zero mix type is the server's no-match marker");
state.ClearChaosMachineItems();

{
    var window = new byte[NpcWindowResponse.Length];
    _ = new NpcWindowResponse(window) { Window = NpcWindowResponse.NpcWindow.Lahap };
    await Route(window);
    Check(LahapJewelMixControl.Instance.Visible, "Lahap's NPC response opens the jewel bundle window");
    LahapJewelMixControl.Instance.CloseWindow();

    var request = new byte[7];
    CharacterService.WriteLahapJewelMixRequest(request, LahapJewelMixRequest.MixType.Mix,
        LahapJewelMixRequest.ItemType.JewelOfHarmony, LahapJewelMixRequest.StackSize.Thirty, 0);
    Check(request.SequenceEqual(new byte[] { 0xC1, 7, 0xBC, 0, 6, 2, 0 }),
          "Lahap combines thirty jewels using the server's bundle and quantity IDs");
    CharacterService.WriteLahapJewelMixRequest(request, LahapJewelMixRequest.MixType.Unmix,
        LahapJewelMixRequest.ItemType.JewelOfBless, LahapJewelMixRequest.StackSize.Ten, 93);
    Check(request.SequenceEqual(new byte[] { 0xC1, 7, 0xBC, 1, 0, 0, 93 }),
          "Lahap unpacks the specified inventory slot");
}

// Season 6 uses a dedicated storage kind for the Seed Researcher, even though its items use the mix grid.
{
    var window = new byte[NpcWindowResponse.Length];
    _ = new NpcWindowResponse(window) { Window = NpcWindowResponse.NpcWindow.SeedResearcher };
    await Route(window);
    var mixWindow = ChaosMixControl.Instance;
    Check(mixWindow.Visible && mixWindow.StorageKind == ItemStorageKind.SeedMountCrafting,
          "The Seed Researcher opens its own crafting storage");
    Check(ChaosMixControl.MixWindows[NpcWindowResponse.NpcWindow.SeedResearcher].Groups
          .SelectMany(MixRecipeDatabase.GetRecipes).Select(recipe => recipe.MixId).ToHashSet().SetEquals([44, 45]),
          "The Seed Researcher uses the stock mount and removal recipes");

    byte[] itemData = [0xE0, 0x0D, 0, 10, 0];
    state.AddOrUpdateInventoryItem(45, itemData);
    // A delayed A9 response can still refer to the previous occupant of the slot.
    state.SetPetInfo(0, 45, 12, 3456, 80);
    state.ShouldRequestPetInfo(0, 45);
    Check(state.TryBeginStorageMove(ItemStorageKind.Inventory, 45, ItemStorageKind.SeedMountCrafting, 1),
          "The move records the exact destination, including the Seed Researcher storage");
    await Route(C1([0x24, (byte)ItemStorageKind.SeedMountCrafting, 1, .. itemData]));
    Check(!state.TryGetPetInfo(0, 45, out _) && state.ShouldRequestPetInfo(0, 45),
          "Reusing a moved inventory slot must not display stale pet data or delay a fresh A9 request");
    Check(state.GetInventoryItems().All(item => item.Key != 45) && state.GetChaosMachineItems().Any(item => item.Key == 1),
          "A confirmed seed storage move updates the mix grid instead of writing to inventory slot 1");
    mixWindow.Hide();
    state.ClearChaosMachineItems();
}
dispatcher.ProcessPending();

// F3/51 MasterCharacterLevelUpdate (normal, 20 bytes): level 7, +1 point, 5 points, max HP 1234.
var master = C1(0xF3, 0x51, 7, 0, 1, 0, 5, 0, 200, 0, 0xD2, 0x04, 0x2C, 0x01, 0x64, 0, 0x32, 0);
await Route(master);
Check(state.MasterLevel == 7 && state.MasterLevelUpPoints == 5 && state.MaximumHealth == 1234, "F3/51 master level update (normal)",
    $"level {state.MasterLevel}, points {state.MasterLevelUpPoints}, max HP {state.MaximumHealth}");
var masterExt = new byte[28];
masterExt[0] = 0xC1; masterExt[1] = 28; masterExt[2] = 0xF3; masterExt[3] = 0x51;
BinaryPrimitives.WriteUInt16LittleEndian(masterExt.AsSpan(4), 8);
BinaryPrimitives.WriteUInt16LittleEndian(masterExt.AsSpan(8), 6);
BinaryPrimitives.WriteUInt32LittleEndian(masterExt.AsSpan(12), 70000);
await Route(masterExt);
Check(state.MasterLevel == 8 && state.MaximumHealth == 70000, "F3/51 master level update (extended)", $"level {state.MasterLevel}, max HP {state.MaximumHealth}");

// 2C FruitConsumptionResponse: +5 Energy.
state.UpdateStats(100, 100, 100, 100, 0);
await Route(C1(0x2C, 0, 5, 0, 0));
Check(state.Energy == 105, "2C fruit adds energy", $"energy {state.Energy}");
await Route(C1(0x2C, 3, 2, 0, 3));
Check(state.Strength == 98, "2C fruit removes strength", $"strength {state.Strength}");

// 2D EffectItemConsumption: add effect 90 (experience rate) for 600 seconds, then remove.
var effect = new byte[17];
effect[0] = 0xC1; effect[1] = 17; effect[2] = 0x2D; effect[4] = 2; effect[6] = 6; effect[8] = 0;
BinaryPrimitives.WriteUInt32LittleEndian(effect.AsSpan(12), 600);
effect[16] = 90;
await Route(effect);
var buff = state.GetActiveBuffs().FirstOrDefault(b => b.EffectId == 90);
Check(buff != null && buff.Duration == TimeSpan.FromSeconds(600) && buff.Name == "Experience Rate", "2D item effect added with server duration",
    $"{buff?.Name} {buff?.Duration}");
effect[8] = 1;
await Route(effect);
Check(state.GetActiveBuffs().All(b => b.EffectId != 90), "2D item effect removed");

// C3 29 ConsumeItemWithEffect: Ale for 80 seconds (C3 header, same layout as C1 after decryption).
var ale = new byte[] { 0xC3, 6, 0x29, 0, 80, 0 };
await Route(ale);
var aleBuff = state.GetActiveBuffs().FirstOrDefault(b => b.Name == "Ale");
Check(aleBuff != null && aleBuff.Duration == TimeSpan.FromSeconds(80), "29 Ale effect with duration", $"{aleBuff?.Duration}");

// 83 VaultProtectionInformation: locked, then unlocked.
await Route(C1(0x83, 1));
Check(state.VaultProtectionState == 1, "83 vault locked");
await Route(C1(0x83, 12));
Check(state.VaultProtectionState == 12, "83 vault unlocked");

// A9 PetInfoResponse: Dark Horse in inventory slot 20, level 12, 3456 exp, 80 durability.
var pet = new byte[13];
pet[0] = 0xC1; pet[1] = 13; pet[2] = 0xA9; pet[3] = 1; pet[4] = 0; pet[5] = 20; pet[6] = 12;
BinaryPrimitives.WriteUInt32LittleEndian(pet.AsSpan(8), 3456);
pet[12] = 80;
await Route(pet);
Check(state.TryGetPetInfo(0, 20, out var petInfo) && petInfo == (12, 3456u, 80), "A9 pet info stored", $"{petInfo}");

// The pet pane must see level-ups immediately and never keep the last pet's stats after removal.
pet[4] = 0xFE;
pet[5] = 8;
pet[6] = 13;
await Route(pet);
Check(state.TryGetPetInfo(0, 8, out var equippedPet) && equippedPet.Level == 13, "A9 level-up updates equipped pet");
state.RemoveInventoryItem(8);
Check(!state.TryGetPetInfo(0, 8, out _), "A9 old pet details discarded when slot clears");

// F3/20 SummonHealthUpdate and F3/07 PoisonDamage.
await Route(C1(0xF3, 0x20, 55));
Check(state.SummonHealthPercent == 55, "F3/20 summon health");
state.UpdateCurrentHealthShield(500, 100);
await Route(C1(0xF3, 0x07, 0, 30, 0, 90));
Check(state.CurrentHealth == 470 && state.CurrentShield == 90, "F3/07 poison damage", $"HP {state.CurrentHealth}, SD {state.CurrentShield}");

// F3/30 ApplyKeyConfiguration and KeyConfiguration round trip.
var config = new KeyConfiguration();
config.SkillHotkeys[0] = 0x0013; config.SkillHotkeys[9] = 0x012C;
config.PotionHotkeys[0] = 3; config.PotionHotkeys[3] = 6; config.PotionLevels[3] = 1;
config.GameOptions = KeyConfiguration.AutoAttackOn | KeyConfiguration.WhisperSoundOn;
var keyPacket = C1(new byte[] { 0xF3, 0x30 }.Concat(config.ToBytes()).ToArray());
await Route(keyPacket);
var received = state.ServerKeyConfiguration;
Check(received != null && received.ToBytes().SequenceEqual(config.ToBytes()), "F3/30 key configuration parsed");
Check(keyPacket[4] == 0x00 && keyPacket[5] == 0x13 && keyPacket[25] == 3 && keyPacket[29] == 6, "Key configuration byte layout (skill big-endian, Q at data 21, R at data 25)");

await PlayerScopeChecks.RunAsync(state, network.GetScopeManager(), Route, C2, (ok, name) => Check(ok, name));

// 1F AddSummonedMonstersToScope: one summon (id 0x1234, Goblin type 26) owned by "Elfie".
var summon = new byte[1 + 20];
summon[0] = 1;
summon[1] = 0x12; summon[2] = 0x34; summon[3] = 0; summon[4] = 26; summon[5] = 130; summon[6] = 120; summon[7] = 130; summon[8] = 120; summon[9] = 0x30;
Encoding.UTF8.GetBytes("Elfie").CopyTo(summon, 10);
await Route(C2(0x1F, summon));
var summonEntry = network.GetScopeManager().GetScopeItems(ScopeObjectType.Npc).OfType<NpcScopeObject>().FirstOrDefault(n => n.Id == 0x1234);
Check(summonEntry != null && summonEntry.TypeNumber == 26 && summonEntry.Name.Contains("Elfie") && summonEntry.IsSummoned,
    "1F preserves summon ownership and friendly classification", $"{summonEntry?.Name}");

// Summons retain the server's monster type. A later hostile spawn starts without a summon flag.
foreach (ushort type in new ushort[] { 32, 21, 20, 10, 150, 151 })
{
    summon[4] = (byte)type;
    await Route(C2(0x1F, summon));
    var entry = (NpcScopeObject)network.GetScopeManager().GetScopeObjectByMaskedId(0x1234);
    Check(entry.TypeNumber == type && entry.IsSummoned, $"1F retains summon type {type}");
}
network.GetScopeManager().RemoveObjectFromScope(0x1234);
network.GetScopeManager().AddOrUpdateNpcInScope(0x1235, 0x1235, 130, 120, 26);
var reusedNpc = (NpcScopeObject)network.GetScopeManager().GetScopeObjectByMaskedId(0x1235);
Check(!reusedNpc.IsSummoned, "reused scope entry classifies normal monsters as hostile");

// Distinct elf summon skills must reach the server unchanged, rather than all
// being encoded as the Goblin skill.
for (ushort skillId = 30; skillId <= 36; skillId++)
{
    var writer = new ArrayBufferWriter<byte>();
    int size = PacketBuilder.BuildSkillRequestPacket(writer, skillId, state.Id);
    writer.Advance(size);
    var request = new MUnique.OpenMU.Network.Packets.ClientToServer.TargetedSkill(writer.WrittenSpan.ToArray());
    Check(request.SkillId == skillId && request.TargetId == state.Id, $"summon request preserves skill {skillId}");
}

// 45 AddTransformedCharactersToScope: player "Ringer" (id 0x0101) shown as skin 2 (budge dragon).
var transformed = new byte[1 + 38 + 1];
transformed[0] = 1;
transformed[1] = 0x01; transformed[2] = 0x01; transformed[3] = 140; transformed[4] = 125; transformed[5] = 0; transformed[6] = 2;
Encoding.UTF8.GetBytes("Ringer").CopyTo(transformed, 7);
transformed[38] = 1; transformed[39] = 7; // one effect
await Route(C2(0x45, transformed));
var ringer = network.GetScopeManager().GetScopeItems(ScopeObjectType.Npc).OfType<NpcScopeObject>().FirstOrDefault(n => n.Id == 0x0101);
Check(ringer != null && ringer.TypeNumber == 2 && ringer.Name == "Ringer", "45 transformed player in scope as its skin", $"{ringer?.Name} type {ringer?.TypeNumber}");

// Effect status carries no caster stats. Only a matching self-cast may estimate the amount.
var buffProbe = new CharacterState(logs) { Id = 0x42, Energy = 700 };
buffProbe.ActivateBuff(1, 0x42);
Check(buffProbe.GetActiveBuffs().Single().ValueText == BuffDefinitionRegistry.GetValueText((BuffEffectId)1),
    "An unknown caster must not inherit the hero's energy");
buffProbe.NoteLocalSkillCast(28);
buffProbe.ActivateBuff(1, 0x8042);
Check(buffProbe.GetActiveBuffs().Single().ValueText.Contains("103"),
    "Self-cast Greater Damage displays its base plus one damage per seven energy");
buffProbe.ClearActiveBuffs();
buffProbe.ActivateBuff(1, 0x42);
Check(!buffProbe.GetActiveBuffs().Single().ValueText.Contains("103"),
    "Resetting the character drops the previous cast context");

// Soul Barrier is effect 4 on the wire. Its activation and removal must reach
// the shared visual manager even when the server sets the high bit of the player ID.
var buffManager = network.GetBuffManager();
var buffEvents = new List<BuffStateChangedEventArgs>();
buffManager.BuffStateChanged += (_, e) => buffEvents.Add(e);
await Route(C1(0x07, 1, 0x80, 0x42, 4));
Check(buffManager.HasBuff(0x42, BuffEffectId.ManaShield) &&
      !buffManager.HasBuff(0x42, BuffEffectId.SwellLife) &&
      buffEvents.LastOrDefault()?.EffectId == BuffEffectId.ManaShield,
    "07 Soul Barrier emits the shield event rather than Swell Life");
await Route(C1(0x07, 0, 0x00, 0x42, 4));
Check(!buffManager.HasBuff(0x42, BuffEffectId.ManaShield) &&
      buffEvents.LastOrDefault() is { EffectId: BuffEffectId.ManaShield, IsActive: false },
    "07 Soul Barrier removal clears the same masked player");
await Route(C1(0x07, 1, 0x00, 0x42, 8));
Check(buffManager.HasBuff(0x42, BuffEffectId.SwellLife) && !buffManager.HasBuff(0x42, BuffEffectId.ManaShield),
    "07 Swell Life remains distinct from Soul Barrier");
await Route(C1(0x07, 1, 0x00, 0x42, 1));
await Route(C1(0x07, 1, 0x00, 0x42, 2));
await Route(C1(0x07, 1, 0x00, 0x42, 4));
var networkProperty = typeof(MuGame).GetProperty(nameof(MuGame.Network))!;
var previousNetwork = networkProperty.GetValue(null);
networkProperty.SetValue(null, network);
var cloakedPlayer = new Client.Main.Objects.Player.PlayerObject { NetworkId = 0x8042 };
cloakedPlayer.EquippedWings.Hidden = false;
var isCloaked = typeof(Client.Main.Objects.Player.PlayerObject).GetProperty("IsCloaked", BindingFlags.Instance | BindingFlags.NonPublic)!;
await Route(C1(0x07, 1, 0x00, 0x42, 18));
Check(buffManager.HasBuff(0x42, BuffEffectId.Invisible) &&
      buffManager.HasBuff(0x42, BuffEffectId.GreaterDamage) &&
      buffManager.HasBuff(0x42, BuffEffectId.GreaterDefense) &&
      buffManager.HasBuff(0x42, BuffEffectId.ManaShield),
    "Invisibility preserves attack, defense and Soul Barrier statuses");
Check((bool)isCloaked.GetValue(cloakedPlayer)! && !cloakedPlayer.Weapon1.Hidden && !cloakedPlayer.EquippedWings.Hidden,
    "cloaking uses the masked player ID without changing equipment state");
var effectsAssembly = typeof(ModelObject).Assembly;
var orbitType = effectsAssembly.GetType("Client.Main.Objects.Effects.SpearSkillOrbitEffect")!;
var elfOrbit = (WorldObject)Activator.CreateInstance(orbitType, cloakedPlayer, 20f, new Microsoft.Xna.Framework.Vector3(0.4f, 0.8f, 0.2f))!; // sub 4 light
var shieldOrbit = (WorldObject)Activator.CreateInstance(orbitType, cloakedPlayer, 50f, Microsoft.Xna.Framework.Vector3.One)!;
cloakedPlayer.Children.Add(elfOrbit);
cloakedPlayer.Children.Add(shieldOrbit);
var castType = effectsAssembly.GetType("Client.Main.Objects.Effects.InvisibilityCastEffect")!;
var cloakCast = (WorldObject)Activator.CreateInstance(castType, cloakedPlayer)!;
castType.GetMethod("OnStart", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(cloakCast, null);
Check(!cloakedPlayer.Children.Contains(elfOrbit) && cloakedPlayer.Children.Contains(shieldOrbit),
    "Invisibility release removes the elf orbit without removing Soul Barrier");
await Route(C1(0x07, 0, 0x00, 0x42, 18));
Check(!buffManager.HasBuff(0x42, BuffEffectId.Invisible) &&
      buffManager.HasBuff(0x42, BuffEffectId.GreaterDamage) &&
      buffManager.HasBuff(0x42, BuffEffectId.GreaterDefense) &&
      buffManager.HasBuff(0x42, BuffEffectId.ManaShield) &&
      buffEvents.LastOrDefault() is { EffectId: BuffEffectId.Invisible, IsActive: false },
    "attack, defense and Soul Barrier remain after Invisibility ends");
Check(!(bool)isCloaked.GetValue(cloakedPlayer)! && !cloakedPlayer.Weapon1.Hidden && !cloakedPlayer.EquippedWings.Hidden,
    "equipment returns when cloaking ends without changing equipment state");
await Route(C1(0x07, 1, 0x00, 0x42, 18));
await Route(C1(0x19, 0x00, 71, 0x00, 0x43, 0x00, 0x42));
Check(buffManager.HasBuff(0x42, BuffEffectId.Invisible),
    "failed Cancel Invisibility leaves the cloak active");
await Route(C1(0x19, 0x00, 71, 0x00, 0x43, 0x80, 0x42));
Check(!buffManager.HasBuff(0x42, BuffEffectId.Invisible) &&
      buffManager.HasBuff(0x42, BuffEffectId.GreaterDamage) &&
      buffManager.HasBuff(0x42, BuffEffectId.GreaterDefense) &&
      buffManager.HasBuff(0x42, BuffEffectId.ManaShield),
    "successful Cancel Invisibility clears only the target cloak");
foreach (byte buffId in new byte[] { 1, 2, 4, 5, 8, 9, 18 })
    await Route(C1(0x07, 1, 0x00, 0x43, buffId));
await Route(C1(0x19, 0x00, 72, 0x00, 0x42, 0x00, 0x43));
Check(buffManager.HasBuff(0x43, BuffEffectId.ManaShield) && buffManager.HasBuff(0x43, BuffEffectId.GreaterDamage),
    "failed Abolish Magic preserves the target buffs");
await Route(C1(0x19, 0x00, 72, 0x00, 0x42, 0x80, 0x43));
Check(!buffManager.HasBuff(0x43, BuffEffectId.GreaterDamage) &&
      !buffManager.HasBuff(0x43, BuffEffectId.GreaterDefense) &&
      !buffManager.HasBuff(0x43, BuffEffectId.ManaShield) &&
      !buffManager.HasBuff(0x43, BuffEffectId.SwellLife) &&
      buffManager.HasBuff(0x43, BuffEffectId.Invisible) &&
      buffManager.HasBuff(0x42, BuffEffectId.ManaShield),
    "successful Abolish Magic removes the original target buff set only");
await Route(C1(0x07, 1, 0x00, 0x42, 18));
await Route(C1(0x07, 1, 0x00, 0x42, 55));
await Route(C1(0x07, 1, 0x00, 0x42, 81));
var removeBuffType = effectsAssembly.GetType("Client.Main.Objects.Effects.RemoveBuffEffect")!;
var abolishCast = (WorldObject)Activator.CreateInstance(removeBuffType, cloakedPlayer)!;
removeBuffType.GetMethod("OnStart", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(abolishCast, null);
var abolishJoints = (Array)removeBuffType.GetField("_joints", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(abolishCast)!;
var abolishJointType = abolishJoints.GetValue(0)!.GetType();
var starts = new float[] { 100, 90, 80, 80, 70, 60 };
var yaws = new float[] { 45, 135, 225, 90, 180, 270 };
bool correctSpawns = true;
for (int i = 0; i < starts.Length; i++)
{
    object joint = abolishJoints.GetValue(i)!;
    var start = (Microsoft.Xna.Framework.Vector3)abolishJointType.GetField("Start")!.GetValue(joint)!;
    var angle = (Microsoft.Xna.Framework.Vector3)abolishJointType.GetField("Angle")!.GetValue(joint)!;
    correctSpawns &= start.Z == starts[i] && angle.Z == yaws[i] &&
                     (int)abolishJointType.GetField("SubType")!.GetValue(joint)! == 5 + i % 3;
}
Check(correctSpawns, "Abolish Magic starts all six source joints at their original heights and angles");
removeBuffType.GetMethod("OnTick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(abolishCast, new object[] { 1f });
object firstJoint = abolishJoints.GetValue(0)!;
var firstAngle = (Microsoft.Xna.Framework.Vector3)abolishJointType.GetField("Angle")!.GetValue(firstJoint)!;
var firstDirection = (Microsoft.Xna.Framework.Vector3)abolishJointType.GetField("Direction")!.GetValue(firstJoint)!;
Check(firstAngle.Z == 75f && Math.Abs(firstDirection.Y - 800f * MathF.Pow(0.95f, 3f)) < 0.01f,
    "Abolish Magic advances three source spiral steps per frame");
Check(!buffManager.HasBuff(0x42, BuffEffectId.ManaShield) &&
      !buffManager.HasBuff(0x42, BuffEffectId.Invisible) &&
      !buffManager.HasBuff(0x42, BuffEffectId.Poison) &&
      buffManager.HasBuff(0x42, (BuffEffectId)81),
    "Abolish Magic release clears only the original caster buff and debuff set");
await Route(C1(0x07, 0, 0x00, 0x42, 81));
await Route(C1(0x07, 0, 0x00, 0x43, 18));
networkProperty.SetValue(null, previousNetwork);
await Route(C1(0x07, 0, 0x00, 0x42, 1));
await Route(C1(0x07, 0, 0x00, 0x42, 2));
await Route(C1(0x07, 0, 0x00, 0x42, 4));
await Route(C1(0x07, 1, 0x80, 0x42, 85));
Check(buffManager.HasBuff(0x42, BuffEffectId.LightningShockDamage) &&
      buffEvents.LastOrDefault() is { EffectId: BuffEffectId.LightningShockDamage, IsActive: true },
    "Lightning Shock target status is routed with its masked player ID");
var shockHitType = effectsAssembly.GetType("Client.Main.Objects.Effects.LightningShockHitEffect")!;
var shockHit = (WorldObject)Activator.CreateInstance(shockHitType, cloakedPlayer)!;
shockHitType.GetMethod("OnStart", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shockHit, null);
var shockCracks = (Array)shockHitType.GetField("_cracks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shockHit)!;
bool validShockCracks = shockCracks.Length == 3;
foreach (object crack in shockCracks)
{
    var crackType = crack.GetType();
    float scale = (float)crackType.GetField("Scale")!.GetValue(crack)!;
    float angle = (float)crackType.GetField("Angle")!.GetValue(crack)!;
    validShockCracks &= scale >= 0.5f && scale <= 1.25f && angle >= 0f && angle < 360f;
}
Check(validShockCracks, "Lightning Shock target impact creates three source-sized cracks");
shockHitType.GetMethod("OnTick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shockHit, new object[] { 0.5f });
float shockAlpha = (float)shockHitType.GetField("_alpha", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shockHit)!;
Check(Math.Abs(shockAlpha - MathF.Pow(0.9f, 0.5f)) < 0.0001f,
    "Lightning Shock cracks fade according to the frame factor");
var shockParticleArray = (Array)shockHitType.GetField("_particles", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shockHit)!;
Type shockParticleType = shockParticleArray.GetType().GetElementType()!;
object smokeParticle = Activator.CreateInstance(shockParticleType)!;
var kindField = shockParticleType.GetField("Kind")!;
kindField.SetValue(smokeParticle, Enum.Parse(kindField.FieldType, "Smoke58"));
shockParticleType.GetField("Life")!.SetValue(smokeParticle, 50f);
shockParticleType.GetField("Scale")!.SetValue(smokeParticle, 1f);
shockParticleType.GetField("Velocity")!.SetValue(smokeParticle, new Microsoft.Xna.Framework.Vector3(0, -10, 0));
shockParticleArray.SetValue(smokeParticle, 0);
var activeParticles = (int[])shockHitType.GetField("_activeParticles", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shockHit)!;
activeParticles[0] = 0;
shockHitType.GetField("_activeCount", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shockHit, 1);
shockHitType.GetField("_freeCount", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shockHit, 2999);
shockHitType.GetField("_emitterLife", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shockHit, 0f);
shockHitType.GetField("_life", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shockHit, 0f);
shockHitType.GetMethod("OnTick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shockHit, new object[] { 0.5f });
smokeParticle = shockParticleArray.GetValue(0)!;
var smokePos = (Microsoft.Xna.Framework.Vector3)shockParticleType.GetField("Position")!.GetValue(smokeParticle)!;
var smokeVelocity = (Microsoft.Xna.Framework.Vector3)shockParticleType.GetField("Velocity")!.GetValue(smokeParticle)!;
float smokeScale = (float)shockParticleType.GetField("Scale")!.GetValue(smokeParticle)!;
Check(smokePos.Y == -5f && smokeVelocity.Y == -4f && Math.Abs(smokeScale - 1.025f) < 0.0001f &&
      (bool)shockHitType.GetMethod("HasActiveContent", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shockHit, null)!,
    "Lightning Shock smoke keeps moving and remains alive after the cracks end");
await Route(C1(0x07, 0, 0x00, 0x42, 85));
await Route(C1(0x07, 1, 0x00, 0x42, 8));
bool removedBeforeNotification = false;
void ObserveBuffRemoval(object? sender, BuffStateChangedEventArgs e)
{
    if (e is { PlayerId: 0x42, EffectId: BuffEffectId.SwellLife, IsActive: false })
        removedBeforeNotification = !buffManager.HasBuff(e.PlayerId, e.EffectId);
}
buffManager.BuffStateChanged += ObserveBuffRemoval;
buffManager.Clear();
buffManager.BuffStateChanged -= ObserveBuffRemoval;
Check(removedBeforeNotification && !buffManager.HasBuff(0x42, BuffEffectId.SwellLife) &&
      buffEvents.LastOrDefault() is { EffectId: BuffEffectId.SwellLife, IsActive: false },
    "disconnect cleanup clears active buffs before observers handle removal");

// The short S6 packet carries direction, and all extended variants use 32-bit health and the same Zen offset.
foreach (int length in new[] { 72, 92, 93, 96 })
{
    var info = new byte[length];
    info[0] = 0xC3; info[1] = (byte)length; info[2] = 0xF3; info[3] = 0x03;
    info[6] = 3;
    bool extended = length > 72;
    uint health = extended ? (uint)(70_000 + length) : 30_000u;
    uint zen = (uint)(765_400 + length);
    ulong experience = (ulong)(500_000 + length);
    BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(8), experience);
    BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(16), experience + 100_000);
    if (extended)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(36), health);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(40), health + 1_000);
    }
    else
    {
        info[7] = 5;
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(34), (ushort)health);
        BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(36), (ushort)(health + 1_000));
    }
    BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(extended ? 68 : 52), zen);
    await Route(info);
    Check(state.Direction == (extended ? 0 : 5) && state.MapId == 3 && state.InventoryZen == zen
        && state.CurrentHealth == health && state.Experience == experience && state.ExperienceForNextLevel == experience + 100_000,
        $"F3/03 {length}-byte character data uses the correct layout");
}

// The subject grew from 32 to 60 bytes and the read flag follows it in either format.
foreach (var (length, subject, isRead) in new[] { (79, "Older letter", false), (107, "Current letter with a subject over 32 bytes", true) })
{
    var letterPacket = new byte[length];
    letterPacket[0] = 0xC3; letterPacket[1] = (byte)length; letterPacket[2] = 0xC6;
    BinaryPrimitives.WriteUInt16LittleEndian(letterPacket.AsSpan(4), (ushort)length);
    Encoding.UTF8.GetBytes("Sender").CopyTo(letterPacket, 6);
    Encoding.UTF8.GetBytes(subject).CopyTo(letterPacket, 46);
    letterPacket[^1] = isRead ? (byte)0 : (byte)1;
    await Route(letterPacket);
    var letter = network.GetFriendManager().GetLetters().SingleOrDefault(x => x.Index == length);
    Check(letter is { Sender: "Sender" } && letter.Subject == subject && letter.IsRead == isRead,
        $"C6 {length}-byte letter preserves the subject and read status");
}

// A server must get both identifiers at the correct byte offsets for its packet version.
foreach (bool useLegacy in new[] { false, true })
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));

    var loopbackSettings = new MuOnlineSettings
    {
        ConnectServerHost = IPAddress.Loopback.ToString(),
        ConnectServerPort = ((IPEndPoint)listener.LocalEndpoint).Port,
        UseLegacyChatRoomInvitationFormat = useLegacy
    };
    var loopbackState = new CharacterState(logs);
    await using var client = new NetworkManager(logs, loopbackSettings, loopbackState, new ScopeManager(logs, loopbackState));
    await client.ConnectToConnectServerAsync().WaitAsync(timeout.Token);
    using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
    using var stream = peer.GetStream();

    await stream.WriteAsync(C1(0x00, 0x01), timeout.Token);
    var listRequest = new byte[4];
    await stream.ReadExactlyAsync(listRequest, timeout.Token);
    Check(listRequest.AsSpan().SequenceEqual(C1(0xF4, 0x06)), "Connect Server Hello triggers a server list request");

    var expected = Convert.FromHexString(useLegacy
        ? "C113CB467269656E6400000000012301020304"
        : "C114CB467269656E640000000000230104030201");
    bool sent = await client.GetCharacterService().SendChatRoomInvitationAsync("Friend", 0x0123, 0x01020304).WaitAsync(timeout.Token);
    var receivedInvitation = new byte[expected.Length];
    await stream.ReadExactlyAsync(receivedInvitation, timeout.Token);
    Check(sent && receivedInvitation.AsSpan().SequenceEqual(expected),
        $"CB chat invitation matches the {expected.Length}-byte format", Convert.ToHexString(receivedInvitation));
}

// Pause the old Connect Server's close while the user confirms a new address.
{
    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var sessionState = new CharacterState(logs);
    await using var session = new NetworkManager(logs, new MuOnlineSettings(), sessionState, new ScopeManager(logs, sessionState));
    var manager = (ConnectionManager)typeof(NetworkManager).GetField("_connectionManager", hidden)!.GetValue(session)!;
    var transport = typeof(ConnectionManager).GetField("_connection", hidden)!;
    var update = typeof(NetworkManager).GetMethod("UpdateState", hidden)!;
    var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var old = new Connection(new LoginTestPipe(new Pipe().Reader, new Pipe().Writer), null, null, NullLogger<Connection>.Instance);
    old.Disconnected += () => new ValueTask(closing.Task);
    transport.SetValue(manager, old);
    update.Invoke(session, [ClientConnectionState.RequestingConnectionInfo]);
    var switching = (Task)typeof(NetworkManager).GetMethod("SwitchToGameServer", hidden)!.Invoke(session, ["127.0.0.1", 1])!;
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    session.UpdateConnectServerSettings("127.0.0.1", port);
    try
    {
        await session.ForceReconnectToConnectServerAsync().WaitAsync(timeout.Token);
    }
    finally
    {
        closing.TrySetResult();
    }
    await switching.WaitAsync(timeout.Token);
    using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
    using var stream = peer.GetStream();
    await stream.WriteAsync(C1(0x00, 0x01), timeout.Token);
    var request = new byte[4];
    await stream.ReadExactlyAsync(request, timeout.Token);
    Check(session.CurrentHost == "127.0.0.1" && session.CurrentPort == port && session.IsConnected &&
          request.AsSpan().SequenceEqual(C1(0xF4, 0x06)),
        "An old server switch completing after a reconnect leaves the new address, transport and receiver intact");

    await stream.WriteAsync(C2(0xF4, [0x06, 0, 1, 0x34, 0x12, 20, 0]), timeout.Token);
    while (session.CurrentState != ClientConnectionState.ReceivedServerList)
        await Task.Delay(10, timeout.Token);
    await session.RequestGameServerConnectionAsync(session.GetCachedServerList().Single().ServerId).WaitAsync(timeout.Token);
    var addressRequest = new byte[6];
    await stream.ReadExactlyAsync(addressRequest, timeout.Token);
    Check(addressRequest.AsSpan().SequenceEqual(C1(0xF4, 0x03, 0x34, 0x12)),
        "A server ID above 255 survives the list response and address request after reconnecting");
}

// A closed reader reports IsCompleted without throwing. Once bytes have been advanced the
// client cannot safely retry a selection on that stream, even if Connected is still true.
var selectionAttempt = typeof(NetworkManager).GetField("_characterSelectionAttempt", BindingFlags.Instance | BindingFlags.NonPublic)!;
var selectionTimer = typeof(NetworkManager).GetMethod("WatchCharacterSelectionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
foreach (bool closeReader in new[] { true, false })
{
    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    var sessionState = new CharacterState(logs);
    await using var session = new NetworkManager(logs, new MuOnlineSettings(), sessionState, new ScopeManager(logs, sessionState));
    var manager = (ConnectionManager)typeof(NetworkManager).GetField("_connectionManager", hidden)!.GetValue(session)!;
    var output = new Pipe();
    if (closeReader)
        await output.Reader.CompleteAsync();
    var pending = new Connection(new LoginTestPipe(new Pipe().Reader, output.Writer), null, null, NullLogger<Connection>.Instance);
    var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    pending.Disconnected += () => new ValueTask(closing.Task);
    typeof(ConnectionManager).GetField("_connection", hidden)!.SetValue(manager, pending);
    typeof(NetworkManager).GetMethod("UpdateState", hidden)!.Invoke(session, [ClientConnectionState.ConnectedToGameServer]);
    try
    {
        bool sent = await session.SendSelectCharacterRequestAsync("First").WaitAsync(TimeSpan.FromSeconds(2));
        if (!closeReader)
        {
            // Advance the deadline deterministically while the transport close is still pending.
            var elapsed = (Task)selectionTimer.Invoke(session, [selectionAttempt.GetValue(session), Task.CompletedTask])!;
            await elapsed.WaitAsync(TimeSpan.FromSeconds(2));
        }
        Check(sent == !closeReader && !session.IsConnected && session.CurrentState == ClientConnectionState.Disconnected,
            closeReader ? "A closed output pipe invalidates the selection session"
                        : "A selection timeout releases the login screen without waiting for the old transport to close");
    }
    finally
    {
        closing.TrySetResult();
    }
}

dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));

// The game server allows retries after a rejection and one successful login per connection.
var loginOutput = new Pipe();
var loginConnection = new Connection(new LoginTestPipe(new Pipe().Reader, loginOutput.Writer), null, null,
    NullLogger<Connection>.Instance);
var connectionManager = typeof(NetworkManager).GetField("_connectionManager", BindingFlags.Instance | BindingFlags.NonPublic)!
    .GetValue(network)!;
connectionManager.GetType().GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!
    .SetValue(connectionManager, loginConnection);

byte[] DrainLoginOutput()
{
    if (!loginOutput.Reader.TryRead(out var result))
        return [];

    var bytes = result.Buffer.ToArray();
    loginOutput.Reader.AdvanceTo(result.Buffer.End);
    return bytes;
}

await Route(C1(0xF1, 0x00, 1, 0, 0x42, 0, 0, 0, 0, 0));
await network.SendLoginRequestAsync("test", "example");
var firstLogin = DrainLoginOutput();
Check(firstLogin.Length > 2 && firstLogin[2] == 0xF1 && network.CurrentState == ClientConnectionState.Authenticating,
    "Submitting credentials sends the game server a login request");
await network.SendLoginRequestAsync("test", "example");
Check(DrainLoginOutput().Length == 0, "A pending login accepts only one submit");
await Route(C1(0xF1, 0x01, 0));
await network.SendLoginRequestAsync("test", "example");
Check(DrainLoginOutput().Length == firstLogin.Length && network.CurrentState == ClientConnectionState.Authenticating,
    "A rejected login can be retried on the same connection");
await Route(C1(0xF1, 0x01, 1));
Check(DrainLoginOutput() is [0xC1, 5, 0xF3, 0x00, _],
    "Successful login requests the character list once");
await network.SendLoginRequestAsync("test", "example");
await Route(C1(0xF1, 0x01, 1));
Check(DrainLoginOutput().Length == 0 && network.CurrentState == ClientConnectionState.ConnectedToGameServer,
    "An accepted login ignores another submit and a duplicate reply");

var selectedInfo = new byte[CharacterInformation.Length];
_ = new CharacterInformation(selectedInfo);
Check(await network.SendSelectCharacterRequestAsync("Tester"), "The first character can be selected");
await Route(selectedInfo);
_ = DrainLoginOutput();
Check(network.CurrentState == ClientConnectionState.InGame && state.Name == "Tester",
    "Gameplay updates start after the first character's information arrives");

// Cancellation sends the learned skill, not the buff number. A confirmation for
// an earlier activation must never cancel a freshly renewed effect.
state.AddOrUpdateSkill(new SkillEntryState { SkillId = 380, SkillLevel = 1 });
await Route(C1(0x07, 1, 0x80, 0x42, 138));
var wizardBuff = state.GetActiveBuffs().Single(b => b.EffectId == 138);
await network.GetCharacterService().CancelBuffAsync(wizardBuff);
Check(DrainLoginOutput() is [0xC1, 7, 0x1B, 1, 0x7C, 0, 0x42] && state.HasActiveBuff(138, state.Id),
    "Cancelling Wizardry Strengthener sends skill 380 and waits for server removal");
await Route(C1(0x07, 1, 0x00, 0x42, 138));
await network.GetCharacterService().CancelBuffAsync(wizardBuff);
Check(DrainLoginOutput().Length == 0, "A stale confirmation cannot remove a replacement buff");
await Route(C1(0x07, 0, 0x00, 0x42, 138));
state.RemoveSkill(380);

Check(!await network.SendWalkRequestAsync(1, 2, new byte[16]) && DrainLoginOutput().Length == 0,
    "The four-bit walk count cannot wrap and silently send an empty segment");
Check(await network.SendWalkRequestAsync(1, 2, new byte[15]) && DrainLoginOutput().Length > 0,
    "A full segment is reported as sent only after bytes reach the transport");

byte[] WarpPacket(byte map, byte x, byte y, byte direction) =>
    [0xC3, 15, 0x1C, 0x0F, 1, 0, map, x, y, direction, 0, 0, 0, 0, 0];

// An early server redirect can arrive during the initial scene transition.
var warpScope = network.GetScopeManager();
warpScope.BeginWorldTransition(acceptCurrentMapScopeUpdates: true);
await Route(WarpPacket(2, 33, 44, 1));
var pendingWarp = typeof(NetworkManager).GetField("_latestRespawn", BindingFlags.Instance | BindingFlags.NonPublic)!;
var takePosition = typeof(NetworkManager).GetMethod("TakeRespawnPosition", BindingFlags.Instance | BindingFlags.NonPublic)!;
var firstWarp = pendingWarp.GetValue(network);
await Route(C1(0x15, 0, 0x42, 37, 48, 0));
Check(ReferenceEquals(firstWarp, pendingWarp.GetValue(network)) &&
      takePosition.Invoke(network, [firstWarp]) is Microsoft.Xna.Framework.Vector2 { X: 37f, Y: 48f } &&
      state.PositionX == 37 && state.PositionY == 48,
    "A position correction before world attachment moves the hero without replacing the active warp");
long warpGeneration = warpScope.CurrentWorldGeneration;
Task pendingReady;
using (await loginConnection.OutputLock.LockAsync())
{
    pendingReady = network.SendClientReadyAfterMapChangeAsync();
    await Route(WarpPacket(0, 55, 66, 3));
}
try { await pendingReady; }
catch (OperationCanceledException) { }
Check(pendingReady.IsCanceled && DrainLoginOutput().Length == 0,
    "A superseded map cannot confirm readiness after the transport lock becomes available");
Check(warpScope.IsWorldTransitionActive && warpScope.CurrentWorldGeneration > warpGeneration &&
      state.MapId == 0 && state.PositionX == 55 && state.PositionY == 66 && state.Direction == 3,
    "Returning to the first map replaces the full destination without ending the initial scene transition");
typeof(NetworkManager).GetMethod("PrepareInitialWorld", BindingFlags.Instance | BindingFlags.NonPublic)!
    .Invoke(network, [state.Name, state.Class, state.Level]);
var returnWarp = pendingWarp.GetValue(network);
await Route(C1(0xD4, 0, 0x42, 55, 66, 57, 68, 0));
Check(ReferenceEquals(returnWarp, pendingWarp.GetValue(network)) &&
      takePosition.Invoke(network, [returnWarp]) is Microsoft.Xna.Framework.Vector2 { X: 57f, Y: 68f } &&
      state.PositionX == 57 && state.PositionY == 68 && state.Direction == 3,
    "A walk received before deferred entry updates the destination tile and preserves the facing from the new map");
warpScope.CompleteWorldTransition();

// Floating damage numbers may be disabled without losing the underlying hit.
foreach (bool showDamage in new[] { false, true })
{
    settings.PacketLogging.ShowDamage = showDamage;
    state.UpdateCurrentHealthShield(50, 20);
    await Route(C1(0x11, 0, 0x42, 0, 10, 0, 0, 5));
    Check(state.CurrentHealth == 40 && state.CurrentShield == 15, $"ObjectHit applies HP and SD damage with ShowDamage={showDamage}");
    await Route(C1(0x11, 0, 0x42, 0, 50, 0, 0, 20));
    Check(state.CurrentHealth == 0 && state.CurrentShield == 0, $"Lethal ObjectHit clamps HP and SD with ShowDamage={showDamage}");
    state.UpdateCurrentHealthShield(50, 20);
    await Route(C1(0x11, 0, 0x42, 0x80, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF));
    Check(state.CurrentHealth == 0 && state.CurrentShield == 0,
        $"Unsigned extended damage cannot heal the flagged target with ShowDamage={showDamage}");
}

var party = network.GetPartyManager();
var lateRoster = C1([0x42, 0x01, 1, .. new byte[24]]);
Encoding.ASCII.GetBytes("Tester").CopyTo(lateRoster, 5);
await Route(lateRoster);
Check(party.IsMember(state.Id), "The current character can receive its own roster before the party HUD loads");
party.UpdatePartyList(Enumerable.Range(0, 5).Select(i => new PartyMemberInfo
{
    Index = (byte)i, Id = (ushort)(0x42 + i), Name = i == 0 ? state.Name : $"Member{i}", MaximumHealth = 100, CurrentHealth = 100
}).ToList());
dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));
var loggerProperty = typeof(MuGame).GetProperty(nameof(MuGame.AppLoggerFactory))!;
var previousLogger = loggerProperty.GetValue(null);
loggerProperty.SetValue(null, logs);
networkProperty.SetValue(null, network);
var partyPanel = new PartyPanelControl();
await partyPanel.Initialize();
dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));
var partyRows = partyPanel.Controls.OfType<PartyMemberControl>().ToArray();
Check(partyPanel.Visible && partyRows.Length == 5 && partyRows[0].IsCurrentPlayer,
    "A roster received before the HUD loads is visible without another server update");
int partyUpdates = 0;
void CountPartyUpdates() => partyUpdates++;
party.PartyUpdated += CountPartyUpdates;
var partyHealth = C1(0x44, 5, 0x01, 0x12, 0x23, 0x34, 0x45);
await Route(partyHealth);
dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));
Check(partyUpdates == 1 && party.GetPartyMembers().Select(m => m.CurrentHealth).SequenceEqual(new uint[] { 10, 20, 30, 40, 50 }),
    "One party health packet publishes one refresh after updating all five members");
Check(partyRows.Length == 5 && partyPanel.Controls.SequenceEqual(partyRows) &&
      partyRows.Select((row, i) => Math.Abs(row.Controls.OfType<ColorBarControl>().Sum(bar => bar.Percentage) / 4f - (i + 1) / 10f) < 0.001f).All(ok => ok),
    "All five health bars change in place without replacing their controls");
await Route(partyHealth);
dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));
Check(partyUpdates == 1, "An unchanged party health packet leaves the HUD alone");
party.PartyUpdated -= CountPartyUpdates;
party.RemoveMember(0);
dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));
Check(partyRows.Length == 5 && partyPanel.Controls.Count == 4 && partyPanel.Controls[0] == partyRows[0] &&
      !partyRows[0].IsCurrentPlayer && partyRows[0].MemberInfo.Id == 0x43 && partyRows[4].Parent == null,
    "Removing a member rebinds the remaining rows and detaches the surplus control");

await Route(C1(0x07, 1, 0x00, 0x42, 4));
Check(state.HasActiveBuff(4, 0x42) && buffManager.HasBuff(0x42, BuffEffectId.ManaShield) && party.IsMember(0x43),
    "The first character has Soul Barrier and a party target before returning to selection");

var logoutNotifications = new List<string>();
network.LogoutResponseReceived += (_, type) => logoutNotifications.Add(type.ToString());
network.CharacterListReceived += (_, _) => logoutNotifications.Add("CharacterList");
await Route(C1(0xF1, 0x02, 1));
Check(!state.IsInGame && DrainLoginOutput() is [0xC1, 5, 0xF3, 0x00, _],
    "A server-initiated return to character selection refreshes the list on the same session");
var logoutPosition = (state.MapId, state.PositionX, state.PositionY, state.Direction);
await Route(WarpPacket(3, 22, 44, 6));
Check(!state.IsInGame && (state.MapId, state.PositionX, state.PositionY, state.Direction) == logoutPosition,
    "A late map change cannot restore the departed character while waiting for the roster");
await Route(C1(0xF3, 0x00, 0, 0, 0, 0));
dispatcher.ProcessPending(1024, TimeSpan.FromSeconds(1));
Check(logoutNotifications.SequenceEqual(new[] { "BackToCharacterSelection", "CharacterList" }),
    "Character selection is notified of logout before the refreshed list");
Check(!state.HasActiveBuff(4, 0x42) && !buffManager.HasBuff(0x42, BuffEffectId.ManaShield) && !party.IsMember(0x43),
    "Returning to character selection clears both buff registries and old party targets without disconnecting");
Check(!partyPanel.Visible && partyPanel.Controls.Count == 0, "Returning to selection also empties the party HUD");
partyPanel.Dispose();
networkProperty.SetValue(null, previousNetwork);
loggerProperty.SetValue(null, previousLogger);
await network.SendLoginRequestAsync("test", "example");
Check(DrainLoginOutput().Length == 0, "Returning to character selection keeps the account authenticated");
// A local write failure does not always produce a Disconnected event.
long failedAttempt;
using (var failedWrite = new Connection(new LoginTestPipe(new Pipe().Reader, new Pipe().Writer), null, null,
           NullLogger<Connection>.Instance))
{
    await failedWrite.Output.CompleteAsync();
    var transport = connectionManager.GetType().GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!;
    transport.SetValue(connectionManager, failedWrite);
    bool sent = await network.SendSelectCharacterRequestAsync("Second");
    failedAttempt = (long)selectionAttempt.GetValue(network)!;
    Check(!sent && network.IsConnected && network.CurrentState == ClientConnectionState.ConnectedToGameServer,
        "A failed selection write releases the pending selection while the connection stays open");
    transport.SetValue(connectionManager, loginConnection);
}
await Route(C1(0x07, 1, 0x00, 0x42, 4));
await Route(lateRoster);
Check(!state.HasActiveBuff(4, state.Id) && !buffManager.HasBuff(state.Id, BuffEffectId.ManaShield) && party.GetPartyMembers().Count == 0,
    "Late party and magic packets cannot repopulate the character list screen");
bool nextSelectionSent = await network.SendSelectCharacterRequestAsync("Second");
await (Task)selectionTimer.Invoke(network, [failedAttempt, Task.CompletedTask])!;
Check(network.IsConnected && network.CurrentState == ClientConnectionState.SelectingCharacter,
    "An old timeout cannot disconnect a newer attempt to select the same character");
Check(nextSelectionSent && DrainLoginOutput().Length > 0 && state.Id == 0x42 &&
      !state.HasActiveBuff(4, state.Id) && !buffManager.HasBuff(state.Id, BuffEffectId.ManaShield),
    "The next character reusing the ID does not inherit a late buff from the previous character");
await Route(C1(0xF3, 0x00, 0, 0, 0, 0));
Check(network.CurrentState == ClientConnectionState.SelectingCharacter && logoutNotifications.Count == 2,
    "A delayed roster refresh cannot clear the pending character selection");
await Route(C1(0x07, 1, 0x00, 0x42, 4));
await Route(C1(0x29, 0, 30, 0));
await Route(lateRoster);
await Route(selectedInfo);
Check(!state.HasActiveBuff(4, state.Id) && !state.HasActiveBuff(240, state.Id) &&
      !buffManager.HasBuff(state.Id, BuffEffectId.ManaShield) && party.GetPartyMembers().Count == 0,
    "The second character does not inherit magic, item effects or party packets received while selection was pending");
_ = DrainLoginOutput();
await Route(C1(0xF3, 0x00, 0, 0, 0, 0));
Check(network.CurrentState == ClientConnectionState.InGame && state.Name == "Second" && logoutNotifications.Count == 2,
    "A delayed roster refresh cannot send an entered character back to selection without logout");
typeof(NetworkManager).GetMethod("UpdateState", BindingFlags.Instance | BindingFlags.NonPublic)!
    .Invoke(network, [ClientConnectionState.Disconnected]);
await Route(C1(0xF1, 0x00, 1, 0, 0x42, 0, 0, 0, 0, 0));
await network.SendLoginRequestAsync("test", "example");
Check(DrainLoginOutput().Length == firstLogin.Length && network.CurrentState == ClientConnectionState.Authenticating,
    "A new game-server session can authenticate after disconnecting");
await network.GetCharacterService().SendConsumeItemRequestAsync(25, fruitUsage: FruitUsage.AddPoints);
var addFruitPacket = DrainLoginOutput();
Check(addFruitPacket is [0xC3, 6, 0x26, 25, 0, 0], "Fruit consumption requests adding points on right-click",
    Convert.ToHexString(addFruitPacket));
await network.GetCharacterService().SendConsumeItemRequestAsync(25, fruitUsage: FruitUsage.RemovePoints);
var removeFruitPacket = DrainLoginOutput();
Check(removeFruitPacket is [0xC3, 6, 0x26, 25, 0, 1], "Fruit consumption can request removing points",
    Convert.ToHexString(removeFruitPacket));

var characterService = network.GetCharacterService();
await characterService.SendAddMasterSkillPointRequestAsync(300);
Check(DrainLoginOutput() is [0xC1, 8, 0xF3, 0x52, 0x2C, 0x01, 0, 0],
    "A mastery click sends the skill number as a zero-extended little-endian value");
// The final socket is missing. A 12-byte prefix does not make this a classic drop.
{
    byte[] socketDrop = [0x10, 0x21, 0, 50, 0x89, 1, 2, 5, 1, 2, 3, 4, 5];
    await Route(C2(0x20, [1, 0x12, 0x37, 5, 6, .. socketDrop[..^1]]));
    Check(network.GetScopeManager().GetScopeObjectByMaskedId(0x1237) == null,
        "A truncated extended socket drop cannot be published using a fixed item size");
}
// OpenMU reads the destination immediately after the fixed item, even for its compact legacy records.
foreach (var (protocol, version, raw) in new (TargetProtocolVersion, string, byte[])[]
{
    (TargetProtocolVersion.Version075, "0.75", [0xED, 0x24, 11]),
    (TargetProtocolVersion.Version097, "0.97", [0xCD, 0x24, 11, 0x80]),
    (TargetProtocolVersion.Season6, "1.04d", [13, 0x24, 11, 0, 0, 0xE0, 0, 0, 0, 0, 0, 0])
})
{
    var fixedSettings = new MuOnlineSettings { ProtocolVersion = protocol.ToString(), ClientVersion = version };
    var fixedState = new CharacterState(logs);
    await using var fixedNetwork = new NetworkManager(logs, fixedSettings, fixedState, new ScopeManager(logs, fixedState));
    var handler = new Client.Main.Networking.PacketHandling.Handlers.InventoryHandler(logs, fixedState, fixedNetwork, protocol);
    var snapshot = C2(0xF3, [0x10, 1, 12, .. raw]);
    snapshot[0] = 0xC4;
    await handler.HandleCharacterInventoryAsync(snapshot);
    if (!fixedState.GetInventoryItems().TryGetValue(12, out var stored))
    {
        Check(false, $"{version} imports a complete fixed item");
        continue;
    }

    Check(ItemDatabase.TryGetItemGroupAndNumber(stored, out var group, out var number) && group == 14 && number == 13,
        $"{version} preserves both the group and number of the jewel");

    // Both drops must use the same record format as the inventory. Reading a
    // compact item as 12 bytes used to swallow the second drop's id and position.
    var dropRouter = (PacketRouter)typeof(NetworkManager).GetField("_packetRouter", BindingFlags.Instance | BindingFlags.NonPublic)!
        .GetValue(fixedNetwork)!;
    dropRouter.SetRoutingMode(false);
    var dropScope = fixedNetwork.GetScopeManager();
    var dropList = C2(0x20, [2, 0x92, 0x34, 1, 2, .. raw, 0x12, 0x35, 3, 4, .. raw]);
    var partialDrops = dropList[..^1];
    BinaryPrimitives.WriteUInt16BigEndian(partialDrops.AsSpan(1), (ushort)partialDrops.Length);
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(partialDrops));
    Check(dropScope.GetScopeObjectByMaskedId(0x1234) == null,
        $"{version} rejects a truncated drop list before publishing its first item");
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(dropList));
    Check(dropScope.GetScopeObjectByMaskedId(0x1234) is ItemScopeObject { RawId: 0x9234, PositionX: 1, PositionY: 2 } firstDrop &&
          dropScope.GetScopeObjectByMaskedId(0x1235) is ItemScopeObject { RawId: 0x1235, PositionX: 3, PositionY: 4 } secondDrop &&
          firstDrop.ItemData.Span.SequenceEqual(stored) && secondDrop.ItemData.Span.SequenceEqual(stored),
        $"{version} preserves both dropped items and the fresh-drop flag at their own coordinates");

    var zenPacket = protocol == TargetProtocolVersion.Version075
        ? C2(0x20, [1, 0x92, 0x36, 7, 8, 0xEF, 0x12, 0x34, 0x56, 0])
        : C2(0x20, [1, 0x92, 0x36, 7, 8, 15, 0x12, 0x34, 0, 0x56, 0xE0, 0, 0, 0, 0, 0, 0]);
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(zenPacket));
    Check(dropScope.GetScopeObjectByMaskedId(0x1236) is MoneyScopeObject { RawId: 0x9236, Amount: 0x123456, PositionX: 7, PositionY: 8 },
        $"{version} reads all three Zen bytes at the protocol-specific offsets");
    dropScope.ClearDroppedItemsFromScope();

    // All three serializers put the slot at byte 3 of C3 22, even for slot 1.
    byte[] pickup = [0xC3, (byte)(4 + raw.Length), 0x22, 1, .. raw];
    fixedState.SetPendingPickupRawId(0x9234);
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(pickup));
    Check(fixedState.PendingPickupRawId == null && fixedState.GetInventoryItems().TryGetValue(1, out var picked) &&
          picked.AsSpan().SequenceEqual(stored), $"{version} completes a pickup into slot 1 with the inventory item format");
    byte[] money = [0xC3, 8, 0x22, 0xFE, 0, 0, 1, 2];
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(money));
    fixedState.SetPendingPickupRawId(0x9236);
    byte[] moneyLimit = [0xC3, 4, 0x22, 0xFE];
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(moneyLimit));
    Check(fixedState.PendingPickupRawId == null && fixedState.InventoryZen == 258,
        $"{version} distinguishes the money limit from the longer balance update with the same result byte");

    byte[] extendedBaseStats = C1([0xF3, 0x32, 99, .. new byte[19]]);
    await dropRouter.RoutePacketAsync(new ReadOnlySequence<byte>(extendedBaseStats));
    Check(fixedState.Strength == (protocol == TargetProtocolVersion.Season6 ? 99 : 0),
        $"{version} only accepts extended base stats on the Season 6 protocol");

    var writer = new ArrayBufferWriter<byte>();
    writer.Advance(PacketBuilder.BuildPlayerShopMovePacket(writer, 12, 204, stored, protocol));
    byte[] expectedMove = [0xC3, (byte)(7 + raw.Length), 0x24, 0, 12, .. raw, 4, 204];
    Check(writer.WrittenSpan.SequenceEqual(expectedMove), $"{version} restores the wire item before the shop slot");
    Check(fixedState.TryBeginPlayerShopMove(12, 204) &&
          !await fixedNetwork.GetCharacterService().SendPlayerShopMoveAsync(12, 204, protocol, stored) &&
          !fixedState.IsStorageMovePending && fixedState.HasInventoryItem(12),
        $"{version} releases a move rejected before connection without losing the source");
}
{
    byte[] invalid = [1, 2];
    state.AddOrUpdateInventoryItem(12, invalid);
    Check(state.TryBeginStorageMove(ItemStorageKind.Inventory, 12, ItemStorageKind.Vault, 8) &&
          !await characterService.SendStorageItemMoveAsync(ItemStorageKind.Inventory, 12, ItemStorageKind.Vault, 8,
              TargetProtocolVersion.Version097, invalid) &&
          !state.IsStorageMovePending && state.HasInventoryItem(12) && DrainLoginOutput().Length == 0,
        "A fixed move rejected by the packet builder releases the reservation and writes nothing");
}
// A rejected inventory list must request the authoritative contents once, even with the window hidden.
using (var inventoryView = new Client.Main.Controls.UI.Game.Inventory.InventoryControl(network, logs))
{
    inventoryView.HookEvents();
    var poll = inventoryView.GetType().GetMethod("CheckInventoryRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!;
    await Route(C2(0xF3, [0x10, 1, 12, 0x10]));
    poll.Invoke(inventoryView, null);
    poll.Invoke(inventoryView, null);
    Check(DrainLoginOutput() is [0xC3, 4, 0xF3, 0x10] && state.InventoryRefreshRequired,
        "Two frames waiting for a replacement inventory request exactly one list");
    await Route(C2(0xF3, [0x10, 0]));
    Check(!state.IsStorageMovePending, "A complete server response unlocks item movement");
}
// The extended protocol omits item bytes from a move, even for long socket records.
foreach (byte[] socketItem in new byte[][]
{
    [0x10, 0x21, 0, 50, 0x81, 1, 5, 1, 2, 3, 4, 5],
    [0x10, 0x21, 0, 50, 0xB9, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5]
})
{
    await characterService.SendStorageItemMoveAsync(ItemStorageKind.Inventory, 12, ItemStorageKind.Trade, 0,
        network.TargetVersion, socketItem);
    Check(DrainLoginOutput() is [0xC3, 7, 0x24, 0, 12, 1, 0],
        $"An extended {socketItem.Length}-byte item keeps the trade destination at bytes 5 and 6");
}
await Route(C1(0xA0, 7, 0xAA, 0x36));
Check(state.HasLegacyQuestStateList &&
      state.GetLegacyQuestState(5) == LegacyQuestState.Active &&
      state.GetLegacyQuestState(6) == LegacyQuestState.Inactive,
    "The legacy quest list preserves an active Barracks quest");
await Route(C1(0xA0, 7, 0xAA, 0x1A));
Check(state.GetLegacyQuestState(5) == LegacyQuestState.Complete &&
      state.GetLegacyQuestState(6) == LegacyQuestState.Active,
    "The next quest list replaces the Barracks quest with the active Refuge quest");

await characterService.SendEnterOnWerewolfRequestAsync(0x9234);
var barracksPackets = DrainLoginOutput();
Check(barracksPackets is [0xC3, 5, 0x30, 0x12, 0x34, 0xC1, 4, 0xD0, 0x07],
    "Barracks entry opens Quarrel's NPC dialog first so OpenMU can validate the opened NPC",
    Convert.ToHexString(barracksPackets));
await characterService.SendCloseNpcRequestAsync();
_ = DrainLoginOutput();

// Current and 92-byte extended character info both carry resets. Retail packets have no field.
foreach (int length in new[] { 92, CharacterInformationExtended.Length }.Distinct())
{
    var info = new byte[length];
    _ = new CharacterInformationExtended(info) { Resets = 513 };
    info[1] = (byte)length;
    await Route(info);
    Check(state.Resets == 513, $"F3/03 reads the reset count from the {length}-byte extended packet");
}
var retailInfo = new byte[CharacterInformation.Length];
_ = new CharacterInformation(retailInfo);
await Route(retailInfo);
Check(state.Resets == null, "F3/03 without a reset count clears the previous character's value");

// The list carries no NPC ID. Drop responses after closing a conversation and accept fresh ones after reopening.
var merchantWindow = new byte[NpcWindowResponse.Length];
_ = new NpcWindowResponse(merchantWindow) { Window = NpcWindowResponse.NpcWindow.Merchant };
var merchantItems = C2(0x31, [0, 1, 0, 0xE0, 13, 0, 1, 0]);
await characterService.SendTalkToNpcRequestAsync(0x0011);
await characterService.SendCloseNpcRequestAsync();
await Route(merchantWindow);
await Route(merchantItems);
Check(!NpcShopControl.Instance.Visible && state.GetShopItems().Count == 0,
    "Merchant responses after closing the conversation do not open a stale shop");
await characterService.SendTalkToNpcRequestAsync(0x0011);
await router.RoutePacketAsync(new ReadOnlySequence<byte>(merchantWindow));
await router.RoutePacketAsync(new ReadOnlySequence<byte>(merchantItems));
await characterService.SendCloseNpcRequestAsync();
await characterService.SendTalkToNpcRequestAsync(0x0011);
dispatcher.ProcessPending();
Check(!NpcShopControl.Instance.Visible && state.GetShopItems().Count == 0,
    "Queued responses from a closed conversation do not attach to its replacement");
await Route(merchantWindow);
await Route(merchantItems);
Check(NpcShopControl.Instance.Visible && state.GetShopItems().ContainsKey(0),
    "Reopening the merchant accepts the new window and item list");
{
    byte[] firstItem = [0x10, 0x21, 0, 50, 0x80, 5, 1, 2, 3, 4, 5];
    byte[] secondItem = [0x10, 0x22, 0, 50, 0x89, 1, 2, 5, 1, 2, 3, 4, 5];
    await Route(C2(0x31, [0, 2, 0, .. firstItem, 8, .. secondItem]));
    var listedItems = state.GetShopItems();
    Check(listedItems.TryGetValue(0, out var first) && first.SequenceEqual(firstItem) &&
          listedItems.TryGetValue(8, out var second) && second.SequenceEqual(secondItem),
        "Two extended merchant records totaling 24 bytes preserve their own boundaries");
    await Route(C2(0x31, [0, 2, 1, .. firstItem, 9, 0x10]));
    Check(state.GetShopItems().ContainsKey(8) && !state.GetShopItems().ContainsKey(1),
        "A truncated store list cannot publish a partial replacement");
}
NpcShopControl.Instance.CloseWindow();

// The cash shop uses script version identifiers and separate wallet balances.
var cashShop = network.GetCashShopManager();
await Route(C1(0xD2, 0x0C, 1, 0, 0xEA, 0x07, 3, 0));
Check(cashShop.ScriptVersion == (1, 2026, 3) && CashShopCatalog.ScriptFolder(1, 2026, 3) == "1.2026.003",
    "D2/0C selects the advertised catalog version");
var wallet = new byte[45];
wallet[0] = 0xC1; wallet[1] = 45; wallet[2] = 0xD2; wallet[3] = 1;
BinaryPrimitives.WriteDoubleLittleEndian(wallet.AsSpan(13), 153.5);
BinaryPrimitives.WriteDoubleLittleEndian(wallet.AsSpan(21), 252.25);
BinaryPrimitives.WriteDoubleLittleEndian(wallet.AsSpan(37), 321);
await Route(wallet);
Check(cashShop.WCoinC == 153.5 && cashShop.WCoinP == 252.25 && cashShop.GoblinPoints == 321,
    "D2/01 stores all three wallet balances independently");
BinaryPrimitives.WriteDoubleLittleEndian(wallet.AsSpan(37), double.NaN);
await Route(wallet);
Check(cashShop.GoblinPoints == 321, "An invalid balance leaves the last server wallet intact");
await Route(C1(0xD2, 0x02, 0));
Check(!cashShop.IsOpen, "D2/02 rejects access to the shop");
await Route(C1(0xD2, 0x02, 1));
Check(cashShop.IsOpen, "D2/02 grants access to the shop");

var packageFields = Enumerable.Repeat(string.Empty, 26).ToArray();
packageFields[0] = "1"; packageFields[2] = "7"; packageFields[3] = "Test package";
packageFields[5] = "25"; packageFields[8] = "182"; packageFields[9] = "184"; packageFields[19] = "10";
packageFields[23] = "12"; packageFields[25] = "508";
var catalog = CashShopCatalog.Parse(["1@Supplies@0@0@0@1"], [string.Join('@', packageFields)], ["10@Test item@@1@Day(s)@25@12"]);
Check(catalog.GetPackages(1).Single() is { Seq: 7, IsGiftable: true } &&
      catalog.DescribePriceOption(12) == "25 - 1 Day(s)", "Cash shop script links packages to their item price options");
var periodItem = C1(0xD2, 0x12, 0, 0, 25, 0, 0, 0, 0, 0);
BinaryPrimitives.WriteUInt32LittleEndian(periodItem.AsSpan(8), 2_000_000_000);
await Route(periodItem);
Check(state.TryGetItemExpiration(25, out var end) && end == DateTimeOffset.FromUnixTimeSeconds(2_000_000_000).UtcDateTime,
    "D2/12 records a period item's expiry against its inventory slot");
state.RemoveInventoryItem(25);
Check(!state.TryGetItemExpiration(25, out _), "A removed period item does not leave an expiry on the slot");

await Route([0xC3, 9, 0x4A, 0x01, 0x0E, 0, 0x42, 0x80, 0x43]);

// Each 4B is a fresh, ordered cast. The server pads unused slots with 10000.
{
    var parseTargets = typeof(Client.Main.Networking.PacketHandling.Handlers.CharacterDataHandler)
        .GetMethod("GetDarkSideTargets", BindingFlags.Static | BindingFlags.NonPublic)!;
    ushort[] ReadTargets(byte[] bytes)
    {
        MUnique.OpenMU.Network.Packets.ServerToClient.RageAttackRangeResponse response = bytes.AsMemory();
        return (ushort[])parseTargets.Invoke(null, [response, (ushort)0x42])!;
    }

    var full = C1(0x4B, 0, 7, 1, 1, 2, 2, 2, 3, 2, 4, 2, 5, 2);
    var one = C1(0x4B, 0, 0x2F, 2, 0x42, 0, 7, 0, 7, 0, 0x10, 0x27, 0x10, 0x27);
    var empty = C1(0x4B, 0, 7, 1, 0x10, 0x27, 0x10, 0x27, 0x10, 0x27, 0x10, 0x27, 0x10, 0x27);
    Check(ReadTargets(full).SequenceEqual(new ushort[] { 513, 514, 515, 516, 517 }),
        "Dark Side preserves all five server targets and their little-endian IDs");
    Check(ReadTargets(one).SequenceEqual(new ushort[] { 7 }) && ReadTargets(empty).Length == 0,
        "Dark Side excludes caster, duplicates and padding without reusing a previous cast");
    await Route(full);
    await Route(one);
    await Route(empty);
    await Route(C1(0x4B, 0, 7, 1));
}

// Nothing of the above may end up as unhandled.
var unhandled = router.GetUnhandledPacketCounts();
Check(unhandled.Count == 0, "All packets were routed to a handler", string.Join(", ", unhandled.Select(u => $"{u.Key.Code:X2}-{u.Key.SubCode:X2}")));

Console.WriteLine(failures == 0 ? "Gameplay packet checks passed." : $"Gameplay packet checks: {failures} failure(s).");
return failures == 0 ? 0 : 1;

sealed class HitReactionProbe : MonsterObject
{
    public int ReactionCount { get; private set; }
    public override void OnReceiveDamage() => ReactionCount++;
}

sealed record LoginTestPipe(PipeReader Input, PipeWriter Output) : IDuplexPipe;
