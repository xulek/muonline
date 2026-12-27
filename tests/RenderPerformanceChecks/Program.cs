using System.Collections;
using System.Reflection;
using Client.Data.BMD;
using Client.Main;
using Client.Main.Controls;
using Client.Main.Controls.Terrain;
using Client.Main.Graphics;
using Client.Main.Helpers;
using Client.Main.Objects;
using Microsoft.Xna.Framework;

int failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}");
    if (!ok) failures++;
}

TextureChecks.Run(Check);

// World registration asks about membership synchronously from ControlAdded.
// A snapshot per registration would copy over 4 MiB for this small spawn wave.
var roots = (ChildrenCollection<Node>)Activator.CreateInstance(typeof(ChildrenCollection<Node>),
    BindingFlags.Instance | BindingFlags.NonPublic, null, new object?[] { null, true }, null)!;
bool published = true;
roots.ControlAdded += node => published &= roots.Contains(node);
var nodes = Enumerable.Range(0, 1024).Select(_ => new Node()).ToArray();
roots.Add(nodes[0]);
var initial = roots.GetSnapshot();
long start = GC.GetAllocatedBytesForCurrentThread();
for (int i = 1; i < nodes.Length; i++)
    roots.Add(nodes[i]);
long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
Check(published && allocated < 512 * 1024, "Root lookups during spawning avoid copying the world");
Check(initial.Count == 1 && initial[0] == nodes[0], "A traversal keeps its original snapshot during spawning");
roots.Insert(1, nodes[0]);
roots.Detach(nodes[0]);
Check(roots.Contains(nodes[0]), "Removing one duplicate keeps the other registered");
roots.RemoveAt(0);
Check(!roots.Contains(nodes[0]), "Removing the final copy makes a pooled object eligible for reuse");
roots.Clear();
Check(roots.Count == 0 && !roots.Contains(nodes[^1]), "Changing maps drops all membership entries");

// A teardown callback may register another root. It must not be disposed along with the old snapshot.
roots.Add(nodes[0]);
roots.Add(nodes[1]);
var beforeClear = roots.GetSnapshot();
var detached = new List<Node>();
roots.ControlRemoved += node =>
{
    detached.Add(node);
    if (detached.Count == 1)
        roots.Add(nodes[2]);
};
var removedRoots = typeof(ChildrenCollection<Node>).GetMethod("ClearAndGetRemoved",
    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(roots, null);
Check(ReferenceEquals(beforeClear, removedRoots) && detached.SequenceEqual(beforeClear) &&
      roots.Count == 1 && roots.Contains(nodes[2]),
    "World teardown reuses its snapshot and fires one removal per detached root, including during reentry");

// No game loop is running here, so target resolution follows the content worker path.
// Simulate a removal that the game thread has not yet reconciled with its lookup index.
{
    var worldType = typeof(WorldControl);
    var world = (WalkableWorldControl)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
        typeof(Client.Main.Worlds.AcheronWorld));
    const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
    var objects = worldType.GetProperty(nameof(WorldControl.Objects))!;
    objects.SetValue(world, Activator.CreateInstance(objects.PropertyType, fields, null, new object?[] { null, true }, null));
    var lookup = worldType.GetField("<WalkerObjectsById>k__BackingField", fields)!;
    lookup.SetValue(world, Activator.CreateInstance(lookup.FieldType));
    var target = new HeadlessWalker { NetworkId = 42, World = world };
    world.Objects.Add(target);
    world.WalkerObjectsById[target.NetworkId] = target;
    Check(world.TryGetWalkerById(42, out var found) && ReferenceEquals(found, target),
        "A projectile load can resolve a published target before a frame update");
    target.NetworkId = 43;
    Check(!world.TryGetWalkerById(42, out _),
        "A delayed lookup for an old ID cannot target the actor after an ID correction");
    target.NetworkId = 42;
    world.Objects.Remove(target);
    Check(!world.TryGetWalkerById(42, out _) && world.WalkerObjectsById.ContainsKey(42),
        "A worker ignores detached targets without modifying the game thread's index");

    var pending = new DisposeDuringLoad { World = world };
    pending.Load().GetAwaiter().GetResult();
    Check(pending.Status == Client.Main.Models.GameControlStatus.Disposed && pending.Releases == 1,
        "Disposal during the final transform releases late content once and cannot publish a ready object");
}

