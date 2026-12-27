// Offline checks for the MU Helper: the 257-byte configuration layout (as read by OpenMU's MuHelperSettingsSerializer)
// survives a parse / serialize round trip, and 0xAE / 0xBF-0x51 are routed through the real PacketRouter.
using System.Buffers;
using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.CompilerServices;
using Client.Data.ATT;
using Client.Main;
using Client.Main.Configuration;
using Client.Main.Controllers;
using Client.Main.Controls;
using Client.Main.Controls.Terrain;
using Client.Main.Core.Client;
using Client.Main.Models;
using Client.Main.Networking;
using Client.Main.Networking.PacketHandling;
using Client.Main.Objects;
using Client.Main.Objects.Player;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xna.Framework;

int failures = 0;
void Check(bool ok, string name, string detail = "")
{
    if (!ok) failures++;
    Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}{(detail.Length > 0 ? " - " + detail : "")}");
}

// 1. Fields land on the offsets / bits OpenMU reads.
var config = new MuHelperConfig
{
    PickJewel = true, PickZen = true, PickExtraItems = true,
    HuntingRange = 7, ObtainRange = 4, MaxSecondsAway = 0x0123,
    BasicSkillId = 0x0215, ActivationSkill1Id = 9, DelaySkill1 = 15, ActivationSkill2Id = 0x0302, DelaySkill2 = 20,
    BuffIntervalSeconds = 60, PotionThreshold = 40, HealThreshold = 70, HealPartyThreshold = 30, DrainLifeThreshold = 90,
    UseHealPotion = true, ReturnToOriginalPosition = true, AutoHealParty = true,
    UseDarkRaven = true, Skill1UseCondition = true, Skill1SubCondition = 3,
    Skill2UseTimer = true, Skill2SubCondition = 2, PickSelectItems = true,
    DarkRavenMode = 2, AutoAcceptGuild = true, FallbackBasicAttack = true,
};
config.BuffSkillIds[0] = 28; config.BuffSkillIds[2] = 0x0410;
config.ExtraItemNames[0] = "Jewel of Bless";
config.ExtraItemNames[11] = "Box of Luck";
byte[] blob = config.ToBytes();

Check(blob.Length == 257, "Blob is 257 bytes");
Check(blob[1] == (1 << 3 | 1 << 6 | 1 << 7), "Pick-up flags (byte 1)", $"{blob[1]:X2}");
Check(blob[2] == 0x47, "Hunting / obtain range nibbles (byte 2)", $"{blob[2]:X2}");
Check(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(3)) == 0x0123, "DistanceMin word (3-4)");
Check(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(5)) == 0x0215, "Basic skill word (5-6)");
Check(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(11)) == 0x0302, "Activation skill 2 word (11-12)");
Check(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(15)) == 60, "Buff interval word (15-16)");
Check(BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(17)) == 28 && BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(21)) == 0x0410, "Buff skill words (17-22)");
Check(blob[23] == 0x74 && blob[24] == 0x93, "HP threshold nibbles (23, 24)", $"{blob[23]:X2} {blob[24]:X2}");
Check(blob[25] == (1 << 0 | 1 << 4 | 1 << 7), "Behaviour flags (byte 25)", $"{blob[25]:X2}");
Check(blob[26] == (1 << 1 | 1 << 4 | 3 << 6), "Skill 1 flags (byte 26)", $"{blob[26]:X2}");
Check(blob[27] == (1 << 0 | 2 << 3 | 1 << 7), "Skill 2 / pick-up mode flags (byte 27)", $"{blob[27]:X2}");
Check(blob[28] == 2 && blob[29] == (1 << 2 | 1 << 3), "Pet mode and helper flags (28, 29)");
Check(System.Text.Encoding.ASCII.GetString(blob, 65, 14) == "Jewel of Bless" && blob[79] == 0, "Extra item name slot 0 (65)");
Check(System.Text.Encoding.ASCII.GetString(blob, 65 + 11 * 15, 11) == "Box of Luck", "Extra item name slot 11 (230)");

var parsed = MuHelperConfig.Parse(blob);
Check(parsed.ToBytes().AsSpan().SequenceEqual(blob), "Serialized config round-trips");
Check(parsed.HuntingRange == 7 && parsed.PotionThreshold == 40 && parsed.Skill1SubCondition == 3 && parsed.ExtraItemNames[11] == "Box of Luck",
    "Parsed values match");

