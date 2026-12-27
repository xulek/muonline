using System.Collections.Concurrent;
using System.Reflection;
using Client.Main;
using Client.Main.Content;
using Client.Main.Controllers;

internal static class TextureChecks
{
    public static void Run(Action<bool, string> check)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var loader = TextureLoader.Instance;
        var entries = (ConcurrentDictionary<string, ClientTexture>)typeof(TextureLoader)
            .GetField("_textures", instance)!.GetValue(loader)!;
        var retry = typeof(ClientTexture).GetField("RetryAfterMs", instance)!;
        var cleanup = typeof(TextureLoader).GetMethod("CleanupStaleTextures", instance)!.CreateDelegate<Action>(loader);
        var dispatcher = (MainThreadDispatcher)typeof(MuGame)
            .GetField("_mainThreadDispatcher", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

        void CompleteReload(Task reload)
        {
            if (!SpinWait.SpinUntil(() =>
                {
                    dispatcher.ProcessPending();
                    return reload.IsCompleted;
                }, TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Timed out publishing the remastered terrain texture.");
            reload.GetAwaiter().GetResult();
        }

        // The remaster lookup uses the folder and basename. Use a tiny synthetic OZT as
        // the original so the test needs neither an external Data directory nor a GPU.
        var root = Directory.CreateTempSubdirectory("mu-textures-");
        var world = root.CreateSubdirectory("World1");
        string path = Path.Combine(world.FullName, "TileGround01.ozt");
        string key = TextureLoader.NormalizeTextureKey(path);
        bool previous = Constants.REMASTERED_TEXTURES;
        try
        {
            Constants.REMASTERED_TEXTURES = false;
            var missing = loader.Prepare(path);
            check(missing.GetAwaiter().GetResult() == null, "A missing file leaves no drawable texture");
            var entry = entries[key];
            long missingDeadline = (long)retry.GetValue(entry)!;

            var bytes = new byte[26];
            bytes[18] = 1; // Height. Leave the width at zero to simulate a damaged header.
            bytes[20] = 32;
            bytes[25] = 255;
            File.WriteAllBytes(path, bytes);
            check(ReferenceEquals(missing, loader.Prepare(path)), "Missing files are not probed every frame");
            retry.SetValue(entry, 0L);
            var damaged = loader.Prepare(path);
            check(damaged.GetAwaiter().GetResult() == null && entry.Info == null &&
                  (long)retry.GetValue(entry)! < missingDeadline,
                "A zero-width texture stays retryable sooner than an absent file");

            bytes[16] = 1;
            File.WriteAllBytes(path, bytes);
            retry.SetValue(entry, 0L);
            var original = loader.Prepare(path).GetAwaiter().GetResult();
            check(original is { Width: 1, Height: 1 } && ReferenceEquals(original, loader.Get(path)),
                "A repaired texture becomes usable without restarting the client");

            entry.LastAccessUtc = DateTime.UtcNow.AddHours(-1);
            entry.LastAccessFrame = MuGame.FrameIndex;
            cleanup();
            loader.Prepare(path).GetAwaiter().GetResult();
            dispatcher.ProcessPending();
            check(ReferenceEquals(loader.Get(path), original),
                "Preparing after a pause protects the entry from already queued cleanup in the same frame");

            Constants.REMASTERED_TEXTURES = true;
            var superseded = loader.ReloadRemasteredAsync();
            Constants.REMASTERED_TEXTURES = false;
            CompleteReload(superseded);
            check(ReferenceEquals(original, loader.Get(path)),
                "Changing the setting before publication prevents a late remaster from overwriting the original");

            Constants.REMASTERED_TEXTURES = true;
            CompleteReload(loader.ReloadRemasteredAsync());
            var remastered = loader.Get(path);
            check(remastered is { LogicalWidth: 256, LogicalHeight: 256 } && !ReferenceEquals(original, remastered),
                "The remastered terrain layer keeps the original tiling scale");

            File.Delete(path);
            Constants.REMASTERED_TEXTURES = false;
            CompleteReload(loader.ReloadRemasteredAsync());
            check(remastered != null && ReferenceEquals(remastered, loader.Prepare(path).GetAwaiter().GetResult()),
                "A failed switch back to the original leaves the working terrain layer available");
        }
        finally
        {
            Constants.REMASTERED_TEXTURES = previous;
            entries.TryRemove(key, out _);
            File.Delete(path);
            world.Delete();
            root.Delete();
        }
    }
}