Constants.ENABLE_DYNAMIC_LIGHTS = false;
var lights = new TerrainLightManager(new TerrainData(), new HeadlessControl());
lights.AddDynamicLight(new DynamicLight());
for (int i = 0; i < 7; i++)
    lights.UpdateActiveLights(0.125f);
Check(lights.OrphanLightsPrunedCount == 0 && lights.VisibleLights.Count == 0,
    "A pending refresh while lights are disabled does not force a sweep every update");
lights.UpdateActiveLights(0.125f);
Check(lights.OrphanLightsPrunedCount == 1 && lights.DynamicLights.Count == 0,
    "Disabled lights still prune orphans at the one-second boundary");

const int size = Constants.TERRAIN_SIZE;
var data = new TerrainData { GrassWind = new float[size * size] };
Array.Fill(data.GrassWind, -999f);
Camera.Instance.Position = new Vector3(Constants.TERRAIN_SCALE, 2 * Constants.TERRAIN_SCALE, 400f);
var wind = new WindSimulator(data) { WorldIndex = 58 };
wind.Update(new GameTime(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)));
Check(MathF.Abs(wind.GetWindValue(2, 0) - 60f * MathF.Sin(102f)) < 0.01f &&
      wind.GetWindValue(2, 0) == wind.GetWindValue(2, 34) &&
      wind.GetWindValue(34, 0) == -999f && wind.GetWindValue(2, 35) == -999f,
    "Wind preserves map-specific phase and amplitude and clips rows at the camera window");

// Throttling should reduce palette samples without slowing down elapsed animation time.
var step = typeof(ModelObject).GetMethod("TryConsumeAnimationDelta", BindingFlags.Instance | BindingFlags.NonPublic)!
    .CreateDelegate<ConsumeStep>(new AnimatedModel());
Constants.ANIMATION_UPDATE_FPS = 45;
int samples = 0;
float elapsed = 0f;
for (int i = 0; i < 240; i++)
{
    if (!step(1f / 120f, false, true, out float delta)) continue;
    samples++;
    elapsed += delta;
}
Check(samples is 29 or 30 && MathF.Abs(elapsed - 2f) < 1f / 15f + 0.001f,
    "A distant model at 120 FPS samples 15 poses per second and retains the fractional remainder");
Check(step(0.001f, true, true, out float immediate) && immediate == 0.001f,
    "Action changes are visible immediately, even between scheduled pose samples");

// Exercise the pending buffer work without creating a graphics device. The model stays hidden
// so the invalidation must survive until it can actually rebuild and draw the fallback mesh.
const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
var modelType = typeof(ModelObject);
var drop = new FrozenModel { Model = new BMD { Meshes = [new BMDTextureMesh()] } };
var ensure = modelType.GetMethod("EnsureDynamicBuffers", instance)!.CreateDelegate<Action>(drop);
var frozen = modelType.GetField("_dynamicBuffersFrozen", instance)!;
var dirty = modelType.GetField("_invalidatedBufferFlags", instance)!;
var shaderConfig = modelType.GetProperty("CurrentShaderConfig", shared)!;
modelType.GetField("_contentLoaded", instance)!.SetValue(drop, true);
modelType.GetField("_gpuSkinnedOnly", instance)!.SetValue(drop, true);
bool previousMaterials = Constants.ENABLE_ITEM_MATERIAL_SHADER;
foreach (bool enabled in new[] { true, false })
{
    Constants.ENABLE_ITEM_MATERIAL_SHADER = enabled;
    modelType.GetField("_bufferShaderConfig", instance)!.SetValue(drop, shaderConfig.GetValue(null));
    frozen.SetValue(drop, true);
    dirty.SetValue(drop, ModelObject.MeshDirtyFlags.None);
    ensure();
    Check((bool)frozen.GetValue(drop)! && (ModelObject.MeshDirtyFlags)dirty.GetValue(drop)! == ModelObject.MeshDirtyFlags.None,
        "An unchanged shader keeps a stationary drop frozen");
    Constants.ENABLE_ITEM_MATERIAL_SHADER = !enabled;
    ensure();
    const ModelObject.MeshDirtyFlags required = ModelObject.MeshDirtyFlags.Material | ModelObject.MeshDirtyFlags.Lighting;
    Check(!(bool)frozen.GetValue(drop)! && ((ModelObject.MeshDirtyFlags)dirty.GetValue(drop)! & required) == required,
        $"Switching materials to {!enabled} wakes the frozen mesh and requests fresh vertex lighting");
}
var cpuPose = modelType.GetMethod("GetCachedBoneTransforms", instance)!;
Check(cpuPose.Invoke(drop, null) is Matrix[] { Length: 0 },
    "A rigid model without a skeleton can use its original vertices after GPU skinning is disabled");
