using System.Reflection;
using System.Buffers;
using System.Runtime.CompilerServices;
using Client.Data.BMD;
using Client.Main.Content;
using Client.Main.Controls;
using Client.Main.Controls.Terrain;
using Client.Main.Networking.PacketHandling;
using Client.Main.Objects;
using Client.Main.Objects.Effects;
using Client.Main.Objects.Effects.Joints;
using Client.Main.Objects.Effects.Skills;
using Client.Main.Objects.Player;
using Client.Main.Models;
using Microsoft.Xna.Framework;

int failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}");
    if (!ok) failures++;
}

Check(SkillDefinitions.GetSkillAnimation(265) == (int)PlayerAction.PlayerSkillDragonkick,
    "Dragon Slasher enters the kick action that drives the two earlier body poses");
foreach (int skillId in new[] { 266, 267, 268 })
{
    var action = (PlayerAction)SkillDefinitions.GetSkillAnimation(skillId);
    Check(action is PlayerAction.PlayerSkillAttUpOurforces or PlayerAction.PlayerSkillHpUpOurforces,
        $"Rage Fighter buff {skillId} triggers the animated body flash instead of generic magic");
}

Check(SkillDefinitions.GetSkillType(236) == SkillType.Area && SkillDefinitions.GetSkillAnimation(236) == 184,
    "Flame Strike uses the area cast and the original animation");
Check(string.IsNullOrEmpty(SkillDefinitions.GetSkillSound(236)), "Flame Strike sound is reserved for release");
foreach (int skillId in new[] { 230, 456 })
{
    Check(SkillDefinitions.GetSkillType(skillId) == SkillType.Area && SkillDefinitions.GetSkillAnimation(skillId) == 185,
        $"Lightning Shock {skillId} uses the area cast and original animation");
    Check(string.IsNullOrEmpty(SkillDefinitions.GetSkillSound(skillId)),
        $"Lightning Shock {skillId} sound is reserved for release");
}
var casterTileMethod = typeof(Client.Main.Scenes.GameScene).Assembly
    .GetType("Client.Main.Scenes.GameSceneSkillController")!
    .GetMethod("UsesCasterTileForAreaRequest", BindingFlags.Static | BindingFlags.NonPublic)!;
foreach (ushort skillId in new ushort[] { 230, 456, 8, 236, 76 })
    Check((bool)casterTileMethod.Invoke(null, new object[] { skillId })!, $"Area skill {skillId} sends the caster tile");
Check(!(bool)casterTileMethod.Invoke(null, new object[] { (ushort)38 })!, "Decay keeps its selected destination tile");
foreach (int skillId in new[] { 214, 458 })
    Check(SkillDefinitions.GetSkillType(skillId) == SkillType.Area && SkillDefinitions.GetSkillAnimation(skillId) == 168,
        $"Drain Life {skillId} uses a target-bearing area request and its original animation");
var drainTargetMethod = typeof(Client.Main.Scenes.GameScene).Assembly
    .GetType("Client.Main.Scenes.GameSceneSkillController")!
    .GetMethod("IsDrainLife", BindingFlags.Static | BindingFlags.NonPublic)!;
Check((bool)drainTargetMethod.Invoke(null, new object[] { (ushort)214 })! &&
      (bool)drainTargetMethod.Invoke(null, new object[] { (ushort)458 })! &&
      !(bool)drainTargetMethod.Invoke(null, new object[] { (ushort)38 })!,
    "Drain Life requires a selected target while ordinary area spells may target the ground");
var areaCastState = new Client.Main.Core.Client.CharacterState(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
{
    LastAreaSkillId = 214, LastAreaSkillTargetId = 0x42, LastAreaSkillSentAtMs = 1000
};
Check(areaCastState.GetRecentAreaSkillTarget(214, 1250) == 0x42 &&
      areaCastState.GetRecentAreaSkillTarget(458, 1250) == 0 &&
      areaCastState.GetRecentAreaSkillTarget(214, 2501) == 0 &&
      areaCastState.GetRecentAreaSkillTarget(214, 999) == 0,
    "Drain Life recovers only the recent target for the matching local cast");
Check(string.IsNullOrEmpty(SkillDefinitions.GetSkillSound(214)) && string.IsNullOrEmpty(SkillDefinitions.GetSkillSound(458)),
    "Drain Life sound is reserved for the timed effect release");
Type drainEffectType = typeof(PlayerObject).Assembly.GetType("Client.Main.Objects.Effects.Summoner.DrainLifeEffect")!;
var drainEffect = Activator.CreateInstance(drainEffectType, new object[] { new PlayerObject(), new PlayerObject() })!;
var drainFlags = BindingFlags.Instance | BindingFlags.NonPublic;
drainEffectType.GetMethod("SpawnEnergy", drainFlags)!.Invoke(drainEffect, new object[] { Vector3.Zero, Vector3.Zero });
var drainJoints = (Array)drainEffectType.GetField("s_joints", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
int drainJointIndex = -1;
for (int i = 0; i < drainJoints.Length; i++)
    if (ReferenceEquals(drainJoints.GetValue(i)!.GetType().GetField("Owner")!.GetValue(drainJoints.GetValue(i)), drainEffect)) { drainJointIndex = i; break; }
drainEffectType.GetMethod("MoveJoints", drainFlags)!.Invoke(drainEffect, new object[] { 1f, true });
var drainJoint = drainJoints.GetValue(drainJointIndex)!;
Type drainJointType = drainJoint.GetType();
Check((Vector3)drainJointType.GetField("Position")!.GetValue(drainJoint)! == new Vector3(0f, -3f, 6f) &&
      (float)drainJointType.GetField("Life")!.GetValue(drainJoint)! == 119f &&
      ((Vector3)drainJointType.GetField("Angle")!.GetValue(drainJoint)!).Z == 10f,
    "Drain Life energy first moves and rises before it starts homing");
drainEffectType.GetMethod("DisposeEffect", drainFlags)!.Invoke(drainEffect, null);
Check(drainJointType.GetField("Owner")!.GetValue(drainJoints.GetValue(drainJointIndex)) == null,
    "Drain Life releases its shared joint slot when the cast is disposed");
var shockCaster = new PlayerObject();
var shockWorld = (Client.Main.Controls.WalkableWorldControl)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.AcheronWorld));
var shock = new LightningShockSkillEffect().CreateEffect(new SkillEffectContext { Caster = shockCaster, World = shockWorld, SkillId = 230 })!;
Type shockType = shock.GetType();
var shockFlags = BindingFlags.Instance | BindingFlags.NonPublic;
var shockTick = shockType.GetMethod("OnTick", shockFlags)!;
shockType.GetField("_orbLife", shockFlags)!.SetValue(shock, 1f);
shockTick.Invoke(shock, new object[] { 1f });
Check(!(bool)shockType.GetField("_orbAlive", shockFlags)!.GetValue(shock)! &&
      (float)shockType.GetField("_impactLife", shockFlags)!.GetValue(shock)! == 0f,
    "Lightning Shock expires without creating a ground impact when no collision occurs");
