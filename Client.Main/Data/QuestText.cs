#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Client.Main.Core.Client;
using Client.Main.Core.Utilities;
using Client.Main.Core.Utilities.ItemTooltip;
using Microsoft.Extensions.Logging;

namespace Client.Main.Data;

/// <summary>Local F6 dialogue, keyed by the server's group and step (not the legacy quest index).</summary>
internal static class QuestText
{
    private sealed record Step(string Subject, string Summary, string Npc, string Player, string Accept, string Refuse);
    private static Dictionary<QuestLog.QuestId, Step> _steps = new();

    public static string Title(QuestLog.QuestId id) =>
        _steps.TryGetValue(id, out var step) && step.Subject.Length > 0 ? step.Subject : $"Quest {id.Group}/{id.Number}";

    public static string Dialogue(QuestLog.QuestId id, bool offer = false)
    {
        var lines = new List<string> { Title(id) };
        if (_steps.TryGetValue(id, out var step))
        {
            if (step.Npc.Length > 0) lines.Add(step.Npc);
            if (step.Player.Length > 0) lines.Add($"You: {step.Player}");
            if (step.Npc.Length == 0 && step.Summary.Length > 0) lines.Add(step.Summary);
            // OpenMU only supports answers 1 (accept) and 2 (refuse).
            if (offer && step.Accept.Length > 0 && step.Refuse.Length > 0)
            {
                lines.Add($"Accept: {step.Accept}");
                lines.Add($"Refuse: {step.Refuse}");
            }
        }
        if (offer) lines.Add("Accept this quest?");
        return string.Join("\n", lines);
    }

    public static void Load(string dataPath)
    {
        _steps = new();
        string local = Path.Combine(dataPath, "Local");
        string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "es" => "Spn", "pt" => "Por", _ => "Eng"
        };
        try
        {
            string progress = Utils.GetActualPath(Path.Combine(local, "QuestProgress.bmd"));
            if (!File.Exists(progress)) return;
            byte[] records = File.ReadAllBytes(progress);
            var words = new Dictionary<int, string>();
            foreach (string file in new[] { "QuestWords.bmd", "Eng/QuestWords_eng.bmd", $"{lang}/QuestWords_{lang.ToLowerInvariant()}.bmd" }.Distinct())
            {
                string path = Utils.GetActualPath(Path.Combine(local, file));
                if (!File.Exists(path)) continue;
                byte[] data = File.ReadAllBytes(path);
                for (int i = 0; i + 6 <= data.Length;)
                {
                    SourceBmd.BuxConvert(data, i, 6);
                    int key = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i));
                    int size = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 4));
                    i += 6;
                    if (size > 1024 || size > data.Length - i) break;
                    SourceBmd.BuxConvert(data, i, size);
                    string value = SourceBmd.Utf8Z(data, i, size).Replace(';', ' ').Trim();
                    if (value.Length > 0) words[key] = value;
                    i += size;
                }
            }

            // DWORD key, UI type, NPC, player, five answers, subject and summary.
            const int stride = 41;
            for (int i = 0; i + stride <= records.Length; i += stride)
            {
                SourceBmd.BuxConvert(records, i, stride);
                var id = new QuestLog.QuestId(BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(i + 2)),
                    BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(i)));
                string Word(int offset) => words.GetValueOrDefault(BinaryPrimitives.ReadInt32LittleEndian(records.AsSpan(i + offset)), "");
                _steps.TryAdd(id, new Step(Word(33), Word(37), Word(5), Word(9), Word(13), Word(17)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MuGame.AppLoggerFactory?.CreateLogger("QuestText").LogWarning(ex, "Unable to load optional F6 quest dialogue.");
        }
    }
}