drop.LinkParentAnimation = true;
Check(cpuPose.Invoke(drop, null) == null, "A linked model still waits for its parent's pose");
drop.LinkParentAnimation = false;

// The last switch is still pending. A headless loader cannot supply buffers for this
// non-empty mesh, so the first visible frame must leave the switch pending for a retry.
drop.Model.Meshes[0].Triangles = [default];
drop.ShowForBuild();
ensure();
Check(!(bool)frozen.GetValue(drop)! &&
      ((ModelObject.MeshDirtyFlags)dirty.GetValue(drop)! & ModelObject.MeshDirtyFlags.Material) != 0 &&
      !object.Equals(modelType.GetField("_bufferShaderConfig", instance)!.GetValue(drop), shaderConfig.GetValue(null)),
    "Missing fallback geometry cannot commit a shader switch and leave the drop invisible");
Constants.ENABLE_ITEM_MATERIAL_SHADER = previousMaterials;

// A world drop is a non-model root. Its model must stop using the old GPU texture before
// the next frame, even when it has no animation or lighting updates to wake it up.
var dropRoot = new DropRoot();
dropRoot.Children.Add(drop);
modelType.GetMethod("EnsureMeshRuntimeState", instance)!.Invoke(drop, [1]);
var mesh = ((Array)modelType.GetField("_meshes", instance)!.GetValue(drop)!).GetValue(0)!;
var textureKey = mesh.GetType().GetField("TextureKey")!;
textureKey.SetValue(mesh, "item/drop.ozj");
frozen.SetValue(drop, true);
dirty.SetValue(drop, ModelObject.MeshDirtyFlags.None);
modelType.GetMethod("RefreshModelTextures", shared)!.Invoke(null, [dropRoot]);
Check(!(bool)frozen.GetValue(drop)! && textureKey.GetValue(mesh) == null &&
      ((ModelObject.MeshDirtyFlags)dirty.GetValue(drop)! & ModelObject.MeshDirtyFlags.Texture) != 0,
    "Replacing textures reaches a frozen model under a non-model world root");

// A flush can retain the reusable buffer, but it must release the actor. A world or texture
// replacement must then release the whole batch, even when it was inactive at reset time.
foreach (var (cache, active, clear) in new[]
{
    ("_staticMapTransparentBatches", "_staticMapTransparentActiveBatches", "ClearStaticMapTransparentQueues"),
    ("_walkerCrowdInstancingBatches", "_walkerCrowdInstancingActiveBatches", "ClearWalkerCrowdLegacyInstancingQueues")
})
{
    var batches = (IDictionary)modelType.GetField(cache, shared)!.GetValue(null)!;
    var queue = (IList)modelType.GetField(active, shared)!.GetValue(null)!;
    var types = batches.GetType().GetGenericArguments();
    var batch = Activator.CreateInstance(types[1], nonPublic: true)!;
    var source = types[1].GetField("PoseSource")!;
    source.SetValue(batch, drop);
    batches.Add(Activator.CreateInstance(types[0])!, batch);
    queue.Add(batch);
    modelType.GetMethod(clear, shared)!.Invoke(null, null);
    Check(queue.Count == 0 && source.GetValue(batch) == null, $"{cache} releases its pose source after drawing");
    modelType.GetMethod("ResetWorldScopedInstancingState", shared)!.Invoke(null, null);
    Check(batches.Count == 0, $"{cache} releases stale texture keys between worlds");
}

