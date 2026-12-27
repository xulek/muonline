using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Client.Main.Core.Utilities
{
    /// <summary>First matching SoundEvents rule wins. Older data packs use the built-in choices.</summary>
    internal static class PlayerSoundEvents
    {
        private sealed record Rule(int[] Worlds, int[] Tiles, bool? SafeZone, string Holds, string[] Clips);

        private static readonly Lazy<Dictionary<string, Rule[]>> Events = new(Load);

        internal static void Preload() => _ = Events.Value;

        internal static string Pick(string name, int world = 0, int tile = 0, bool safeZone = false, string holds = null)
        {
            if (!Events.Value.TryGetValue(name, out var rules))
                return null;

            foreach (var rule in rules)
            {
                if ((rule.Holds != null && rule.Holds != holds) ||
                    (rule.SafeZone.HasValue && rule.SafeZone.Value != safeZone) ||
                    (rule.Worlds.Length > 0 && Array.IndexOf(rule.Worlds, world) < 0) ||
                    (rule.Tiles.Length > 0 && Array.IndexOf(rule.Tiles, tile) < 0))
                    continue;

                return rule.Clips.Length == 1 ? rule.Clips[0] : rule.Clips[MuGame.Random.Next(rule.Clips.Length)];
            }
            return null;
        }

        private static int[] Filter(JsonElement rule, string property) =>
            rule.TryGetProperty(property, out var ids)
                ? ids.EnumerateArray().Select(id => id.GetInt32()).ToArray()
                : Array.Empty<int>();

        private static Dictionary<string, Rule[]> Load()
        {
            var result = new Dictionary<string, Rule[]>();
            try
            {
                string dir = Path.Combine(Constants.DataPath, "Audio");
                string events = Utils.GetActualPath(Path.Combine(dir, "SoundEvents.json"));
                string files = Utils.GetActualPath(Path.Combine(dir, "SoundFiles.json"));
                if (!File.Exists(events) || !File.Exists(files))
                    return result;

                using var catalog = JsonDocument.Parse(File.ReadAllText(files));
                using var definitions = JsonDocument.Parse(File.ReadAllText(events));
                var paths = new Dictionary<string, string>();
                foreach (var sound in catalog.RootElement.GetProperty("sounds").EnumerateArray())
                {
                    string path = sound.GetProperty("file").GetString()?.Replace('\\', '/');
                    if (path != null && path.StartsWith("Data/Sound/", StringComparison.OrdinalIgnoreCase) &&
                        !path.Contains("..") && !path.Contains(':'))
                        paths[sound.GetProperty("id").GetString()] = path[5..];
                }

                foreach (var entry in definitions.RootElement.GetProperty("events").EnumerateArray())
                {
                    string name = entry.GetProperty("event").GetString();
                    if (name != "heroFootstep" && name != "playerAttackSwing")
                        continue;

                    var rules = new List<Rule>();
                    foreach (var rule in entry.GetProperty("rules").EnumerateArray())
                    {
                        var clips = rule.GetProperty("plays").EnumerateArray()
                            .Select(id => id.GetString()).Where(paths.ContainsKey).Select(id => paths[id]).ToArray();
                        if (clips.Length > 0)
                            rules.Add(new Rule(Filter(rule, "worlds"), Filter(rule, "tiles"),
                                rule.TryGetProperty("safeZone", out var safe) ? safe.GetBoolean() : null,
                                rule.TryGetProperty("holds", out var weapon) ? weapon.GetString() : null, clips));
                    }
                    result[name] = rules.ToArray();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                ArgumentException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                MuGame.AppLoggerFactory?.CreateLogger("PlayerSoundEvents")?.LogWarning(ex,
                    "Invalid player sound tables. Using built-in sound choices.");
                result.Clear();
            }
            return result;
        }
    }
}
