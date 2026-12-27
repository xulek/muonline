using System.Text;
using Client.Telemetry;
using MuDiagnostics.Web.Services;

// Exercise the in-memory services without opening a pipe or starting a web host.
static void Check(bool success, string reason)
{
    if (!success) throw new InvalidOperationException(reason);
}

var start = DateTimeOffset.UtcNow.AddSeconds(-5);
var store = new TelemetryStore(new DiagnosticsServerOptions());
var analysis = new TelemetryAnalysisService();
var first = store.SetConnected(new() { SessionId = "A" });
var old = store.SetConnected(new() { SessionId = "B" });
var active = store.SetConnected(new() { SessionId = "B" });
var range = TimeSpan.FromMinutes(1);
for (int i = 0; i < 12; i++)
{
    foreach (var connection in new[] { first, active })
    {
        bool isActive = connection == active;
        var sample = new TelemetryEnvelope
        {
            Kind = TelemetryMessageKind.Snapshot,
            SessionId = connection.SessionId,
            TimestampUtc = start.AddMilliseconds(i * 100 + (isActive ? 50 : 0)),
            Snapshot = new()
            {
                Session = new() { Scene = isActive ? "GameScene" : "Loading, \"first\"\nscene" },
                Frame = new()
                {
                    FrameIndex = 2 * i + 2, FrameIntervalFrameIndex = 2 * i + 1,
                    IsActive = true, CpuFrameMs = isActive ? 5 : 12, P95Ms = 45,
                    FrameIntervalMs = 40, FrameIntervalCpuMs = isActive && i == 7 ? 27 : 5
                },
                World = new(), Rendering = new(), Animation = new(), Passes = new(),
                UpdatePasses = new(), SlowFrame = new(), Runtime = new(), Assets = new()
            }
        };
        Check(store.Add(connection, sample), "Both clients can send samples");
    }
}

var latest = store.GetStatus().Latest!;
Check(!store.Add(old, latest) && store.GetHistory(range).Count == 24,
    "A draining pipe cannot append samples after a reconnect with the same session ID");
Check(store.GetHistory(range, activeSessionOnly: true).Count == 12 && latest.SessionId == "B",
    "The live report follows the selected client");

using var csv = new MemoryStream(Encoding.UTF8.GetBytes(store.ExportCsv(range)));
var report = await analysis.AnalyzeCsvAsync(csv, "alternating.csv", CancellationToken.None);
Check(report.Segments.Count == 2 && report.PrimarySegment?.SessionId == "B" &&
      report.Segments[0].CpuFrameMedianMs == 12 && report.SampleCount == 24,
    "Escaped quotes and line breaks must not split a CSV row or mix independent clients");
Check(report.DataQuality.SceneTransitionCount == 0 && report.DataQuality.MedianSampleIntervalMs == 100,
    "Interleaved clients do not double the sample rate or introduce scene transitions");
Check(report.Spikes.Count == 1 && report.Spikes[0] is
      { FrameIndex: 15, CpuFrameMs: 27, UpdateMs: null, DrawMs: null, Category: "cpu-frame" },
    "The preceding CPU spike is visible even under normal pacing, without borrowing the next frame's passes");

var alerts = new TelemetryAlertEngine();
Check(alerts.Evaluate(latest).Any(x => x.Event?.Severity == TelemetrySeverity.Error) &&
      !alerts.Evaluate(latest).Any(x => x.Event?.Category == "frame"),
    "A suppressed critical frame alert cannot trigger a duplicate warning");
store.SetDisconnected(active);
Check(store.GetStatus().ActiveSessionId == "A" && store.GetStatus().Latest?.SessionId == "A",
    "Closing the new pipe falls back to the remaining client, never to the replaced connection");
store.SetDisconnected(old);
store.Reset();
Check(store.GetStatus().Latest == null && store.GetHistory(range).Count == 0,
    "Reset clears both the retained history and the active snapshot");
