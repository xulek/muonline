# PowerShell scripts

## Publishing

- `publish/android-performance.ps1` - Android ARM64 performance packages.
- `publish/windows-ci.ps1` - Windows backend builds used by CI.
- `publish/windows-performance.ps1` - validated DirectX performance release.

Run scripts from the repository root, for example:

```powershell
./scripts/publish/windows-performance.ps1
```

## Render performance benchmark

Run the offline DX11 suite with PowerShell 7 and a Release build of MuWinDX. Pass an extracted PresentMon 2.x console executable. The suite alternates five A/B pairs and measures idle, a repeatable walk, and combat with 12 spiders. Both variants use Low at full render resolution with VSync, MSAA, FXAA, bloom, SSAO and dynamic lights disabled.

```powershell
./scripts/measure-render-performance.ps1 -GameExe 'C:\MU\MuMono.exe' -DataDirectory 'C:\MU\Data' -PresentMonExe 'C:\Tools\PresentMon.exe'
```

Use `-GameOnly` to count completed client presentations when ETW capture is unavailable. The output identifies the FPS source. The CSV records CPU and GPU time from PresentMon when available. Results are saved in `artifacts/` by default. `comparison.csv` reports the median of the runs, with overall FPS calculated from all three scenes' frame counts and durations.

Use a build with `-p:PerformanceRelease=false` and add `-Profile -Pairs 1` for pass timings, draw calls, instancing, CPU skinning requests and per-logical-processor samples. Add `-Wpr` in an elevated session to also save a CPU/GPU ETL trace for WPA. `game.csv` timestamps use QPC and `game.json` identifies the game thread. A GameOnly profile also samples the client's GPU engines through Windows performance counters when available.

Both workloads reject `-Profile` for a performance Release build. The script checks CPU, update, draw and terrain timings in profiles. Empty timing fields mean the measurement was unavailable or disabled. Music and sound effects are disabled during the benchmark.

`results.csv` records `PerformanceRelease` and `DebugBuild`. The script rejects a comparison when the reported flags differ. Older standard suites can omit both flags. In that case the script prints a warning and leaves the fields empty. The crowd workload requires both flags.

Add `-CompareStaticTransparentUploadCache` to toggle only the instance buffer cache with GPU models enabled in both runs. Profiles include transparent upload and reuse counts per frame, CPU time spent preparing the instance buffers, and screenshots after each measured scene.

### Compare two client revisions

Keep the baseline and candidate Release builds in separate folders, each with its own compiled content. Use the same adapter, resolution, data and local settings. Supply the older executable through `-BaselineGameExe`. The script alternates run order, records both client assembly hashes and reports median FPS per scenario.

```powershell
$pair = @{
    BaselineGameExe = 'C:\MU\before\MuMono.exe'
    GameExe = 'C:\MU\after\MuMono.exe'
    DataDirectory = 'C:\Games\MU_Red_1_20_61_Full\Data'
    GameOnly = $true
}
./scripts/measure-render-performance.ps1 @pair
./scripts/measure-render-performance.ps1 @pair -CrowdPreset Medium
./scripts/measure-render-performance.ps1 @pair -CrowdPreset High
```

The first command runs Low at full resolution with GPU models on both clients. For p95 and p99 presentation intervals, omit `GameOnly` and supply `-PresentMonExe` for that run. `-CrowdPreset` uses the client draw counter and compares idle against a scene with 48 additional players wearing mixed equipment and wings. Compare each scenario only against its counterpart on the other revision. Keep MSAA fixed between builds.

For `-CrowdPreset`, both coordinates in `-Position` must be between 6 and 249 inclusive. Both client builds must report `minReadyPlayers` and `minVisiblePlayers`. These count the expected remote player IDs on each measured frame and record the minimum for the run. All 48 players must be ready and at least one of them must be visible in the world's culling snapshot throughout the crowd measurement. Render failures invalidate both the idle and crowd measurements. `visibleObjects` remains the average for all objects.

## GPU model rendering in Low

On hardware DX11 with HiDef, enable this option in `appsettings.local.json` to try the faster model path. It can change how some models are lit.

```json
{
  "MuOnlineSettings": {
    "Graphics": {
      "QualityPreset": "Low",
      "EnableLowGpuModels": true
    }
  }
}
```