// Preallocate a single CPU row. All poses below fit without invoking GPU growth or upload.
var palette = modelType.Assembly.GetType("Client.Main.Graphics.GpuSkinPalette", throwOnError: true)!;
palette.GetField("_rows", shared)!.SetValue(null, 1);
palette.GetMethod("EnsureMirror", shared)!.Invoke(null, null);
var pack = palette.GetMethod("QueuePose", shared)!;
var cursor = palette.GetField("_cursor", shared)!;
var slots = (IDictionary)palette.GetField("Slots", shared)!.GetValue(null)!;
var staticSlots = (IDictionary)palette.GetField("StaticSlots", shared)!.GetValue(null)!;
Matrix[] original = [Matrix.Identity, Matrix.CreateTranslation(1f, 2f, 3f)];
Matrix[] copy = [.. original];
pack.Invoke(null, [null, original, 1u, 2, true]);
int firstEnd = (int)cursor.GetValue(null)!;
var firstSlot = staticSlots.Values.Cast<object>().Single();
original[1] = Matrix.Identity;
pack.Invoke(null, [null, copy, 2u, 2, true]);
Check(firstEnd > 0 && (int)cursor.GetValue(null)! == firstEnd && slots.Count == 2,
    "Identical static poses reuse the packed snapshot while retaining both lookup keys");
pack.Invoke(null, [null, original, 3u, 2, true]);
Check((int)cursor.GetValue(null)! == firstEnd * 2, "A changed second bone needs its own slot");
pack.Invoke(null, [null, copy.ToArray(), 4u, 2, false]);
Check((int)cursor.GetValue(null)! == firstEnd * 3, "An animated pose does not reuse a static slot by value");

// Force a hash hit on a different packed pose. A comparison of just the first bone would
// silently substitute the other mesh's second bone in both the world and shadow passes.
foreach (object key in staticSlots.Keys.Cast<object>().ToArray())
    staticSlots[key] = firstSlot;
pack.Invoke(null, [null, original.ToArray(), 5u, 2, true]);
Check((int)cursor.GetValue(null)! == firstEnd * 4, "A hash hit cannot replace the full pose comparison");
pack.Invoke(null, [null, copy.ToArray(), 6u, 17, true]);
Check((int)cursor.GetValue(null)! == firstEnd * 6,
    "A mesh requiring extra identity bones cannot read through a short slot into another pose");

var uploadRows = palette.GetProperty("UploadedRowsThisFrame")!;
var uploadBytes = palette.GetProperty("UploadedBytesThisFrame")!;
uploadRows.SetValue(null, 1);
uploadBytes.SetValue(null, 16384);
ModelObject.BeginFrameGpuSkinningMetrics();
Check(slots.Count == 0 && staticSlots.Count == 0 &&
      (int)palette.GetProperty("StaticPoseSourcesThisFrame")!.GetValue(null)! == 0 &&
      (int)palette.GetProperty("StaticPoseSlotsThisFrame")!.GetValue(null)! == 0 &&
      (int)uploadRows.GetValue(null)! == 0 && (int)uploadBytes.GetValue(null)! == 0,
    "A frame without GPU draws releases previous bone arrays and reports zero uploads");

return failures == 0 ? 0 : 1;

sealed class Node : IChildItem<Node>
{
    public Node Parent { get; set; } = null!;
}

sealed class HeadlessControl : GameControl { }
sealed class HeadlessWalker : WalkerObject { }
sealed class DisposeDuringLoad : WorldObject
{
    public int Releases { get; private set; }

    protected override void RecalculateWorldPosition()
    {
        base.RecalculateWorldPosition();
        if (IsLoadInProgress && !IsDisposeRequested)
            Dispose();
    }

    public override void Dispose()
    {
        base.Dispose();
        if (!IsLoadInProgress)
            Releases++;
    }
}
sealed class DropRoot : WorldObject { }
sealed class FrozenModel : ModelObject
{
    public void ShowForBuild() => Status = Client.Main.Models.GameControlStatus.Ready;
    protected override bool FreezeDynamicBuffersAfterFirstBuild => true;
}
sealed class AnimatedModel : ModelObject
{
    public AnimatedModel() => SetAnimationUpdateStride(4);
}

delegate bool ConsumeStep(float delta, bool force, bool useLod, out float consumed);