var shockImpact = new LightningShockSkillEffect().CreateEffect(new SkillEffectContext { Caster = shockCaster, World = shockWorld, SkillId = 230 })!;
shockType.GetField("_orbAlive", shockFlags)!.SetValue(shockImpact, false);
shockType.GetMethod("StartImpact", shockFlags)!.Invoke(shockImpact, new object[] { 1f });
shockTick.Invoke(shockImpact, new object[] { 1f });
Check(Math.Abs((float)shockType.GetField("_markScale", shockFlags)!.GetValue(shockImpact)! - .95f) < .0001f &&
      Math.Abs((float)shockType.GetField("_flashScale", shockFlags)!.GetValue(shockImpact)! - .6f) < .0001f,
    "Lightning Shock impact marks and flashes grow according to their source lifetimes");
for (int i = 0; i < 80; i++) shockTick.Invoke(shockImpact, new object[] { 1f });
Check(!(bool)shockType.GetMethod("HasActiveContent", shockFlags)!.Invoke(shockImpact, null)!,
    "Lightning Shock impact and its particles eventually release the effect");
Check(SkillDefinitions.GetSkillType(16) == SkillType.Target, "Soul Barrier can target party members as well as self");
foreach (ushort target in new ushort[] { 0x42, 0x43 })
{
    var writer = new ArrayBufferWriter<byte>();
    int size = PacketBuilder.BuildSkillRequestPacket(writer, 16, target);
    writer.Advance(size);
    var packet = new MUnique.OpenMU.Network.Packets.ClientToServer.TargetedSkill(writer.WrittenSpan.ToArray());
    Check(packet.SkillId == 16 && packet.TargetId == target, $"Soul Barrier request retains target {target:X4}");
}
foreach (ushort target in new ushort[] { 0x42, 0x43 })
{
    var writer = new ArrayBufferWriter<byte>();
    int size = PacketBuilder.BuildSkillRequestPacket(writer, 71, target);
    writer.Advance(size);
    var packet = new MUnique.OpenMU.Network.Packets.ClientToServer.TargetedSkill(writer.WrittenSpan.ToArray());
    Check(packet.SkillId == 71 && packet.TargetId == target, $"Cancel Invisibility request retains target {target:X4}");
}
foreach (ushort target in new ushort[] { 0x42, 0x43 })
{
    var writer = new ArrayBufferWriter<byte>();
    int size = PacketBuilder.BuildSkillRequestPacket(writer, 72, target);
    writer.Advance(size);
    var packet = new MUnique.OpenMU.Network.Packets.ClientToServer.TargetedSkill(writer.WrittenSpan.ToArray());
    Check(packet.SkillId == 72 && packet.TargetId == target, $"Abolish Magic request retains target {target:X4}");
}
Vector3 rotated = SourceJointMath.Rotate(new Vector3(0, -1, 0), new Vector3(0, 0, 90));
Check(Vector3.Distance(rotated, Vector3.UnitX) < 0.0001f, "Source rotation sends forward to +X at yaw 90");

