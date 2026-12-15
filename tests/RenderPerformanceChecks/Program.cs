using System.Reflection;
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

return failures == 0 ? 0 : 1;

sealed class Node : IChildItem<Node>
{
    public Node Parent { get; set; } = null!;
}

sealed class HeadlessControl : GameControl { }
sealed class AnimatedModel : ModelObject
{
    public AnimatedModel() => SetAnimationUpdateStride(4);
}

delegate bool ConsumeStep(float delta, bool force, bool useLod, out float consumed);