// 2. A received blob is written back unchanged, including bytes the client does not use (marker, padding, spare bits).
var random = new Random(1234);
for (int run = 0; run < 200; run++)
{
    var raw = new byte[257];
    random.NextBytes(raw);
    for (int slot = 0; slot < 12; slot++)
    {
        var name = raw.AsSpan(65 + slot * 15, 15);
        int end = name.IndexOf((byte)0);
        if (end >= 0) name[end..].Clear(); // names end at the first terminator
    }

    if (!MuHelperConfig.Parse(raw).ToBytes().AsSpan().SequenceEqual(raw))
    {
        Check(false, "Random blob round-trips", $"run {run}");
        break;
    }
    if (run == 199) Check(true, "Random blobs round-trip (200 runs)");
}

// 2b. An approach that makes no progress is given up after the timeout; progress or a new id restarts it.
var approach = new MuHelperApproach();
Check(!approach.IsStuck(7, 10f, 0) && !approach.IsStuck(7, 10f, MuHelperApproach.TimeoutMs - 1), "No progress: not stuck before the timeout");
Check(approach.IsStuck(7, 10.2f, MuHelperApproach.TimeoutMs), "No progress: stuck at the timeout");
approach = new MuHelperApproach();
approach.IsStuck(7, 10f, 0);
Check(!approach.IsStuck(7, 8f, 3000) && !approach.IsStuck(7, 8f, 6000) && approach.IsStuck(7, 8f, 7000), "Getting closer restarts the timeout");
Check(!approach.IsStuck(8, 8f, 7000), "A new target restarts the timeout");
approach.Reset();
Check(!approach.IsStuck(8, 8f, 20000), "Reset restarts the timeout");

// 2c. A single helper lookup must see the same commands as the UI, including synthetic Dark Raven skills.
var logs = NullLoggerFactory.Instance;
var state = new CharacterState(logs) { Id = 0x0042, Name = "Tester" };
var heal = new SkillEntryState { SkillId = 26, SkillLevel = 4 };
state.AddOrUpdateSkill(heal);
Check(state.FindSkill(26) == heal && state.FindSkill(0) == null && state.FindSkill(65536 + 26) == null,
    "Helper lookup preserves learned skill data without wrapping an invalid ID");
Check(state.FindSkill(120) == null, "Dark Raven commands need the pet");
state.SetDarkRavenEquipped(true);
Check(Enumerable.Range(120, 4).All(id => state.FindSkill(id) is { SkillLevel: 1 } skill && skill.SkillId == id)
      && state.FindSkill(119) == null && state.FindSkill(124) == null, "Only Dark Raven commands 120-123 appear");
var learnedCommand = new SkillEntryState { SkillId = 121, SkillLevel = 3 };
state.AddOrUpdateSkill(learnedCommand);
Check(state.FindSkill(121) == learnedCommand && state.GetSkills().Count(s => s.SkillId == 121) == 1,
    "Learned command takes precedence over the pet fallback");
state.SetDarkRavenEquipped(false);
Check(state.FindSkill(121) == learnedCommand && state.FindSkill(123) == null,
    "Unequipping removes only synthetic commands");
state.ClearSkillList();
Check(state.FindSkill(26) == null, "Helper does not retain skills across a skill list reset");

// 2d. A helper detour can exceed the 15 directions of one walk packet.
var encodeWalk = typeof(WalkerObject).GetMethod("BuildServerDirections", BindingFlags.Static | BindingFlags.NonPublic)!;
foreach (int length in new[] { 14, 15, 16, 31 })
{
    var start = new Vector2(30, 30);
    var path = new List<Vector2>();
    var expected = new List<byte>();
    var tile = start;
    for (int step = 0; step < length; step++)
    {
        bool east = step % 4 != 1;
        tile += east ? Vector2.UnitX : Vector2.UnitY;
        expected.Add(east ? (byte)4 : (byte)2);
        path.Add(tile);
    }

    var encoded = new List<byte>();
    for (int offset = 0; offset < length; offset += 15)
    {
        var source = offset == 0 ? start : path[offset - 1];
        var segment = (byte[])encodeWalk.Invoke(null, new object[] { path, source, offset })!;
        Check(segment.Length == Math.Min(15, length - offset), $"Walk segment length at {offset} of {length}");
        encoded.AddRange(segment);
    }
    Check(encoded.SequenceEqual(expected), $"All {length} steps survive segment boundaries in order");
}

