using Client.Main.Controls.UI.Loading;
using Client.Main.Controllers;
using Client.Main.Controls.UI;
using Client.Main.Core.Utilities;
using Client.Main.Data;
using Client.Main.Helpers;
using Client.Main.Models;
using Client.Main.Worlds;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Client.Main.Scenes
{
    public class LoadScene : BaseScene
    {
        #region Constants & Configuration

        // Download tuning - balanced for all platforms
        private const int ChunkSize = 2 * 1024 * 1024;            // 2 MB per chunk (safer for mobile)
        private const int BufferSize = 128 * 1024;                 // 128 KB read buffer
        private const int MaxRetryAttempts = 5;
        private const int RetryDelayMs = 1000;

        // A chunk that receives nothing for this long is abandoned and retried.
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan StallCheckInterval = TimeSpan.FromSeconds(5);
        private const int StallAbandonGraceMs = 2000;

        private static readonly TimeSpan HttpTimeout = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan SpeedUpdateInterval = TimeSpan.FromMilliseconds(300);

        // Parallel chunks based on platform
        private static int MaxParallelChunks => IsAndroid ? 4 : 6;

        // UI Layout
        private const int ProgressBarHeight = 24;
        private const int ProgressBarMargin = 60;
        private const int ProgressBarBottomOffset = 80;

        #endregion

        #region Platform Detection

        private static bool IsAndroid => OperatingSystem.IsAndroid();

        #endregion

        #region Fields

        // Separate clients for metadata vs download (no decompression for downloads!)
        private static readonly Lazy<HttpClient> MetadataClient = new(CreateMetadataClient, LazyThreadSafetyMode.ExecutionAndPublication);
        private static readonly Lazy<HttpClient> DownloadClient = new(CreateDownloadClient, LazyThreadSafetyMode.ExecutionAndPublication);

        private Texture2D _backgroundTexture;
        private Texture2D _pixelTexture;
        private BasicEffect _basicEffect;
        private LoadingScreenView _loadingView;

        private readonly object _progressLock = new();
        private DownloadProgress _currentProgress = new();

        private CancellationTokenSource _loadingCts;
        private bool _isDisposed;
        private volatile bool _canRetry;

        private readonly string _dataPathUrl = Constants.DataPathUrl;

        // Speed calculation with sliding window
        private readonly ConcurrentQueue<(long Ticks, long Bytes)> _speedSamples = new();
        private const int MaxSpeedSamples = 12;

        #endregion

        #region Progress Data

        private sealed class DownloadProgress
        {
            public string StatusText { get; set; } = "Initializing...";
            public float Progress { get; set; }
            public long DownloadedBytes { get; set; }
            public long TotalBytes { get; set; }
            public double SpeedBytesPerSecond { get; set; }
            public TimeSpan? EstimatedTimeRemaining { get; set; }
            public bool IsDownloading { get; set; }
        }

        #endregion

        #region HttpClient Configuration

        /// <summary>
        /// Client for HEAD requests and metadata - can use compression
        /// </summary>
        private static HttpClient CreateMetadataClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.None, // We want raw size
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5
            };

#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
#endif

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MuClient", "1.0"));
            return client;
        }

        /// <summary>
        /// Client for actual file downloads - NO decompression to get accurate byte counts
        /// </summary>
        private static HttpClient CreateDownloadClient()
        {
            var handler = new HttpClientHandler
            {
                // CRITICAL: No automatic decompression for downloads!
                // This ensures Content-Length matches actual bytes we read
                AutomaticDecompression = DecompressionMethods.None,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                MaxConnectionsPerServer = MaxParallelChunks + 2
            };

#if DEBUG
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
#endif

            var client = new HttpClient(handler)
            {
                Timeout = HttpTimeout
            };

            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MuClient", "1.0"));
            client.DefaultRequestHeaders.Connection.Add("keep-alive");

            // Don't ask for compressed content - we want raw bytes
            // (If server sends compressed anyway, Content-Length will match)

            return client;
        }

        #endregion

        #region Lifecycle

        public LoadScene()
        {
            _loadingCts = new CancellationTokenSource();
        }

        public override async Task Load()
        {
            await base.Load();

            try
            {
                _backgroundTexture = MuGame.Instance.Content.Load<Texture2D>("Background");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LoadScene] Background load failed: {ex.Message}");
            }

            _pixelTexture = new Texture2D(GraphicsDevice, 1, 1);
            _pixelTexture.SetData(new[] { Color.White });

            InitializeGraphics();
            _loadingView = new LoadingScreenView
            {
                ShowStats = true,
                FallbackTexture = _backgroundTexture,
                Subtitle = "Preparing",
                Title = "Game Data"
            };
            // Decode the loading kit now so later loading screens (character select, entering the world) have it.
            _ = LoadingScreenView.PreloadAsync();
            Controls.Add(_loadingView);
            await InitializeWorld();
        }

        private void InitializeGraphics()
        {
            _basicEffect = new BasicEffect(GraphicsDevice)
            {
                VertexColorEnabled = true,
                TextureEnabled = false,
                Projection = Matrix.CreateOrthographicOffCenter(
                    0, UiScaler.VirtualSize.X,
                    UiScaler.VirtualSize.Y, 0, 0, 1),
                View = Matrix.Identity,
                World = Matrix.Identity
            };
        }

        private async Task InitializeWorld()
        {
            var loadWorld = new LoadWorld();
            Controls.Add(loadWorld);
            await loadWorld.Initialize();
            World = loadWorld;
        }

        public override void AfterLoad()
        {
            base.AfterLoad();
            _ = PerformInitialLoadAndTransitionAsync();
        }

        #endregion

        #region Core Loading Logic

        private async Task PerformInitialLoadAndTransitionAsync()
        {
            var ct = _loadingCts.Token;

            try
            {
                string extractPath = Constants.DataPath;
                string localZip = Path.Combine(extractPath, "Data.zip");
                string pendingInstall = Path.Combine(extractPath, ".mu-installing");

                EnsureDirectoryExists(extractPath);

                // Manual installations have no marker. An interrupted extraction must
                // finish even when its first few entries already include the login files.
                bool resume = File.Exists(pendingInstall);
                bool install = resume || !CheckAssetsExist(extractPath);
                if (!install)
                {
                    UpdateProgress(p =>
                    {
                        p.StatusText = "Assets found – skipping download.";
                        p.Progress = 1f;
                    });
                    await Task.Delay(500, ct);
                }
                else
                {
                    if (!resume || !File.Exists(localZip))
                    {
                        await DownloadAssetsAsync(localZip + ".part", ct);
                        ct.ThrowIfCancellationRequested();
                        File.Move(localZip + ".part", localZip, overwrite: true);
                        File.WriteAllText(pendingInstall, string.Empty);
                    }

                    UpdateProgress(p =>
                    {
                        p.StatusText = "Extracting...";
                        p.IsDownloading = false;
                        p.Progress = 0f;
                    });

                    try
                    {
                        await ExtractZipWithProgressAsync(localZip, extractPath, ct);
                        if (!CheckAssetsExist(extractPath))
                            throw new InvalidDataException("Required login data is missing from the archive.");
                    }
                    catch (InvalidDataException)
                    {
                        // Redownload invalid archives. Ordinary I/O failures leave the ZIP for retry.
                        SafeDeleteFile(localZip);
                        throw;
                    }
                }

                ct.ThrowIfCancellationRequested();
                await GateDataManager.Instance.LoadData();
                QuestText.Load(Constants.DataPath);
                await SkillDatabase.Initialize();
                ct.ThrowIfCancellationRequested();
                if (install)
                {
                    File.Delete(pendingInstall);
                    SafeDeleteFile(localZip);
                }

                await TransitionToNextSceneAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Debug.WriteLine("[LoadScene] Loading cancelled.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LoadScene] Critical error: {ex}");
                UpdateProgress(p =>
                {
                    p.StatusText = $"Tap or press Enter to retry. Error: {ex.Message}";
                    p.IsDownloading = false;
                    p.Progress = 0f;
                });
                _canRetry = true;
            }
        }

        private async Task DownloadAssetsAsync(string localZip, CancellationToken ct)
        {
            string[] urls = {
            //    _dataPathUrl,
                Constants.DefaultDataPathUrl
            };
            Exception lastError = null;

            foreach (var url in urls.Where(u => !string.IsNullOrEmpty(u)))
            {
                try
                {
                    UpdateProgress(p =>
                    {
                        p.StatusText = "Connecting...";
                        p.IsDownloading = true;
                        p.Progress = 0;
                    });

                    // Clear speed samples for fresh calculation
                    while (_speedSamples.TryDequeue(out _)) { }

                    await DownloadFileAsync(url, localZip, ct);

                    // Verify download completed correctly
                    if (!File.Exists(localZip))
                        throw new IOException("Download failed - file not created");

                    var fileInfo = new FileInfo(localZip);
                    if (fileInfo.Length == 0)
                        throw new IOException("Download failed - file is empty");

                    lastError = null;
                    break;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    lastError = ex;
                    Debug.WriteLine($"[LoadScene] Download failed from {url}: {ex.Message}");
                    SafeDeleteFile(localZip);
                    UpdateProgress(p => p.StatusText = "Trying alternative source...");
                    await Task.Delay(RetryDelayMs, ct);
                }
            }

            if (lastError != null)
                throw new InvalidOperationException("Failed to download from all sources.", lastError);
        }

        private async Task TransitionToNextSceneAsync(CancellationToken ct)
        {
            Type nextSceneType;

            if (OperatingSystem.IsAndroid())
                nextSceneType = typeof(ServerConfigScene);
            else
                nextSceneType = Constants.ENTRY_SCENE == typeof(LoadScene)
                    ? typeof(LoginScene)
                    : Constants.ENTRY_SCENE;

            UpdateProgress(p =>
            {
                p.StatusText = $"Loading {nextSceneType.Name}...";
                p.Progress = 0f;
                p.IsDownloading = false;
            });

            var nextScene = (BaseScene)Activator.CreateInstance(nextSceneType)!;
            try
            {
                await nextScene.InitializeWithProgressReporting((text, prog) =>
                    UpdateProgress(p => { p.StatusText = text; p.Progress = prog; }));

                UpdateProgress(p => { p.StatusText = "Starting..."; p.Progress = 1f; });
                await Task.Delay(200, ct);
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                MuGame.ScheduleOnMainThread(nextScene.Dispose);
                throw;
            }
            MuGame.Instance.ChangeScene(nextScene);
        }

        #endregion

        #region Download Implementation

        private async Task DownloadFileAsync(string url, string destination, CancellationToken ct)
        {
            // Step 1: Get file info
            var (totalSize, supportsRanges) = await GetFileInfoAsync(url, ct);
            ct.ThrowIfCancellationRequested();

            Debug.WriteLine($"[LoadScene] File size: {totalSize}, Ranges: {supportsRanges}");

            // Step 2: Choose download strategy
            if (supportsRanges && totalSize > ChunkSize * 2)
            {
                try
                {
                    await DownloadParallelAsync(url, destination, totalSize, ct);
                    return;
                }
                catch (InvalidRangeResponseException)
                {
                    ct.ThrowIfCancellationRequested();
                    Debug.WriteLine("[LoadScene] Server ignored or changed the requested range. Restarting with one GET.");
                    while (_speedSamples.TryDequeue(out _)) { }
                    totalSize = -1; // The HEAD response may describe an older version.
                }
            }

            // Own the file outside the HTTP attempt so an abandoned read cannot reopen
            // or truncate the next attempt's destination when the connection recovers.
            await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write,
                FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await DownloadWithStallGuardAsync(
                (activity, token) => DownloadSequentialAsync(url, file, totalSize, activity, token), ct);
        }

        private async Task<(long Size, bool SupportsRanges)> GetFileInfoAsync(string url, CancellationToken ct)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var response = await MetadataClient.Value.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();

                long size = response.Content.Headers.ContentLength ?? -1;
                bool ranges = response.Headers.AcceptRanges.Contains("bytes");

                return (size, ranges);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LoadScene] HEAD request failed: {ex.Message}");
                return (-1, false);
            }
        }

        #endregion

        #region Sequential Download

        private async Task DownloadSequentialAsync(string url, FileStream dest, long expectedSize, Action activity, CancellationToken ct)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                using var response = await DownloadClient.Value.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                ct.ThrowIfCancellationRequested();
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new IOException($"Expected a full download, received {response.StatusCode}.");

                // Use actual Content-Length from response (more reliable)
                long totalBytes = response.Content.Headers.ContentLength ?? expectedSize;
                if (totalBytes <= 0) totalBytes = expectedSize;

                UpdateProgress(p =>
                {
                    p.TotalBytes = totalBytes;
                    p.DownloadedBytes = 0;
                    p.StatusText = "Downloading...";
                });

                var lastUpdate = Stopwatch.StartNew();
                long downloadedBytes = 0;

                await using var source = await response.Content.ReadAsStreamAsync(ct);

                int bytesRead;
                while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, BufferSize), ct)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    await dest.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    ct.ThrowIfCancellationRequested();
                    activity();
                    downloadedBytes += bytesRead;

                    if (lastUpdate.Elapsed >= SpeedUpdateInterval)
                    {
                        lastUpdate.Restart();
                        ReportProgress(downloadedBytes, totalBytes);
                    }
                }

                if (totalBytes > 0 && downloadedBytes != totalBytes)
                    throw new IOException($"Download size mismatch: expected {totalBytes}, got {downloadedBytes}");

                await dest.FlushAsync(ct);
                ct.ThrowIfCancellationRequested();
                ReportProgress(downloadedBytes, downloadedBytes); // Use actual size for 100%

                UpdateProgress(p => p.StatusText = "Download complete!");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        #endregion

        #region Parallel Chunked Download

        private async Task DownloadParallelAsync(string url, string destination, long totalSize, CancellationToken ct)
        {
            UpdateProgress(p =>
            {
                p.TotalBytes = totalSize;
                p.DownloadedBytes = 0;
                p.StatusText = "Downloading...";
            });

            // All attempts use this one handle. An abandoned HTTP read can never reopen the
            // destination after a fallback has started writing a new file.
            await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write,
                FileShare.None, BufferSize, FileOptions.Asynchronous);
            file.SetLength(totalSize);
            var handle = file.SafeFileHandle;

            // Calculate chunks
            var chunks = new List<ChunkInfo>();
            long position = 0;
            int index = 0;

            while (position < totalSize)
            {
                long end = Math.Min(position + ChunkSize - 1, totalSize - 1);
                chunks.Add(new ChunkInfo
                {
                    Index = index++,
                    Start = position,
                    End = end,
                    TotalSize = totalSize,
                    Size = end - position + 1
                });
                position = end + 1;
            }

            // Track progress per chunk
            var chunkDownloaded = new long[chunks.Count];
            var lastUpdateTime = Stopwatch.StartNew();

            // Semaphore to limit parallelism
            using var semaphore = new SemaphoreSlim(MaxParallelChunks);
            using var ranges = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var rangeToken = ranges.Token;

            var tasks = chunks.Select(async chunk =>
            {
                await semaphore.WaitAsync(rangeToken);
                try
                {
                    await DownloadChunkWithRetryAsync(url, handle, chunk, bytes =>
                    {
                        // Track this chunk's progress (not cumulative, just this chunk)
                        Interlocked.Exchange(ref chunkDownloaded[chunk.Index], bytes);

                        if (lastUpdateTime.Elapsed >= SpeedUpdateInterval)
                        {
                            lock (_progressLock)
                            {
                                if (lastUpdateTime.Elapsed >= SpeedUpdateInterval)
                                {
                                    lastUpdateTime.Restart();
                                    long total = chunkDownloaded.Sum();
                                    ReportProgress(total, totalSize);
                                }
                            }
                        }
                    }, rangeToken);
                }
                catch (InvalidRangeResponseException)
                {
                    ranges.Cancel();
                    throw;
                }
                finally
                {
                    semaphore.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks);

            // Final progress
            ReportProgress(totalSize, totalSize);
            UpdateProgress(p => p.StatusText = "Download complete!");

            // Verify file size
            var actualSize = file.Length;
            if (actualSize != totalSize)
            {
                throw new IOException($"Download size mismatch: expected {totalSize}, got {actualSize}");
            }
        }

        private sealed class ChunkInfo
        {
            public int Index { get; set; }
            public long Start { get; set; }
            public long End { get; set; }
            public long TotalSize { get; set; }
            public long Size { get; set; }
        }

        private sealed class InvalidRangeResponseException : IOException { }

        private async Task DownloadChunkWithRetryAsync(
            string url, SafeFileHandle destination, ChunkInfo chunk,
            Action<long> onProgress, CancellationToken ct)
        {
            Exception lastError = null;

            for (int attempt = 1; attempt <= MaxRetryAttempts; attempt++)
            {
                try
                {
                    await DownloadWithStallGuardAsync((activity, token) =>
                        DownloadChunkAsync(url, destination, chunk, bytes =>
                        {
                            activity();
                            onProgress?.Invoke(bytes);
                        }, token), ct);
                    return;
                }
                catch (InvalidRangeResponseException) { throw; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    lastError = ex;
                    Debug.WriteLine($"[LoadScene] Chunk {chunk.Index} attempt {attempt} failed: {ex.Message}");

                    // Reset progress for this chunk on retry
                    onProgress?.Invoke(0);

                    if (attempt < MaxRetryAttempts)
                        await Task.Delay(RetryDelayMs * attempt, ct);
                }
            }

            throw new IOException($"Chunk {chunk.Index} failed after {MaxRetryAttempts} attempts", lastError);
        }

        /// <summary>
        /// Abandons a range or full download when no byte arrives for <see cref="StallTimeout"/>.
        /// The Android HTTP handler neither times out nor cancels a read on a dead connection, so a
        /// stalled chunk would otherwise keep the whole download waiting forever.
        /// </summary>
        private static async Task DownloadWithStallGuardAsync(
            Func<Action, CancellationToken, Task> download, CancellationToken ct)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var attemptToken = attemptCts.Token;
            long lastActivity = Stopwatch.GetTimestamp();

            void Activity() => Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
            Task attempt = Task.Run(() => download(Activity, attemptToken), ct);

            while (true)
            {
                Task finished = await Task.WhenAny(attempt, Task.Delay(StallCheckInterval, ct));
                if (finished == attempt)
                    break;

                if (!ct.IsCancellationRequested && Stopwatch.GetElapsedTime(Interlocked.Read(ref lastActivity)) < StallTimeout)
                    continue;

                // The attempt may be blocked in a read that ignores cancellation: leave it behind (it
                // releases its own buffer and handles once the connection finally drops) and retry.
                attemptCts.Cancel();
                await Task.WhenAny(attempt, Task.Delay(StallAbandonGraceMs, CancellationToken.None));
                _ = attempt.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException($"No data received for {StallTimeout.TotalSeconds:F0} s");
            }

            await attempt;
        }

        private async Task DownloadChunkAsync(
            string url, SafeFileHandle destination, ChunkInfo chunk,
            Action<long> onProgress, CancellationToken ct)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new RangeHeaderValue(chunk.Start, chunk.End);

                using var response = await DownloadClient.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    throw new InvalidRangeResponseException();
                response.EnsureSuccessStatusCode();
                var range = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent ||
                    range == null || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                    range.From != chunk.Start || range.To != chunk.End ||
                    (range.Length.HasValue && range.Length != chunk.TotalSize) ||
                    (response.Content.Headers.ContentLength is long length && length != chunk.Size))
                    throw new InvalidRangeResponseException();

                await using var source = await response.Content.ReadAsStreamAsync(ct);

                long bytesWritten = 0;
                long maxBytes = chunk.Size; // Don't read more than chunk size!
                int bytesRead;

                while (bytesWritten < maxBytes &&
                       (bytesRead = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(BufferSize, maxBytes - bytesWritten)), ct)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    await RandomAccess.WriteAsync(destination, buffer.AsMemory(0, bytesRead), chunk.Start + bytesWritten, ct);
                    ct.ThrowIfCancellationRequested();
                    bytesWritten += bytesRead;
                    onProgress?.Invoke(bytesWritten);
                }

                // Verify we got the expected amount
                if (bytesWritten != chunk.Size)
                {
                    throw new IOException($"Chunk size mismatch: expected {chunk.Size}, got {bytesWritten}");
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        #endregion

        #region Progress Tracking

        private void ReportProgress(long downloaded, long total)
        {
            // Clamp to prevent > 100%
            if (total > 0)
                downloaded = Math.Min(downloaded, total);

            // Add sample for speed calculation
            long now = Stopwatch.GetTimestamp();
            _speedSamples.Enqueue((now, downloaded));

            while (_speedSamples.Count > MaxSpeedSamples)
                _speedSamples.TryDequeue(out _);

            // Calculate speed
            double speed = 0;
            var samples = _speedSamples.ToArray();

            if (samples.Length >= 2)
            {
                var oldest = samples[0];
                var newest = samples[^1];
                double seconds = (newest.Ticks - oldest.Ticks) / (double)Stopwatch.Frequency;

                if (seconds > 0.1)
                    speed = (newest.Bytes - oldest.Bytes) / seconds;
            }

            // Calculate ETA
            TimeSpan? eta = null;
            if (speed > 100 && total > 0 && downloaded < total)
            {
                double remaining = total - downloaded;
                double seconds = remaining / speed;
                if (seconds is > 0 and < 86400)
                    eta = TimeSpan.FromSeconds(seconds);
            }

            UpdateProgress(p =>
            {
                p.DownloadedBytes = downloaded;
                p.TotalBytes = total;
                p.Progress = total > 0 ? Math.Min(1f, (float)downloaded / total) : 0;
                p.SpeedBytesPerSecond = speed;
                p.EstimatedTimeRemaining = eta;
                p.IsDownloading = true;
            });
        }

        private void UpdateProgress(Action<DownloadProgress> update)
        {
            lock (_progressLock)
            {
                update(_currentProgress);
            }
        }

        private DownloadProgress GetProgress()
        {
            lock (_progressLock)
            {
                return new DownloadProgress
                {
                    StatusText = _currentProgress.StatusText,
                    Progress = _currentProgress.Progress,
                    DownloadedBytes = _currentProgress.DownloadedBytes,
                    TotalBytes = _currentProgress.TotalBytes,
                    SpeedBytesPerSecond = _currentProgress.SpeedBytesPerSecond,
                    EstimatedTimeRemaining = _currentProgress.EstimatedTimeRemaining,
                    IsDownloading = _currentProgress.IsDownloading
                };
            }
        }

        #endregion

        #region Extraction

        private async Task ExtractZipWithProgressAsync(string zipPath, string outputDirectory, CancellationToken ct)
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(zipPath);
                var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToArray();

                if (entries.Length == 0)
                    throw new InvalidDataException("ZIP archive is empty.");

                int processed = 0;
                var stopwatch = Stopwatch.StartNew();
                string outputFullPath = Path.GetFullPath(outputDirectory);
                if (!Path.EndsInDirectorySeparator(outputFullPath))
                    outputFullPath += Path.DirectorySeparatorChar;

                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();

                    string relativePath = NormalizeEntryPath(entry.FullName);
                    string fullPath = Path.GetFullPath(Path.Combine(outputFullPath, relativePath));

                    // A sibling named DataBackup must not pass the Data/ boundary.
                    if (Path.IsPathRooted(relativePath) || !fullPath.StartsWith(outputFullPath, StringComparison.Ordinal))
                        throw new InvalidDataException($"Invalid archive entry: {entry.FullName}");

                    string dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    entry.ExtractToFile(fullPath, overwrite: true);

                    processed++;

                    if (stopwatch.ElapsedMilliseconds >= 100)
                    {
                        stopwatch.Restart();
                        float progress = (float)processed / entries.Length;
                        UpdateProgress(p =>
                        {
                            p.Progress = progress;
                            p.StatusText = $"Extracting: {entry.Name}";
                        });
                    }
                }

                UpdateProgress(p =>
                {
                    p.Progress = 1f;
                    p.StatusText = "Extraction complete!";
                });
            }, ct);
        }

        private static string NormalizeEntryPath(string entryFullName)
        {
            string normalized = entryFullName.Replace('\\', '/');

            // Remove common root prefixes
            foreach (var prefix in new[] { "Data/", "data/" })
            {
                if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    normalized = normalized[prefix.Length..];
                    break;
                }
            }

            return normalized.Replace('/', Path.DirectorySeparatorChar);
        }

        #endregion

        #region Helpers

        private static void EnsureDirectoryExists(string path)
        {
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);
        }

        private static bool CheckAssetsExist(string dataPath)
        {
            static bool HasTerrainFile(string path, int minimumBytes)
            {
                var file = new FileInfo(Utils.GetActualPath(path));
                return file.Exists && file.Length >= minimumBytes;
            }

            var gates = new FileInfo(GateDataManager.GetGatesPath(dataPath));
            int recordSize = Marshal.SizeOf<Client.Data.BMD.BMDGate>();
            string loginWorld = Path.Combine(dataPath, "World95");
            // Lower bounds from ATTReader, TerrainMapping and OZBReader. Extended
            // attributes, alternative headers and RGB height maps can be larger.
            const int tiles = Constants.TERRAIN_SIZE * Constants.TERRAIN_SIZE;
            return gates.Exists && gates.Length >= recordSize && gates.Length % recordSize == 0
                && HasTerrainFile(Path.Combine(loginWorld, "EncTerrain95.att"), 4 + tiles)
                && HasTerrainFile(Path.Combine(loginWorld, "EncTerrain95.map"), 2 + 3 * tiles)
                && HasTerrainFile(Path.Combine(loginWorld, "TerrainHeight.OZB"), 4 + 1080 + tiles);
        }

        private static void SafeDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Debug.WriteLine($"[Delete] {ex.Message}"); }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "?";
            string[] units = { "B", "KB", "MB", "GB" };
            int i = 0;
            double size = bytes;
            while (size >= 1024 && i < units.Length - 1) { size /= 1024; i++; }
            return $"{size:F1} {units[i]}";
        }

        private static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0) return "-- MB/s";
            if (bytesPerSecond >= 1024 * 1024)
                return $"{bytesPerSecond / (1024 * 1024):F1} MB/s";
            if (bytesPerSecond >= 1024)
                return $"{bytesPerSecond / 1024:F0} KB/s";
            return $"{bytesPerSecond:F0} B/s";
        }

        private static string FormatEta(TimeSpan? eta)
        {
            if (!eta.HasValue) return "--:--";
            var ts = eta.Value;
            if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}";
            return $"{ts.Minutes}:{ts.Seconds:D2}";
        }

        #endregion

        #region Update & Draw

        public override void Update(GameTime gameTime)
        {
            if (Status == GameControlStatus.NonInitialized)
                _ = Initialize();

            if (Status != GameControlStatus.Ready || !Visible) return;

            base.Update(gameTime);

            var game = MuGame.Instance;
            if (_canRetry && !_isDisposed &&
                ((game.UiMouseState.LeftButton == ButtonState.Pressed && game.PrevUiMouseState.LeftButton == ButtonState.Released)
                 || (game.Keyboard.IsKeyDown(Keys.Enter) && game.PrevKeyboard.IsKeyUp(Keys.Enter))))
            {
                _canRetry = false;
                lock (_progressLock)
                    _currentProgress = new DownloadProgress();
                _ = PerformInitialLoadAndTransitionAsync();
            }
        }

        public override void Draw(GameTime gameTime)
        {
            if (Status != GameControlStatus.Ready || !Visible)
                return;

            GraphicsDevice.Clear(new Color(12, 12, 20));
            var progress = GetProgress();
            _loadingView.Progress = progress.Progress;
            _loadingView.StatusText = progress.StatusText;
            _loadingView.SizeText = $"{FormatBytes(progress.DownloadedBytes)} / {FormatBytes(progress.TotalBytes)}";
            _loadingView.SpeedText = FormatSpeed(progress.SpeedBytesPerSecond);
            _loadingView.EtaText = FormatEta(progress.EstimatedTimeRemaining);
            _loadingView.Visible = true;
            DrawLoadingView(_loadingView, gameTime);
        }


        #endregion

        #region Disposal

        public override void Dispose()
        {
            if (_isDisposed) return;
            _loadingCts?.Cancel();
            _loadingCts?.Dispose();
            _basicEffect?.Dispose();
            _pixelTexture?.Dispose();
            _isDisposed = true;
            base.Dispose();
        }

        #endregion
    }
}