var fenrirCaster = new PlayerObject { NetworkId = 0x42 };
var fenrirIndex = typeof(PlayerObject).GetField("_currentVehicleIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;
var ridingField = typeof(PlayerObject).GetField("_isRiding", BindingFlags.Instance | BindingFlags.NonPublic)!;
foreach (var (vehicleIndex, expectedAction) in new (short, PlayerAction)[]
{
    (7, PlayerAction.PlayerSkillDrainLifeUni), (8, PlayerAction.PlayerSkillDrainLifeDino),
    (14, PlayerAction.PlayerSkillDrainLifeFenrir)
})
{
    ridingField.SetValue(fenrirCaster, true);
    fenrirIndex.SetValue(fenrirCaster, vehicleIndex);
    Check(fenrirCaster.GetPacketSkillAnimation(214) == (int)expectedAction &&
          fenrirCaster.GetPacketSkillAnimation(458) == (int)expectedAction,
        $"Drain Life selects mount animation for vehicle {vehicleIndex}");
}
ridingField.SetValue(fenrirCaster, false);
var plasmaWorld = (Client.Main.Controls.WalkableWorldControl)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.AcheronWorld));
var plasmaFactory = new PlasmaStormSkillEffect();
foreach (var (vehicleIndex, expectedType) in new (short, int)[] { (11, 0), (12, 2), (13, 3), (14, 1), (15, 0), (16, 2), (17, 3), (18, 1) })
{
    fenrirIndex.SetValue(fenrirCaster, vehicleIndex);
    var plasma = plasmaFactory.CreateEffect(new SkillEffectContext
    {
        Caster = fenrirCaster, World = plasmaWorld, SkillId = 76, TargetId = 0, TargetPosition = Vector3.Zero
    })!;
    var plasmaType = plasma.GetType();
    Check(ReferenceEquals(plasmaType.GetField("_mainTarget", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plasma), fenrirCaster) &&
          (int)plasmaType.GetField("_fenrirType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plasma)! == expectedType,
        $"Plasma Storm area packet uses the caster and Fenrir variant {vehicleIndex}");
}
fenrirIndex.SetValue(fenrirCaster, (short)14);
var plasmaPair = plasmaFactory.CreateEffect(new SkillEffectContext
{
    Caster = fenrirCaster, World = plasmaWorld, SkillId = 76, TargetPosition = Vector3.Zero
})!;
Type plasmaTypeForTest = plasmaPair.GetType();
plasmaTypeForTest.GetMethod("SpawnPair", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(plasmaPair, new object[] { fenrirCaster, 4 });
var plasmaJoints = (Array)plasmaTypeForTest.GetField("_joints", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plasmaPair)!;
object firstPlasmaJoint = plasmaJoints.GetValue(0)!;
object secondPlasmaJoint = plasmaJoints.GetValue(1)!;
Type plasmaJointType = firstPlasmaJoint.GetType();
Check((Vector3)plasmaJointType.GetField("Angle")!.GetValue(firstPlasmaJoint)! ==
      (Vector3)plasmaJointType.GetField("Angle")!.GetValue(secondPlasmaJoint)! &&
      (int)plasmaJointType.GetField("SubType")!.GetValue(firstPlasmaJoint)! == 1 &&
      (int)plasmaJointType.GetField("SubType")!.GetValue(secondPlasmaJoint)! == 4,
    "Plasma Storm creates each lightning pair with the same source angle and correct subtypes");
plasmaTypeForTest.GetMethod("SpawnCoil", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(plasmaPair, null);
object redCoil = plasmaJoints.GetValue(2)!;
float initialCoilWait = (float)plasmaJointType.GetField("Weapon")!.GetValue(redCoil)!;
object[] coilMoveArgs = { redCoil, 0.5f };
plasmaTypeForTest.GetMethod("MoveCoil", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, coilMoveArgs);
Check((float)plasmaJointType.GetField("Weapon")!.GetValue(coilMoveArgs[0])! == initialCoilWait - 0.5f,
    "Plasma Storm coil countdown follows the frame factor");
fenrirIndex.SetValue(fenrirCaster, (short)13);
var goldPlasma = plasmaFactory.CreateEffect(new SkillEffectContext
{
    Caster = fenrirCaster, World = plasmaWorld, SkillId = 76, TargetPosition = Vector3.Zero
})!;
plasmaTypeForTest.GetMethod("SpawnCoil", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(goldPlasma, null);
var goldJoints = (Array)plasmaTypeForTest.GetField("_joints", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(goldPlasma)!;
object goldJoint = goldJoints.GetValue(0)!;
Check((int)plasmaJointType.GetField("SubType")!.GetValue(goldJoint)! == 14 &&
      plasmaJointType.GetField("Trail")!.GetValue(goldJoint) == null &&
      (float)plasmaJointType.GetField("Life")!.GetValue(goldJoint)! == 15f,
    "gold Fenrir subtype 14 follows the source branch without inventing a spiral");
Check(fenrirCaster.GetSkillAction(76, false) == PlayerAction.PlayerFenrirSkill,
    "unarmed Plasma Storm uses the Fenrir skill animation");
fenrirCaster.CharacterClass = MUnique.OpenMU.Network.Packets.CharacterClassNumber.RageFighter;
Check(fenrirCaster.GetSkillAction(76, false) == PlayerAction.PlayerRageFenrir,
    "unarmed Rage Fighter uses its Fenrir skill animation");
fenrirCaster.Weapon2.Model = new BMD();
Check(fenrirCaster.GetSkillAction(76, false) == PlayerAction.PlayerRageFenrirOneRight,
    "Plasma Storm selects the right-hand Rage Fighter animation");
fenrirCaster.Weapon1.Model = new BMD();
Check(fenrirCaster.GetSkillAction(76, false) == PlayerAction.PlayerRageFenrirTwoSword,
    "Plasma Storm selects the two-hand Rage Fighter animation");

Assembly assembly = typeof(ModelObject).Assembly;
Type rendererType = assembly.GetType("Client.Main.Objects.Effects.Joints.SourceModelRenderer")!;
object renderer = Activator.CreateInstance(rendererType, "unused.bmd", -2, -1, true)!;
var setV = rendererType.GetMethod("SetMeshScrollV")!;
var getDeformer = rendererType.GetMethod("GetVertexDeformerForMesh", BindingFlags.Instance | BindingFlags.NonPublic)!;
setV.Invoke(renderer, new object[] { 1, 0.5f });
var mesh0 = (ITexCoordDeformer?)getDeformer.Invoke(renderer, new object[] { 0 });
var mesh1 = (ITexCoordDeformer?)getDeformer.Invoke(renderer, new object[] { 1 });
Check(mesh0 == null && mesh1 != null && mesh1.DeformTexCoord(0.1f, 0.2f) == new Vector2(0.1f, 0.7f),
    "mesh 1 animates vertically without shifting mesh 0");
rendererType.GetProperty("ScrollU")!.SetValue(renderer, 0.25f);
mesh0 = (ITexCoordDeformer?)getDeformer.Invoke(renderer, new object[] { 0 });
mesh1 = (ITexCoordDeformer?)getDeformer.Invoke(renderer, new object[] { 1 });
Check(mesh0 != null && mesh1 != null &&
      Vector2.Distance(mesh0.DeformTexCoord(0, 0), new Vector2(0.25f, 0)) < 0.0001f &&
      Vector2.Distance(mesh1.DeformTexCoord(0, 0), new Vector2(0.25f, 0.5f)) < 0.0001f,
    "shared U scroll still composes with mesh-specific V scroll");

Type blurType = assembly.GetType("Client.Main.Objects.Effects.Joints.SourceObjectBlur")!;
object blur = Activator.CreateInstance(blurType, 600)!;
var add = blurType.GetMethod("Add")!;
var move = blurType.GetMethod("Move")!;
var count = blurType.GetField("_count", BindingFlags.Instance | BindingFlags.NonPublic)!;
for (int i = 0; i < 610; i++) add.Invoke(blur, new object[] { Vector3.Zero, Vector3.One });
Check((int)count.GetValue(blur)! == 599, "object blur respects the original 599-tail limit");
for (int i = 0; i < 30; i++) move.Invoke(blur, null);
Check((int)count.GetValue(blur)! == 0, "object blur expires after 30 rendered frames");
add.Invoke(blur, new object[] { Vector3.Zero, Vector3.One });
Check((int)count.GetValue(blur)! == 1, "an expired blur can be reused for a new cast");
// Dark Knight basic weapon skills + Defense, including master strengtheners through the fallback table.
var knightWorld = (Client.Main.Controls.WalkableWorldControl)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.AcheronWorld));
var knightFlags = BindingFlags.Instance | BindingFlags.NonPublic;
foreach (var (skillId, motion) in new (ushort, string?)[]
{
    (18, null), (19, "FallingSlash"), (20, "Lunge"), (21, "Uppercut"), (22, "Cyclone"), (23, "Slash"),
    (326, "Cyclone"), (327, "Slash"), (328, "FallingSlash"), (329, "Lunge"), (479, "Cyclone")
})
{
    Check(SkillVisualEffectRegistry.HasEffect(skillId), $"Knight skill {skillId} has a visual");
    var knightCaster = new PlayerObject();
    bool spawned = SkillVisualEffectRegistry.TrySpawn(skillId,
        new SkillEffectContext { Caster = knightCaster, World = knightWorld, SkillId = skillId }, out var knightFx);
    if (!spawned || knightFx == null) { Check(false, $"Knight skill {skillId} creates its effect"); continue; }
    Type fxType = knightFx.GetType();
    if (motion != null)
        Check(fxType.GetProperty("SkillMotion", knightFlags)!.GetValue(knightFx)!.ToString() == motion,
            $"Knight skill {skillId} uses the {motion} motion");
    var hasContent = fxType.GetMethod("HasActiveContent", knightFlags)!;
    var tick = fxType.GetMethod("OnTick", knightFlags)!;
    fxType.GetMethod("OnStart", knightFlags)!.Invoke(knightFx, null);
    bool activeAtStart = (bool)hasContent.Invoke(knightFx, null)!;
    int ticks = 0;
    while (ticks < 300 && (bool)hasContent.Invoke(knightFx, null)!) { tick.Invoke(knightFx, new object[] { 1f }); ticks++; }
    Check(activeAtStart && ticks > 2 && ticks < 300, $"Knight skill {skillId} plays and finishes offline ({ticks} ticks)");
    knightFx.Dispose();
    Check(knightFx.Status == GameControlStatus.Disposed, $"Knight skill {skillId} effect disposes cleanly");
}
// Meteorite, effect lights, Nova (58 charge, 40 release) and Phoenix Shot (270).
{
    Client.Main.Constants.SOUND_EFFECTS = false;
    var fxFlags = BindingFlags.Instance | BindingFlags.NonPublic;
    // Only the terrain facade and light registry are needed. No graphics device or map assets.
    WalkableWorldControl FlatWorld()
    {
        var world = (WalkableWorldControl)RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.AcheronWorld));
        var terrain = (TerrainControl)RuntimeHelpers.GetUninitializedObject(typeof(TerrainControl));
        typeof(TerrainControl).GetField("_lightManager", fxFlags)!.SetValue(terrain, new TerrainLightManager(new TerrainData(), terrain));
        typeof(WorldControl).GetField("<Terrain>k__BackingField", fxFlags)!.SetValue(world, terrain);
        return world;
    }

    var fxWorld = FlatWorld();
    var worldField = typeof(WorldObject).GetField("_world", fxFlags)!;
    var previousLights = Client.Main.Constants.ENABLE_DYNAMIC_LIGHTS;
    var previousIntegrated = Client.Main.Constants.OPTIMIZE_FOR_INTEGRATED_GPU;
    Client.Main.Constants.ENABLE_DYNAMIC_LIGHTS = true;
    var owner = new PlayerObject();
    var nextWorld = FlatWorld();
    void Light(EffectLights lights, int slot) => lights.Set(slot, Vector3.Zero, Vector3.One, 100f, 1f);
    int Lit() => fxWorld.Terrain.DynamicLights.Count(l => l.Intensity > 0f);
    void NextFrame()
    {
        typeof(Client.Main.MuGame).GetProperty("FrameIndex")!.SetValue(null, Client.Main.MuGame.FrameIndex + 1);
        typeof(EffectLights).GetMethod("SyncFrame", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
    }

    foreach (bool integrated in new[] { true, false })
    foreach (bool oldFirst in new[] { true, false })
    {
        Client.Main.Constants.OPTIMIZE_FOR_INTEGRATED_GPU = integrated;
        int budget = integrated ? 12 : 32;
        worldField.SetValue(owner, fxWorld);
        var old = new EffectLights(owner, budget - 1);
        var fresh = new EffectLights(owner, budget);
        for (int i = 0; i < budget; i++) Light(old, 0);
        for (int i = 1; i < old.Slots; i++) Light(old, i);
        Check(Lit() == budget - 1, $"Repeated updates count once per light at budget {budget}");

        NextFrame();
        foreach (var group in oldFirst ? new[] { old, fresh } : new[] { fresh, old })
            for (int i = 0; i < group.Slots; i++) Light(group, i);
        Check(Lit() == budget, $"Existing lights count before new lights, budget {budget}, old first {oldFirst}");

        old.Hide(0);
        old.Hide(0);
        Light(fresh, 1);
        Light(old, 0);
        Check(Lit() == budget && fxWorld.Terrain.DynamicLights[0].Intensity == 0f,
            "Hiding twice frees only one slot and reactivation needs capacity");
        fresh.Clear(1);
        Light(old, 0);
        Check(Lit() == budget && fxWorld.Terrain.DynamicLights[0].Intensity > 0f,
            "Clearing a competing light lets the hidden slot reactivate");
        old.Set(0, Vector3.Zero, Vector3.One, 100f, 0f);
        Light(fresh, 1);
        Check(Lit() == budget, "Zero intensity gives the budget back to a competing light");
        fresh.Dispose();
        worldField.SetValue(owner, nextWorld);
        Light(old, 1);
        Check(fxWorld.Terrain.DynamicLights.Count == 0 && nextWorld.Terrain.DynamicLights.Count == 1,
            "Moving a multi-slot effect releases every registration on the previous terrain");
        old.Dispose();
        old.Dispose();
        Check(nextWorld.Terrain.DynamicLights.Count == 0, "Repeated disposal leaves no terrain lights");
    }
    worldField.SetValue(owner, fxWorld);
    Client.Main.Constants.OPTIMIZE_FOR_INTEGRATED_GPU = false;
    var idle = new EffectLights(owner, 32);
    for (int i = 0; i < idle.Slots; i++) Light(idle, i);
    var lastSet = (double[])typeof(EffectLights).GetField("_lastSet", fxFlags)!.GetValue(idle)!;
    Array.Fill(lastSet, -1d, 12, 20);
    Client.Main.Constants.OPTIMIZE_FOR_INTEGRATED_GPU = true;
    NextFrame();
    Check(Lit() == 12, "Shrinking the budget expires stale slots before evicting any of the twelve fresh lights");
    Array.Fill(lastSet, -1d);
    NextFrame();
    Check(Lit() == 0, "Expired lights stop illuminating the terrain even if no effect calls Set again");
    Light(idle, 0);
    worldField.SetValue(owner, null);
    NextFrame();
    Check(fxWorld.Terrain.DynamicLights.Count == 0, "A detached owner releases all registrations without another Set");
    idle.Dispose();
    Client.Main.Constants.ENABLE_DYNAMIC_LIGHTS = previousLights;
    Client.Main.Constants.OPTIMIZE_FOR_INTEGRATED_GPU = previousIntegrated;

    var batchType = assembly.GetType("Client.Main.Objects.Effects.Joints.SourceQuadBatch")!;
    var vertices = batchType.GetField("_vertices", fxFlags)!;
    var discarded = (IDisposable)Activator.CreateInstance(batchType, 2048)!;
    discarded.Dispose();
    discarded.Dispose();
    using (var first = (IDisposable)Activator.CreateInstance(batchType, 2048)!)
    using (var second = (IDisposable)Activator.CreateInstance(batchType, 2048)!)
    {
        Check(((Array)vertices.GetValue(discarded)!).Length == 0 &&
              ((Array)vertices.GetValue(first)!).Length >= 2048 * 4 &&
              !ReferenceEquals(vertices.GetValue(first), vertices.GetValue(second)),
            "Double disposal releases the quad buffer once and simultaneous casts keep distinct writable storage");
    }

    var meteorCaster = new PlayerObject();
    var pending = new MeteoriteSkillEffect().CreateEffect(new SkillEffectContext { Caster = meteorCaster, World = fxWorld, SkillId = 2 })!;
    var loading = typeof(WorldObject).GetField("_loadInProgress", fxFlags)!;
    var pendingBatch = pending.GetType().GetProperty("Batch", fxFlags)!.GetValue(pending)!;
    loading.SetValue(pending, 1);
    pending.Dispose();
    var lateModel = (WorldObject)Activator.CreateInstance(rendererType, "unused.bmd", -2, -1, true)!;
    pending.GetType().GetField("_fireModel", fxFlags)!.SetValue(pending, lateModel);
    loading.SetValue(pending, 0);
    pending.Dispose(); // The second call made by WorldObject at the end of an interrupted load.
    Check(lateModel.Status == GameControlStatus.Disposed && ((Array)vertices.GetValue(pendingBatch)!).Length == 0,
        "A model loaded after cancellation is released along with the pooled batch");

    foreach (float factor in new[] { 1f, 25f / 60f, 25f / 120f, 0f })
    {
        var meteor = new MeteoriteSkillEffect().CreateEffect(new SkillEffectContext { Caster = meteorCaster, World = fxWorld, SkillId = 2 })!;
        worldField.SetValue(meteor, fxWorld);
        var type = meteor.GetType();
        var tick = type.GetMethod("OnTick", fxFlags)!;
        var life = type.GetField("_explosionLifeTime", fxFlags)!;
        type.GetField("_ballLive", fxFlags)!.SetValue(meteor, true);
        type.GetField("_ballPosition", fxFlags)!.SetValue(meteor, -Vector3.UnitZ);
        tick.Invoke(meteor, new object[] { factor });
        Check((bool)type.GetField("_explosionLive", fxFlags)!.GetValue(meteor)! &&
              !(bool)type.GetField("_ballLive", fxFlags)!.GetValue(meteor)!,
            $"Meteorite impact survives debris throttling at frame factor {factor}");
        float remaining = (float)life.GetValue(meteor)!;
        tick.Invoke(meteor, new object[] { 1f });
        Check((float)life.GetValue(meteor)! == remaining - 1f, "Meteorite does not restart its explosion on the next tick");
        worldField.SetValue(meteor, null);
        meteor.Dispose();
    }

    foreach (ushort id in new ushort[] { 40, 58, 270 })
        Check(SkillVisualEffectRegistry.HasEffect(id), $"skill {id} resolves to a visual effect");

    int RunToEnd(object fx, int max)
    {
        var type = fx.GetType();
        var has = type.GetMethod("HasActiveContent", fxFlags)!;
        var tick = type.GetMethod("OnTick", fxFlags)!;
        int n = 0;
        while (n < max && (bool)has.Invoke(fx, null)!) { tick.Invoke(fx, new object[] { 1f }); n++; }
        return n;
    }

    Type chargeType = assembly.GetType("Client.Main.Objects.Effects.NovaChargeEffect")!;
    var activeCharges = (System.Collections.IDictionary)chargeType.GetField("Active", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
    object NewCharge(PlayerObject caster)
    {
        // GetOrCreate adds to a live world; register the same way without one.
        var fx = Activator.CreateInstance(chargeType, fxFlags, null, new object[] { caster }, null)!;
        worldField.SetValue(fx, fxWorld);
        activeCharges[caster.NetworkId] = fx;
        return fx;
    }

    // Charge -> stage update -> release (the 40 factory consumes the stage and ends the charge).
    var novaCaster = new PlayerObject { NetworkId = 0x51 };
    novaCaster.CurrentAction = PlayerAction.PlayerSkillHellBegin;
    var charge = NewCharge(novaCaster);
    var chargeTick = chargeType.GetMethod("OnTick", fxFlags)!;
    for (int i = 0; i < 30; i++) chargeTick.Invoke(charge, new object[] { 1f });
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { null, (ushort)0x51, (byte)5 });
    Check((bool)chargeType.GetMethod("HasActiveContent", fxFlags)!.Invoke(charge, null)! &&
          (byte)chargeType.GetProperty("Stage")!.GetValue(charge)! == 5,
        "Nova charge stays alive while charging and takes the server stage");
    novaCaster.CurrentAction = PlayerAction.PlayerSkillHellStart;
    var release = new NovaSkillEffect().CreateEffect(new SkillEffectContext { Caster = novaCaster, World = fxWorld, SkillId = 40 });
    Check(release != null && (byte)release.GetType().GetField("_stage", fxFlags)!.GetValue(release)! == 5 &&
          !activeCharges.Contains((ushort)0x51),
        "Nova release consumes the charge stage and unregisters the charge");
    Check(RunToEnd(charge, 200) < 200, "Nova charge visual ends after release");
    release!.GetType().GetMethod("OnStart", fxFlags)!.Invoke(release, null);
    release.GetType().GetMethod("SpawnSpirit", fxFlags)!.Invoke(release, new object[] { Vector3.Zero, Vector3.Zero, 7 });
    var spirit = ((Array)release.GetType().GetField("_spirits", fxFlags)!.GetValue(release)!).GetValue(0)!;
    Check((bool)spirit.GetType().GetField("Live")!.GetValue(spirit)! && spirit.GetType().GetField("Trail")!.GetValue(spirit) == null,
        "Nova ring sprites stay live without allocating an unused trail");
    int releaseTicks = RunToEnd(release, 400);
    Check(releaseTicks > 10 && releaseTicks < 400, $"Nova release shockwave plays and finishes offline ({releaseTicks} ticks)");
    release.Dispose();
    ((IDisposable)charge).Dispose();

    // Cancel: the caster leaves the charge action (death, safe zone) and no release ever arrives.
    var cancelCaster = new PlayerObject { NetworkId = 0x52 };
    cancelCaster.CurrentAction = PlayerAction.PlayerSkillHellBegin;
    var cancelled = NewCharge(cancelCaster);
    for (int i = 0; i < 5; i++) chargeTick.Invoke(cancelled, new object[] { 1f });
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { null, cancelCaster.NetworkId, (byte)5 });
    cancelCaster.CurrentAction = PlayerAction.PlayerDie1;
    int cancelTicks = RunToEnd(cancelled, 200);
    Check(cancelTicks < 200 && !activeCharges.Contains((ushort)0x52), $"Nova charge is cleaned up when the cast is cancelled ({cancelTicks} ticks)");
    var lateRelease = new NovaSkillEffect().CreateEffect(new SkillEffectContext { Caster = cancelCaster, World = fxWorld, SkillId = 40 });
    Check(lateRelease != null && (byte)lateRelease.GetType().GetField("_stage", fxFlags)!.GetValue(lateRelease)! == 0,
        "Nova release after a cancelled charge still plays without a stale stage");
    lateRelease?.Dispose();
    ((IDisposable)cancelled).Dispose();

    var failed = (WorldObject)NewCharge(cancelCaster);
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { null, cancelCaster.NetworkId, (byte)5 });
    typeof(WorldObject).GetProperty(nameof(WorldObject.Status))!.SetValue(failed, GameControlStatus.Error);
    failed.Dispose();
    var consume = chargeType.GetMethod("ConsumeStageAndStop")!;
    Check(!activeCharges.Contains(cancelCaster.NetworkId) &&
          (byte)consume.Invoke(null, new object?[] { null, cancelCaster.NetworkId })! == 0,
        "Disposing a failed Nova load releases both the active cast and its remembered stage");

    // Retry before the world processes the failed object's queued disposal.
    // Supply just the root collection so no map loading callbacks run.
    var objects = typeof(WorldControl).GetProperty(nameof(WorldControl.Objects))!;
    objects.SetValue(fxWorld, Activator.CreateInstance(objects.PropertyType, fxFlags, null, new object?[] { null, true }, null));
    var oldCast = (WorldObject)NewCharge(cancelCaster);
    typeof(WorldObject).GetProperty(nameof(WorldObject.Status))!.SetValue(oldCast, GameControlStatus.Error);
    var retry = new NovaStartSkillEffect().CreateEffect(new SkillEffectContext { Caster = cancelCaster, World = fxWorld, SkillId = 58 })!;
    Check(!ReferenceEquals(oldCast, retry) && fxWorld.Objects.Contains(retry), "A failed Nova charge cannot block its replacement");
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { null, cancelCaster.NetworkId, (byte)7 });
    oldCast.Dispose();
    Check(ReferenceEquals(activeCharges[cancelCaster.NetworkId], retry) &&
          (byte)consume.Invoke(null, new object?[] { null, cancelCaster.NetworkId })! == 7,
        "Late cleanup cannot unregister a newer Nova cast with the same caster ID");
    retry.Dispose();

    var beforeTransfer = (WorldObject)NewCharge(cancelCaster);
    worldField.SetValue(beforeTransfer, nextWorld);
    var afterTransfer = new NovaStartSkillEffect().CreateEffect(new SkillEffectContext { Caster = cancelCaster, World = fxWorld, SkillId = 58 })!;
    worldField.SetValue(afterTransfer, fxWorld);
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { fxWorld, cancelCaster.NetworkId, (byte)6 });
    Check(!ReferenceEquals(beforeTransfer, afterTransfer) &&
          (byte)consume.Invoke(null, new object?[] { nextWorld, cancelCaster.NetworkId })! == 0 &&
          (byte)consume.Invoke(null, new object?[] { fxWorld, cancelCaster.NetworkId })! == 6,
        "A map change starts a new Nova and a late release from the old world cannot consume its stage");
    beforeTransfer.Dispose();
    afterTransfer.Dispose();

    // No walker is in scope yet. The remembered stage belongs only to the originating map.
    var pendingWorld = (WorldControl)RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.LoadWorld));
    typeof(WorldControl).GetField("<WorldInstanceId>k__BackingField", fxFlags)!.SetValue(pendingWorld, 1L);
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { pendingWorld, cancelCaster.NetworkId, (byte)4 });
    Check((byte)consume.Invoke(null, new object?[] { fxWorld, cancelCaster.NetworkId })! == 0 &&
          (byte)consume.Invoke(null, new object?[] { pendingWorld, cancelCaster.NetworkId })! == 4,
        "A pending Nova stage cannot leak to a different world reusing the caster ID");
    chargeType.GetMethod("UpdateStage")!.Invoke(null, new object?[] { pendingWorld, cancelCaster.NetworkId, (byte)4 });
    chargeType.GetMethod("StopForCaster")!.Invoke(null, new object?[] { pendingWorld, cancelCaster.NetworkId });
    Check((byte)consume.Invoke(null, new object?[] { pendingWorld, cancelCaster.NetworkId })! == 0,
        "Cancellation also clears a stage received before the charge was created");

    // Phoenix Shot from the area packet (target area centre, no target id).
    var phoenixCaster = new PlayerObject { NetworkId = 0x53 };
    var phoenix = new PhoenixShotSkillEffect().CreateEffect(new SkillEffectContext
    {
        Caster = phoenixCaster, World = fxWorld, SkillId = 270, TargetPosition = new Vector3(300f, 0f, 0f)
    })!;
    Type phoenixType = phoenix.GetType();
    phoenixType.GetMethod("OnStart", fxFlags)!.Invoke(phoenix, null);
    var phoenixTick = phoenixType.GetMethod("OnTick", fxFlags)!;
    var impacted = phoenixType.GetProperty("Impacted", fxFlags)!;
    int flight = 0;
    while (flight < 50 && !(bool)impacted.GetValue(phoenix)!) { phoenixTick.Invoke(phoenix, new object[] { 1f }); flight++; }
    Vector3 phoenixEnd = (Vector3)phoenixType.GetField("_end", fxFlags)!.GetValue(phoenix)!;
    Check(flight > 5 && flight < 20 && Math.Abs(phoenixEnd.X - 300f) < 0.01f, $"Phoenix Shot flies to the target area ({flight} ticks)");
    int phoenixTicks = RunToEnd(phoenix, 300);
    Check(phoenixTicks > 5 && phoenixTicks < 300, $"Phoenix Shot fire impact plays and finishes offline ({phoenixTicks} ticks)");
    phoenix.Dispose();
    Check(phoenix.Status == GameControlStatus.Disposed, "Phoenix Shot effect disposes cleanly");
}
// Illusion Temple 210-213 and Doppelganger Self Explosion 239.
{
    var itWorld = (Client.Main.Controls.WalkableWorldControl)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.AcheronWorld));
    var itFlags = BindingFlags.Instance | BindingFlags.NonPublic;
    WorldObject? Spawn(ushort skillId, WalkerObject caster, ushort targetId = 0) =>
        SkillVisualEffectRegistry.TrySpawn(skillId, new SkillEffectContext { Caster = caster, TargetId = targetId, SkillId = skillId, World = itWorld }, out var fx) ? fx : null;
    bool Active(WorldObject fx) => (bool)fx.GetType().GetMethod("HasActiveContent", itFlags)!.Invoke(fx, null)!;
    int Run(WorldObject fx, int max)
    {
        var tick = fx.GetType().GetMethod("OnTick", itFlags)!;
        int n = 0;
        while (n < max && Active(fx)) { tick.Invoke(fx, new object[] { 1f }); n++; }
        return n;
    }
    void Start(WorldObject fx) => fx.GetType().GetMethod("OnStart", itFlags)!.Invoke(fx, null);

    foreach (ushort id in new ushort[] { 210, 211, 212, 213, 239 })
        Check(SkillVisualEffectRegistry.HasEffect(id), $"Skill {id} has a visual");

    var warded = new PlayerObject { NetworkId = 0x60 };
    var ward = Spawn(210, warded)!;
    Start(ward);
    Check(ward.GetType().Name == "IllusionTempleOrderEffect" && Run(ward, 100) == 100,
        "Order of Protection ward persists while the order lasts");
    Check(ReferenceEquals(Spawn(210, warded), ward), "a repeated Order of Protection refreshes the live ward");
    var endMethod = ward.GetType().GetMethod("End", BindingFlags.Static | BindingFlags.Public)!;
    endMethod.Invoke(null, new object[] { (ushort)0x60, (ushort)210 });
    int fadeTicks = Run(ward, 100);
    Check(fadeTicks > 0 && fadeTicks < 20 && !Active(ward), $"Order of Protection ward fades out after it ends ({fadeTicks} ticks)");
    ward.Dispose();
    var fresh = Spawn(210, warded);
    Check(fresh != null && !ReferenceEquals(fresh, ward), "a disposed ward is not reused");
    fresh?.Dispose();

    var bound = new PlayerObject { NetworkId = 0x61 };
    var bind = Spawn(211, warded, 0x61);
    Check(bind == null, "Order of Restraint needs a resolvable target");
    bind = Spawn(211, bound, 0x61)!;
    Start(bind);
    int bindTicks = Run(bind, 1000);
    Check(bindTicks > 450 && bindTicks < 600 && !Active(bind), $"Order of Restraint bind ends after its maximum lifetime ({bindTicks} ticks)");
    bind.Dispose();

    foreach (var (id, target) in new (ushort, ushort)[] { (212, 0), (213, 0x61) })
    {
        var fx = Spawn(id, bound, target);
        if (fx == null) { Check(false, $"Skill {id} creates its effect"); continue; }
        Start(fx);
        int ticks = Run(fx, 300);
        Check(ticks > 2 && ticks < 300, $"Skill {id} {fx.GetType().Name} plays and finishes offline ({ticks} ticks)");
        fx.Dispose();
        Check(fx.Status == GameControlStatus.Disposed, $"Skill {id} effect disposes cleanly");
    }

    var doppelganger = new Client.Main.Objects.Monsters.Doppleganger();
    var blast = Spawn(239, doppelganger);
    if (blast == null) Check(false, "Doppelganger Self Explosion creates its effect");
    else
    {
        Start(blast);
        int ticks = Run(blast, 300);
        Check(ticks > 2 && ticks < 300, $"Doppelganger Self Explosion bursts and finishes offline ({ticks} ticks)");
        blast.Dispose();
    }
}
// Master skills have no own animation entry and must reuse the replaced skill's swing.
Check(Client.Main.Core.Utilities.SkillDatabase.GetSkillAnimation(326) == Client.Main.Core.Utilities.SkillDatabase.GetSkillAnimation(22)
      && Client.Main.Core.Utilities.SkillDatabase.GetSkillAnimation(22) >= 0,
    "master Cyclone Strengthener uses the Cyclone animation");
Check(Client.Main.Core.Utilities.SkillDatabase.GetSkillAnimation(328) == Client.Main.Core.Utilities.SkillDatabase.GetSkillAnimation(19),
    "master Falling Slash Strengthener uses the Falling Slash animation");
{
    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var hero = new PlayerObject { NetworkId = 0x70 };
    foreach (string name in new[] { "MayaStormEffect", "MayaStoneRainEffect" })
    {
        var type = typeof(PlayerObject).Assembly.GetType($"Client.Main.Objects.Effects.{name}")!;
        var effect = (WorldObject)Activator.CreateInstance(type, hero, false)!;
        var active = type.GetMethod("HasActiveContent", flags)!;
        var tick = type.GetMethod("OnTick", flags)!;
        type.GetMethod("OnStart", flags)!.Invoke(effect, null);
        int ticks = 0;
        while (ticks < 400 && (bool)active.Invoke(effect, null)!)
        {
            tick.Invoke(effect, new object[] { 1f });
            ticks++;
        }

        Check(ticks is > 20 and < 400, $"{name} plays and expires without leaving its particles active");
        effect.Dispose();
        Check(effect.Status == GameControlStatus.Disposed, $"{name} disposes its render resources");
    }
}
return failures == 0 ? 0 : 1;