// A queued cast belongs to the walk that approached its target, even after the mouse button is released.
var canContinueApproach = typeof(MuGame).Assembly.GetType("Client.Main.Scenes.GameSceneSkillController")!
    .GetMethod("CanContinueApproach", BindingFlags.Static | BindingFlags.NonPublic)!
    .CreateDelegate<Func<PlayerObject, uint, bool>>();
var cancelApproach = typeof(WalkerObject).GetMethod("CancelApproach", BindingFlags.Instance | BindingFlags.NonPublic)!
    .CreateDelegate<Action<WalkerObject, uint>>();
var walker = new MovementProbe();
foreach (Action stop in new Action[] { walker.StopMovement, walker.Reset })
{
    uint oldRequest = walker.StartApproach();
    stop();
    walker.DeliverOldPath(oldRequest);
    Check(!walker.MovementIntent && !walker.HasSteps, $"{stop.Method.Name} rejects an already posted path");
    Check(!canContinueApproach(walker, oldRequest), $"{stop.Method.Name} prevents a queued skill from restarting the walk");
    uint retry = walker.StartApproach();
    Check(retry != oldRequest && walker.MovementIntent, $"{stop.Method.Name} allows a fresh approach");
}
uint oldTarget = walker.StartApproach();
uint newTarget = walker.StartApproach();
walker.DeliverOldPath(oldTarget);
cancelApproach(walker, oldTarget);
Check(!canContinueApproach(walker, oldTarget) && canContinueApproach(walker, newTarget) &&
      walker.MovementIntent && !walker.HasSteps,
    "A stale result or pending cast cannot cancel or replace a new movement order");
walker.Arrive();
Check(canContinueApproach(walker, newTarget), "A queued skill can still cast on normal arrival");
uint reachedRange = walker.StartApproach();
walker.QueueSteps();
cancelApproach(walker, reachedRange);
Check(!walker.HasSteps && !walker.MovementIntent,
    "Casting within range drops the remaining walk to the target tile");

// Use the collision map without initializing a viewport, as in EventPacketChecks.
var world = (WalkableWorldControl)RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.BloodCastle1World));
var terrain = (TerrainControl)RuntimeHelpers.GetUninitializedObject(typeof(TerrainControl));
var data = new TerrainData { Attributes = new TerrainAttribute() };
typeof(WorldControl).GetField("<Terrain>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(world, terrain);
typeof(TerrainControl).GetField("_data", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(terrain, data);
typeof(TerrainControl).GetField("_physics", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(terrain, new TerrainPhysics(data, null));
walker.World = world;
walker.ExtraHeight = 12f;
walker.Position = new Vector3(172, 154, 12);
walker.StopMovement();
Check(!walker.IsMoving && walker.MoveTargetPosition == new Vector3(172, 154, 0),
    "Stopping between tile centres prevents drift and does not apply the height offset twice");
var tickOutsideView = typeof(WalkerObject).GetMethod("UpdateOutsideView", BindingFlags.Instance | BindingFlags.NonPublic)!
    .CreateDelegate<Action<WalkerObject, GameTime>>();
var frame = new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16));
walker.QueueSteps();
tickOutsideView(walker, frame);
Check(walker.Location == new Vector2(2, 1) && walker.HasSteps && walker.MovementIntent,
    "An off-screen step advances without dropping subsequent steps");
walker.Location = new Vector2(8, 8);
Check(!walker.HasSteps && !walker.MovementIntent, "An absolute server correction cancels the previous route");
walker.QueueSteps();
walker.MoveFromServerWalk(walker.Location);
Check(!walker.HasSteps && !walker.MovementIntent, "A server walk ending on the current tile replaces the old destination");
uint sameTile = walker.StartApproach();
walker.MoveTo(walker.Location);
Check(!walker.MovementIntent && !canContinueApproach(walker, sameTile),
    "Choosing the current tile cancels a pending skill approach");
walker.QueueSteps();
walker.PlayAction((ushort)PlayerAction.PlayerDie1);
Check(walker.IsDead && !walker.HasSteps && !walker.MovementIntent && !walker.IsMoving,
    "Death stops movement before another step or segment can be sent");
walker.Dispose();

// On ring three the first square corner is reachable but still outside a four-tile interaction radius.
terrain.ApplyAttributeChange(TWFlags.NoMove, false, [(23, 78, 27, 82)]);
var npcTile = new Vector2(25, 80);
var findNpcPath = typeof(PlayerObject).GetMethod("BuildNpcApproachPath", BindingFlags.NonPublic | BindingFlags.Static)!;
var npcPath = (List<Vector2>?)findNpcPath.Invoke(null, new object[] { new Vector2(18, 83), npcTile, 4f, world, CancellationToken.None });
Check(npcPath is { Count: > 0 } && Vector2.Distance(npcPath[^1], npcTile) <= 4f && world.IsWalkable(npcPath[^1]),
    "An NPC approach ends on a reachable tile from which the interaction can actually start");

// 3. Packets through the real router.
var network = new NetworkManager(logs, new MuOnlineSettings { ProtocolVersion = "Season6" }, state, new ScopeManager(logs, state));
var router = (PacketRouter)typeof(NetworkManager).GetField("_packetRouter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(network)!;
var dispatcher = (MainThreadDispatcher)typeof(MuGame).GetField("_mainThreadDispatcher", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
router.SetRoutingMode(false);

async Task Route(byte[] packet)
{
    await router.RoutePacketAsync(new ReadOnlySequence<byte>(packet));
    dispatcher.ProcessPending();
}

var configPacket = new byte[261];
configPacket[0] = 0xC2;
BinaryPrimitives.WriteUInt16BigEndian(configPacket.AsSpan(1), 261);
configPacket[3] = 0xAE;
blob.CopyTo(configPacket, 4);
await Route(configPacket);
Check(MuHelperState.GetConfig("Tester").ToBytes().AsSpan().SequenceEqual(blob), "0xAE stores the configuration of the character");
Check(MuHelperState.GetConfig("Other").HuntingRange == new MuHelperConfig().HuntingRange, "Another character gets the defaults");

byte[] Status(bool consumeMoney, uint money, bool paused)
{
    var p = new byte[16];
    p[0] = 0xC1; p[1] = 16; p[2] = 0xBF; p[3] = 0x51;
    p[4] = (byte)(consumeMoney ? 1 : 0);
    BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), money);
    p[12] = (byte)(paused ? 1 : 0);
    return p;
}

await Route(Status(false, 0, false));
Check(MuHelperState.IsRunning, "Status start -> running");
await Route(Status(true, 1500, false));
await Route(Status(true, 2500, false));
Check(MuHelperState.IsRunning && MuHelperState.LastZenCost == 2500 && MuHelperState.TotalZenCost == 4000, "Zen charges are summed", $"{MuHelperState.TotalZenCost}");
await Route(Status(false, 0, true));
Check(!MuHelperState.IsRunning, "Status pause -> stopped");
await Route(Status(false, 0, false));
await router.OnDisconnected();
dispatcher.ProcessPending();
Check(!MuHelperState.IsRunning && MuHelperState.TotalZenCost == 0 &&
      MuHelperState.GetConfig("Tester").HuntingRange == new MuHelperConfig().HuntingRange,
      "Disconnect clears the running helper and the character's cached configuration");

var unhandled = router.GetUnhandledPacketCounts();
Check(unhandled.Count == 0, "All packets were routed to a handler", string.Join(", ", unhandled.Select(u => $"{u.Key.Code:X2}-{u.Key.SubCode:X2}")));

Console.WriteLine(failures == 0 ? "MU Helper checks passed." : $"MU Helper checks: {failures} failure(s).");
return failures == 0 ? 0 : 1;

sealed class MovementProbe : PlayerObject
{
    public bool HasSteps => _currentPath?.Count > 0;
    public void QueueSteps()
    {
        _movementIntent = true;
        _currentPath = new Queue<Vector2>([Location + Vector2.UnitX, Location + 2 * Vector2.UnitX]);
    }
    public uint StartApproach() => BeginMovement();
    public void Arrive() => _movementIntent = false;
    public void DeliverOldPath(uint request) =>
        ApplyPathOnMainThread(new List<Vector2> { Vector2.UnitX }, true, null!, Vector2.Zero, request);
}
