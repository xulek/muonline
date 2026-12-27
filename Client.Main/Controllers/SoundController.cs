// File: SoundController.cs
using Microsoft.Xna.Framework.Audio;
using NLayer;
using NVorbis;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using Client.Main.Controls;

namespace Client.Main.Controllers
{
    public class SoundController : IDisposable
    {
        public static SoundController Instance { get; private set; } = new SoundController();

        private Dictionary<string, SoundEffect> _soundEffectCache = new Dictionary<string, SoundEffect>();
        // Music owns its decoded buffers separately. A short effect can use the same file.
        private readonly Dictionary<string, SoundEffect> _musicCache = new(StringComparer.OrdinalIgnoreCase);
        private string _preloadedMusicPath;
        private string _requestedMusicPath;
        private string _fadingOutMusicPath;
        private volatile bool _musicCacheDirty;
        private SoundEffectInstance _activeBackgroundMusicInstance;
        private SoundEffectInstance _fadingOutBackgroundMusicInstance;
        private string _currentBackgroundMusicPath;
        private float _backgroundMusicFade;
        private float _fadingOutBackgroundMusicFade;
        private double _lastAudioUpdateMs;
        private const float BackgroundMusicFadeSeconds = 0.4f;
        private SoundEffectInstance _activeAmbientSoundInstance;
        private string _currentAmbientSoundPath;
        private HashSet<string> _failedPaths = new HashSet<string>();
        private readonly Dictionary<string, Task<SoundEffect>> _soundEffectLoadTasks = new Dictionary<string, Task<SoundEffect>>(StringComparer.OrdinalIgnoreCase);
        private readonly object _soundCacheLock = new object();
        private int _backgroundMusicRequestId;
        private int _ambientSoundRequestId;
        private bool _backgroundMusicLooped = true;
        private bool _backgroundMusicEndedRaised;
        private readonly SemaphoreSlim _soundLoadGate = new(2, 2);
        private int _cacheGeneration;
        private bool _disposed;

        private sealed class ManagedLoopData
        {
            public SoundEffectInstance Instance;
            public float BaseVolume;
            // Last PlayBufferWithAttenuation call of the loop's source.
            public double LastRefreshMs;
        }

        // A looping sound whose source stopped refreshing it (removed, culled, its world gone) is paused after this.
        private const double ManagedLoopStaleMs = 250.0;

        private sealed class RecentPlayInfo
        {
            public double LastTimeMs;
            public float LastVolume;
        }

        private readonly Dictionary<string, ManagedLoopData> _managedLoopingInstances = new Dictionary<string, ManagedLoopData>();
        private readonly Dictionary<string, SoundEffectInstance> _singleChannelInstances = new Dictionary<string, SoundEffectInstance>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _singleChannelLoads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private ILogger _logger = MuGame.AppLoggerFactory?.CreateLogger<SoundController>();
        private readonly Stopwatch _playStopwatch = Stopwatch.StartNew();
        private readonly Dictionary<string, RecentPlayInfo> _recentOneShots = new Dictionary<string, RecentPlayInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly object _recentOneShotsLock = new object();
        private const double OneShotMinIntervalMs = 120.0; // prevent identical bursts stacking on the same frame
        private const float OneShotVolumeSlack = 0.05f;   // allow slightly louder instances to break through the throttle
        private const int CombatVoicesPerSample = 3;
        private const double MaxCombatSoundDelayMs = 220.0;
        private readonly Dictionary<string, (double StartMs, int Voices)> _recentCombatSounds = new(StringComparer.OrdinalIgnoreCase);
        private static readonly bool TraceCombatSound = Environment.GetEnvironmentVariable("MU_STRESS_ATTACK_AUDIO") == "1";

        private SoundController()
        {
            SoundEffect.MasterVolume = 1f;
        }

        public event Action<string> BackgroundMusicEnded;

        public void Update()
        {
            AdvanceBackgroundMusicFade();
            if (_musicCacheDirty)
                ReleaseUnusedMusic();
            PauseStaleManagedLoops();

            var instance = _activeBackgroundMusicInstance;
            if (instance == null || instance.IsDisposed || _backgroundMusicLooped || _backgroundMusicEndedRaised)
                return;

            if (instance.State != SoundState.Stopped)
                return;

            _backgroundMusicEndedRaised = true;
            string path = _currentBackgroundMusicPath;
            try
            {
                BackgroundMusicEnded?.Invoke(path);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "BackgroundMusicEnded handler failed.");
            }
        }

        private void PauseStaleManagedLoops()
        {
            if (_managedLoopingInstances.Count == 0)
                return;

            double nowMs = _playStopwatch.Elapsed.TotalMilliseconds;
            foreach (var managed in _managedLoopingInstances.Values)
            {
                var instance = managed.Instance;
                if (instance != null && !instance.IsDisposed && instance.State == SoundState.Playing &&
                    nowMs - managed.LastRefreshMs > ManagedLoopStaleMs)
                {
                    instance.Pause();
                }
            }
        }

        private void AdvanceBackgroundMusicFade()
        {
            double nowMs = _playStopwatch.Elapsed.TotalMilliseconds;
            float deltaSeconds;
            if (_lastAudioUpdateMs <= 0d)
            {
                deltaSeconds = 0f;
            }
            else
            {
                deltaSeconds = (float)((nowMs - _lastAudioUpdateMs) / 1000.0);
                deltaSeconds = MathHelper.Clamp(deltaSeconds, 0f, 0.25f);
            }
            _lastAudioUpdateMs = nowMs;

            bool fadingIn = _activeBackgroundMusicInstance != null && _backgroundMusicFade < 1f;
            bool fadingOut = _fadingOutBackgroundMusicInstance != null;

            if (!fadingIn && !fadingOut)
                return;

            float step = deltaSeconds <= 0f ? 0f : deltaSeconds / BackgroundMusicFadeSeconds;

            if (fadingIn)
                _backgroundMusicFade = Math.Min(1f, _backgroundMusicFade + step);

            if (fadingOut)
            {
                _fadingOutBackgroundMusicFade = Math.Max(0f, _fadingOutBackgroundMusicFade - step);
                if (_fadingOutBackgroundMusicFade <= 0f)
                    DisposeFadingOutBackgroundMusicInstance();
            }

            ApplyBackgroundMusicVolume();
        }

        private void FadeOutActiveBackgroundMusic()
        {
            if (_activeBackgroundMusicInstance == null)
                return;
            if (_activeBackgroundMusicInstance.IsDisposed)
            {
                StopBackgroundMusicInstance();
                return;
            }

            DisposeFadingOutBackgroundMusicInstance();
            _fadingOutBackgroundMusicInstance = _activeBackgroundMusicInstance;
            _fadingOutMusicPath = _currentBackgroundMusicPath;
            _fadingOutBackgroundMusicFade = _backgroundMusicFade;
            _activeBackgroundMusicInstance = null;
            _currentBackgroundMusicPath = null;
            _backgroundMusicFade = 0f;
            _backgroundMusicEndedRaised = false;
        }

        private void DisposeFadingOutBackgroundMusicInstance()
        {
            _fadingOutBackgroundMusicInstance?.Stop(true);
            _fadingOutBackgroundMusicInstance?.Dispose();
            _fadingOutBackgroundMusicInstance = null;
            _fadingOutMusicPath = null;
            _musicCacheDirty = true;
            _fadingOutBackgroundMusicFade = 0f;
        }

        public void StopBackgroundMusic()
        {
            Interlocked.Increment(ref _backgroundMusicRequestId);
            lock (_soundCacheLock)
            {
                _requestedMusicPath = null;
                _preloadedMusicPath = null;
                _musicCacheDirty = true;
            }
            FadeOutActiveBackgroundMusic();
        }

        private void StopBackgroundMusicInstance()
        {
            _activeBackgroundMusicInstance?.Stop(true);
            _activeBackgroundMusicInstance?.Dispose();
            _activeBackgroundMusicInstance = null;
            DisposeFadingOutBackgroundMusicInstance();
            _currentBackgroundMusicPath = null;
            _backgroundMusicFade = 0f;
            _backgroundMusicEndedRaised = false;
        }

        public void PlayBackgroundMusic(string relativePath, bool loop = true)
        {
            if (!Constants.BACKGROUND_MUSIC || string.IsNullOrEmpty(relativePath))
            {
                StopBackgroundMusic();
                return;
            }

            if (_musicCache.Comparer.Equals(_currentBackgroundMusicPath, relativePath) &&
                _activeBackgroundMusicInstance != null &&
                !_activeBackgroundMusicInstance.IsDisposed &&
                _activeBackgroundMusicInstance.State == SoundState.Playing)
            {
                // Cancel an in-flight request for another track: this request makes
                // the currently playing track authoritative again.
                Interlocked.Increment(ref _backgroundMusicRequestId);
                lock (_soundCacheLock)
                {
                    if (_requestedMusicPath != null)
                    {
                        _requestedMusicPath = null;
                        _musicCacheDirty = true;
                    }
                }
                if (_backgroundMusicLooped != loop)
                    _activeBackgroundMusicInstance.IsLooped = loop;
                _backgroundMusicLooped = loop;
                return;
            }

            var requestId = Interlocked.Increment(ref _backgroundMusicRequestId);
            _ = PlayBackgroundMusicAsync(relativePath, requestId, loop);
        }

        public void PreloadBackgroundMusic(string relativePath)
        {
            if (!Constants.BACKGROUND_MUSIC || string.IsNullOrEmpty(relativePath))
                return;

            _ = LoadMusicAsync(relativePath, preload: true);
        }

        private Task<SoundEffect> LoadMusicAsync(string relativePath, bool preload, int requestId = 0)
        {
            lock (_soundCacheLock)
            {
                if (_disposed || !Constants.BACKGROUND_MUSIC ||
                    (!preload && requestId != Volatile.Read(ref _backgroundMusicRequestId)))
                    return Task.FromResult<SoundEffect>(null);

                if (preload)
                    _preloadedMusicPath = relativePath;
                else
                {
                    _requestedMusicPath = relativePath;
                    if (_musicCache.Comparer.Equals(_preloadedMusicPath, relativePath))
                        _preloadedMusicPath = null;
                }

                _musicCacheDirty = true;
                if (_musicCache.TryGetValue(relativePath, out var cached) && !cached.IsDisposed)
                    return Task.FromResult(cached);

                var fullPath = Path.Combine(Constants.DataPath, relativePath);
                if (_failedPaths.Contains(fullPath.ToLowerInvariant()))
                    return Task.FromResult<SoundEffect>(null);

                return BeginSoundLoad(fullPath, "music:" + relativePath, relativePath);
            }
        }

        // Only the game thread moves instances between active and fading out.
        private void ReleaseUnusedMusic()
        {
            List<SoundEffect> expired = null;
            lock (_soundCacheLock)
            {
                _musicCacheDirty = false;
                foreach (var (path, sound) in _musicCache)
                {
                    if (_musicCache.Comparer.Equals(path, _currentBackgroundMusicPath) ||
                        _musicCache.Comparer.Equals(path, _fadingOutMusicPath) ||
                        _musicCache.Comparer.Equals(path, _requestedMusicPath) ||
                        _musicCache.Comparer.Equals(path, _preloadedMusicPath) ||
                        _soundEffectLoadTasks.ContainsKey("music:" + path))
                        continue;

                    _musicCache.Remove(path);
                    (expired ??= new()).Add(sound);
                }
            }

            if (expired != null)
                foreach (var sound in expired)
                    sound.Dispose();
        }

        public void StopAmbientSound()
        {
            Interlocked.Increment(ref _ambientSoundRequestId);
            StopAmbientSoundInstance();
        }

        private void StopAmbientSoundInstance()
        {
            _activeAmbientSoundInstance?.Stop(true);
            _activeAmbientSoundInstance?.Dispose();
            _activeAmbientSoundInstance = null;
            _currentAmbientSoundPath = null;
        }

        public void PlayAmbientSound(string relativePath)
        {
            if (!Constants.SOUND_EFFECTS || string.IsNullOrEmpty(relativePath))
            {
                StopAmbientSound();
                return;
            }

            if (_currentAmbientSoundPath == relativePath &&
                _activeAmbientSoundInstance != null &&
                !_activeAmbientSoundInstance.IsDisposed &&
                _activeAmbientSoundInstance.State == SoundState.Playing)
            {
                return;
            }

            int requestId = Interlocked.Increment(ref _ambientSoundRequestId);
            StopAmbientSoundInstance();
            _ = PlayAmbientSoundAsync(relativePath, requestId);
        }

        /// <summary>
        /// Preloads a sound effect into the cache to avoid loading delays during playback.
        /// This is a new, more generic method name.
        /// </summary>
        public void PreloadSound(string relativePath)
        {
            _ = PreloadSoundAsync(relativePath);
        }

        public async Task PreloadSoundAsync(string relativePath)
        {
            if (!Constants.SOUND_EFFECTS || string.IsNullOrEmpty(relativePath))
                return;

            await LoadSoundEffectDataAsync(Path.Combine(Constants.DataPath, relativePath)).ConfigureAwait(false);
        }

        /// <summary>
        /// Plays a sound effect with volume attenuation based on distance.
        /// Can be looped if 'loop' parameter is true.
        /// </summary>
        public void PlayBufferWithAttenuation(string relativePath, Vector3 sourcePosition, Vector3 listenerPosition, float maxDistance = 1000f, bool loop = false)
        {
            if (!Constants.SOUND_EFFECTS || string.IsNullOrEmpty(relativePath)) return;

            string fullPath = Path.Combine(Constants.DataPath, relativePath);
            float distance = Vector3.Distance(sourcePosition, listenerPosition);
            float volume = 1.0f - (distance / maxDistance);
            volume = MathHelper.Clamp(volume, 0f, 1f);
            float fxFactor = Constants.SOUND_EFFECTS_VOLUME / 100f;

            if (loop)
            {
                string instanceKey = fullPath.ToLowerInvariant();
                if (!_managedLoopingInstances.TryGetValue(instanceKey, out var managed) || managed.Instance == null || managed.Instance.IsDisposed)
                {
                    SoundEffect sfxData = GetCachedOrBeginLoad(fullPath);
                    if (sfxData == null || sfxData.IsDisposed)
                        return;

                    var newInstance = sfxData.CreateInstance();
                    newInstance.IsLooped = true;
                    managed = new ManagedLoopData
                    {
                        Instance = newInstance,
                        BaseVolume = 0f
                    };
                    _managedLoopingInstances[instanceKey] = managed;
                }

                var instance = managed.Instance;
                managed.LastRefreshMs = _playStopwatch.Elapsed.TotalMilliseconds;
                managed.BaseVolume = MathHelper.Clamp(volume, 0f, 1f);
                UpdateManagedLoopVolume(managed);

                if (managed.BaseVolume > 0.01f)
                {
                    if (instance.State != SoundState.Playing)
                    {
                        try
                        {
                            instance.Play();
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogDebug($"[ManagedLoop] Error playing instance of '{relativePath}': {ex.Message}");
                            instance.Dispose();
                            _managedLoopingInstances.Remove(instanceKey);
                        }
                    }
                    else
                    {
                        UpdateManagedLoopVolume(managed);
                    }
                }
                else if (instance.State == SoundState.Playing)
                {
                    instance.Pause();
                }
            }
            else
            {
                float scaledVolume = MathHelper.Clamp(volume * fxFactor, 0f, 1f);
                if (scaledVolume <= 0.01f || fxFactor <= 0f)
                {
                    return;
                }

                PlayOneShot(fullPath, volume, throttle: true);
            }
        }

        public void StopManagedLoop(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
                return;

            string key = Path.Combine(Constants.DataPath, relativePath).ToLowerInvariant();
            if (_managedLoopingInstances.Remove(key, out var managed) && managed.Instance != null && !managed.Instance.IsDisposed)
            {
                managed.Instance.Stop(true);
                managed.Instance.Dispose();
            }
        }

        /// <summary>
        /// Stops every looping sound started through PlayBufferWithAttenuation. Their sources keep them alive by
        /// calling it every update, so a world that goes away (teleport, scene change) must stop them: nothing
        /// would update their volume any more.
        /// </summary>
        public void StopAllManagedLoops()
        {
            foreach (var managed in _managedLoopingInstances.Values)
            {
                if (managed.Instance != null && !managed.Instance.IsDisposed)
                {
                    managed.Instance.Stop(true);
                    managed.Instance.Dispose();
                }
            }
            _managedLoopingInstances.Clear();
        }

        public void PlayBuffer(string relativePath)
        {
            if (!Constants.SOUND_EFFECTS || string.IsNullOrEmpty(relativePath)) return;

            string fullPath = Path.Combine(Constants.DataPath, relativePath);
            PlayOneShot(fullPath, 1f, throttle: false);
        }

        internal void PlayCombatSound(string relativePath, WorldControl world, Vector3 source, Vector3 listener)
        {
            if (!Constants.SOUND_EFFECTS || string.IsNullOrEmpty(relativePath))
                return;

            float attenuation = MathHelper.Clamp(1f - Vector3.Distance(source, listener) / 1000f, 0f, 1f);
            if (attenuation * Constants.SOUND_EFFECTS_VOLUME / 100f > 0.01f)
                PlayOneShot(Path.Combine(Constants.DataPath, relativePath), attenuation, throttle: false, combatWorld: world);
        }

        /// <summary>
        /// PlayBuffer on a sound loaded with one channel (LoadWaveFile(..., 1)): DirectSound Play() on a buffer that
        /// is still playing does nothing, so repeated calls while it plays are ignored instead of stacking.
        /// </summary>
        public void PlayBufferSingleChannel(string relativePath)
        {
            if (_disposed || !Constants.SOUND_EFFECTS || Constants.SOUND_EFFECTS_VOLUME <= 0 || string.IsNullOrEmpty(relativePath)) return;

            if (_singleChannelInstances.TryGetValue(relativePath, out SoundEffectInstance instance) && !instance.IsDisposed)
            {
                if (instance.State == SoundState.Playing)
                    return;
            }
            else
            {
                string fullPath = Path.Combine(Constants.DataPath, relativePath);
                SoundEffect cached = GetCachedSoundEffect(fullPath.ToLowerInvariant());
                if (cached == null || cached.IsDisposed)
                {
                    if (_singleChannelLoads.Add(relativePath))
                        _ = PlaySingleChannelAfterLoadAsync(relativePath, fullPath, Volatile.Read(ref _cacheGeneration));
                    return;
                }
                instance = cached.CreateInstance();
                _singleChannelInstances[relativePath] = instance;
            }

            try
            {
                instance.Volume = MathHelper.Clamp(Constants.SOUND_EFFECTS_VOLUME / 100f, 0f, 1f);
                instance.Play();
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Unable to play single-channel sound {Path}", relativePath);
            }
        }

        private async Task PlaySingleChannelAfterLoadAsync(string relativePath, string fullPath, int generation)
        {
            try
            {
                SoundEffect sound = await LoadSoundEffectDataAsync(fullPath).ConfigureAwait(false);
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (generation != Volatile.Read(ref _cacheGeneration)) return;
                    _singleChannelLoads.Remove(relativePath);
                    if (sound != null && !_disposed)
                        PlayBufferSingleChannel(relativePath);
                }, MainThreadDispatcher.WorkPriority.High, "SoundController.PlaySingleChannel");
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Unable to load single-channel sound {Path}", fullPath);
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (generation == Volatile.Read(ref _cacheGeneration))
                        _singleChannelLoads.Remove(relativePath);
                }, MainThreadDispatcher.WorkPriority.High, "SoundController.ClearSingleChannelLoad");
            }
        }

        private void PlayOneShot(string fullPath, float attenuation, bool throttle, WorldControl combatWorld = null)
        {
            if (_disposed || Constants.SOUND_EFFECTS_VOLUME <= 0) return;
            double requestedMs = combatWorld != null ? _playStopwatch.Elapsed.TotalMilliseconds : 0d;
            SoundEffect cached = GetCachedSoundEffect(fullPath.ToLowerInvariant());
            if (cached != null)
            {
                PlayLoadedOneShot(cached, fullPath, attenuation, throttle, combatWorld, requestedMs);
                return;
            }

            // A cache miss must retain the play request, not just warm the next cast.
            _ = PlayOneShotAfterLoadAsync(fullPath, attenuation, throttle, Volatile.Read(ref _cacheGeneration), combatWorld, requestedMs);
        }

        private async Task PlayOneShotAfterLoadAsync(string fullPath, float attenuation, bool throttle,
            int generation, WorldControl combatWorld, double requestedMs)
        {
            try
            {
                SoundEffect sound = await LoadSoundEffectDataAsync(fullPath).ConfigureAwait(false);
                if (sound == null) return;
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (!_disposed && generation == Volatile.Read(ref _cacheGeneration))
                        PlayLoadedOneShot(sound, fullPath, attenuation, throttle, combatWorld, requestedMs);
                }, MainThreadDispatcher.WorkPriority.High, "SoundController.PlayLoadedOneShot");
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Unable to load one-shot sound {Path}", fullPath);
            }
        }

        private void PlayLoadedOneShot(SoundEffect sound, string fullPath, float attenuation, bool throttle,
            WorldControl combatWorld, double requestedMs)
        {
            if (_disposed || !Constants.SOUND_EFFECTS || sound.IsDisposed) return;
            float volume = MathHelper.Clamp(attenuation * Constants.SOUND_EFFECTS_VOLUME / 100f, 0f, 1f);
            if (volume <= 0f || (throttle && ShouldThrottleOneShot(fullPath, volume))) return;
            double delay = 0d;
            if (combatWorld != null)
            {
                double now = _playStopwatch.Elapsed.TotalMilliseconds;
                delay = now - requestedMs;
                if (!ReferenceEquals(MuGame.Instance?.ActiveScene?.World, combatWorld) || delay > MaxCombatSoundDelayMs)
                {
                    if (TraceCombatSound)
                        Console.WriteLine($"[attack-audio] stale {Path.GetFileName(fullPath)} waitMs={delay:F1}");
                    return;
                }
                if (ShouldThrottleCombatSound(fullPath, now))
                {
                    if (TraceCombatSound)
                        Console.WriteLine($"[attack-audio] limited {Path.GetFileName(fullPath)} waitMs={delay:F1}");
                    return;
                }
            }
            try
            {
                bool played = sound.Play(volume, 0f, 0f);
                if (TraceCombatSound && combatWorld != null)
                    Console.WriteLine($"[attack-audio] played={played} {Path.GetFileName(fullPath)} volume={volume:F2} waitMs={delay:F1}");
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Unable to play one-shot sound {Path}", fullPath);
            }
        }

        public void ApplyBackgroundMusicVolume()
        {
            var rawVolume = Constants.BACKGROUND_MUSIC_VOLUME / 100f;
            var volume = MathHelper.Clamp(rawVolume, 0f, 1f);

            if (float.IsNaN(volume) || float.IsInfinity(volume))
            {
                volume = 1f;
            }

            volume = Math.Max(0f, Math.Min(1f, volume));

            if (_activeBackgroundMusicInstance != null && !_activeBackgroundMusicInstance.IsDisposed)
                _activeBackgroundMusicInstance.Volume = MathHelper.Clamp(volume * _backgroundMusicFade, 0f, 1f);

            if (_fadingOutBackgroundMusicInstance != null && !_fadingOutBackgroundMusicInstance.IsDisposed)
                _fadingOutBackgroundMusicInstance.Volume = MathHelper.Clamp(volume * _fadingOutBackgroundMusicFade, 0f, 1f);
        }

        public void ApplySoundEffectsVolume()
        {
            foreach (var entry in _managedLoopingInstances.Values)
            {
                UpdateManagedLoopVolume(entry);
            }
            ApplyAmbientVolume();
        }

        private void ApplyAmbientVolume()
        {
            if (_activeAmbientSoundInstance == null || _activeAmbientSoundInstance.IsDisposed)
                return;

            float volume = Constants.SOUND_EFFECTS
                ? MathHelper.Clamp(Constants.SOUND_EFFECTS_VOLUME / 100f, 0f, 1f)
                : 0f;

            _activeAmbientSoundInstance.Volume = volume;
            if (volume <= 0f)
            {
                if (_activeAmbientSoundInstance.State == SoundState.Playing)
                    _activeAmbientSoundInstance.Pause();
            }
            else if (_activeAmbientSoundInstance.State != SoundState.Playing)
            {
                try
                {
                    _activeAmbientSoundInstance.Play();
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "[Ambient] Error resuming loop instance");
                }
            }
        }

        private void UpdateManagedLoopVolume(ManagedLoopData managed)
        {
            if (managed?.Instance == null || managed.Instance.IsDisposed)
            {
                return;
            }

            if (!Constants.SOUND_EFFECTS)
            {
                managed.Instance.Volume = 0f;
                if (managed.Instance.State == SoundState.Playing)
                {
                    managed.Instance.Pause();
                }
                return;
            }

            float factor = Constants.SOUND_EFFECTS_VOLUME / 100f;
            var calculatedVolume = managed.BaseVolume * factor;
            managed.Instance.Volume = MathHelper.Clamp(calculatedVolume, 0f, 1f);
            if (managed.Instance.Volume <= 0f)
            {
                if (managed.Instance.State == SoundState.Playing)
                {
                    managed.Instance.Pause();
                }
            }
            else if (managed.Instance.State != SoundState.Playing)
            {
                try
                {
                    managed.Instance.Play();
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug($"[ManagedLoop] Error resuming loop instance: {ex.Message}");
                }
            }
        }

        private SoundEffect GetCachedOrBeginLoad(string fullPath)
        {
            string cacheKey = fullPath.ToLowerInvariant();
            SoundEffect cached = GetCachedSoundEffect(cacheKey);
            if (cached != null)
                return cached;

            if (!IsFailedPath(cacheKey))
                _ = LoadSoundEffectDataAsync(fullPath);

            return null;
        }

        private SoundEffect LoadSoundEffectData(string fullPath)
        {
            string cacheKey = fullPath.ToLowerInvariant();
            if (IsFailedPath(cacheKey)) return null;

            if (!File.Exists(fullPath))
            {
                _logger?.LogDebug($"[LoadSoundEffectData] File not found: {fullPath}");
                return null;
            }

            string extension = Path.GetExtension(fullPath)?.ToLowerInvariant();
            try
            {
                SoundEffect loadedSfx = null;
                if (extension == ".wav")
                {
                    loadedSfx = SoundEffect.FromFile(fullPath);
                }
                else if (extension == ".mp3")
                {
                    byte[] pcmData = LoadMp3PcmData(fullPath, out int sampleRate, out int channels);
                    if (pcmData != null && sampleRate > 0 && channels > 0 && pcmData.Length > 0)
                    {
                        loadedSfx = new SoundEffect(pcmData, sampleRate, (AudioChannels)channels);
                    }
                    else
                    {
                        _logger?.LogDebug($"[LoadSoundEffectData] Failed to load PCM data from MP3: {fullPath}");
                    }
                }
                else if (extension == ".ogg")
                {
                    byte[] pcmData = LoadOggPcmData(fullPath, out int sampleRate, out int channels);
                    if (pcmData != null && sampleRate > 0 && channels > 0 && pcmData.Length > 0)
                    {
                        loadedSfx = new SoundEffect(pcmData, sampleRate, (AudioChannels)channels);
                    }
                    else
                    {
                        _logger?.LogDebug($"[LoadSoundEffectData] Failed to load PCM data from OGG: {fullPath}");
                    }
                }
                else
                {
                    _logger?.LogDebug($"[LoadSoundEffectData] Unsupported audio file extension: {extension} for path {fullPath}");
                    return null;
                }

                return loadedSfx;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug($"[LoadSoundEffectData] Error loading sound data from '{fullPath}': {ex.Message}");
            }
            return null;
        }

        private byte[] LoadMp3PcmData(string filePath, out int sampleRate, out int channels)
        {
            sampleRate = 0;
            channels = 0;
            try
            {
                using var fs = File.OpenRead(filePath);
                using var mpegFile = new MpegFile(fs);
                if (mpegFile.SampleRate == 0 || mpegFile.Channels == 0 || mpegFile.Length <= 0)
                {
                    _logger?.LogDebug("[LoadMp3PcmData] Invalid or empty MP3: {Path}", filePath);
                    return null;
                }

                sampleRate = mpegFile.SampleRate;
                channels = mpegFile.Channels;
                int floatBufferLength = 1152 * channels * 2;
                float[] floatBuffer = ArrayPool<float>.Shared.Rent(floatBufferLength);
                byte[] pcmBuffer = ArrayPool<byte>.Shared.Rent(floatBufferLength * sizeof(short));
                try
                {
                    using var output = new MemoryStream();
                    int samplesRead;
                    while ((samplesRead = mpegFile.ReadSamples(floatBuffer, 0, floatBufferLength)) > 0)
                    {
                        int byteCount = samplesRead * sizeof(short);
                        for (int i = 0; i < samplesRead; i++)
                        {
                            short sample = (short)(MathHelper.Clamp(floatBuffer[i], -1f, 1f) * short.MaxValue);
                            int offset = i * 2;
                            pcmBuffer[offset] = (byte)(sample & 0xFF);
                            pcmBuffer[offset + 1] = (byte)((sample >> 8) & 0xFF);
                        }

                        output.Write(pcmBuffer, 0, byteCount);
                    }

                    return output.Length > 0 ? output.ToArray() : null;
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(floatBuffer);
                    ArrayPool<byte>.Shared.Return(pcmBuffer);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "[LoadMp3PcmData] Error loading MP3 file {Path}", filePath);
                return null;
            }
        }

        private byte[] LoadOggPcmData(string filePath, out int sampleRate, out int channels)
        {
            sampleRate = 0;
            channels = 0;
            try
            {
                using var reader = new VorbisReader(filePath);
                if (reader.SampleRate <= 0 || reader.Channels <= 0)
                {
                    _logger?.LogDebug("[LoadOggPcmData] Invalid or empty OGG: {Path}", filePath);
                    return null;
                }

                sampleRate = reader.SampleRate;
                channels = reader.Channels;
                int floatBufferLength = 4096 * channels;
                float[] floatBuffer = ArrayPool<float>.Shared.Rent(floatBufferLength);
                byte[] pcmBuffer = ArrayPool<byte>.Shared.Rent(floatBufferLength * sizeof(short));
                try
                {
                    using var output = new MemoryStream();
                    int samplesRead;
                    while ((samplesRead = reader.ReadSamples(floatBuffer, 0, floatBufferLength)) > 0)
                    {
                        int byteCount = samplesRead * sizeof(short);
                        for (int i = 0; i < samplesRead; i++)
                        {
                            short sample = (short)(MathHelper.Clamp(floatBuffer[i], -1f, 1f) * short.MaxValue);
                            int offset = i * 2;
                            pcmBuffer[offset] = (byte)(sample & 0xFF);
                            pcmBuffer[offset + 1] = (byte)((sample >> 8) & 0xFF);
                        }

                        output.Write(pcmBuffer, 0, byteCount);
                    }

                    return output.Length > 0 ? output.ToArray() : null;
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(floatBuffer);
                    ArrayPool<byte>.Shared.Return(pcmBuffer);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "[LoadOggPcmData] Error loading OGG file {Path}", filePath);
                return null;
            }
        }

        public void ClearSoundCaches()
        {
            Interlocked.Increment(ref _backgroundMusicRequestId);
            StopBackgroundMusicInstance();
            Interlocked.Increment(ref _ambientSoundRequestId);
            StopAmbientSoundInstance();

            List<SoundEffect> cached;
            lock (_soundCacheLock)
            {
                Interlocked.Increment(ref _cacheGeneration);
                cached = new List<SoundEffect>(_soundEffectCache.Values);
                cached.AddRange(_musicCache.Values);
                _musicCache.Clear();
                _requestedMusicPath = null;
                _preloadedMusicPath = null;
                _soundEffectCache.Clear();
                _soundEffectLoadTasks.Clear();
                _failedPaths.Clear();
            }

            foreach (var sfx in cached)
            {
                sfx?.Dispose();
            }

            foreach (var instanceEntry in _managedLoopingInstances)
            {
                var managed = instanceEntry.Value;
                if (managed?.Instance != null)
                {
                    managed.Instance.Stop(true);
                    managed.Instance.Dispose();
                    managed.Instance = null;
                }
            }
            _managedLoopingInstances.Clear();
            foreach (var instance in _singleChannelInstances.Values)
            {
                instance.Stop(true);
                instance.Dispose();
            }
            _singleChannelInstances.Clear();
            _singleChannelLoads.Clear();
            lock (_recentOneShotsLock)
            {
                _recentOneShots.Clear();
                _recentCombatSounds.Clear();
            }

            _logger?.LogDebug("SoundController: SoundEffect cache and managed looping instances cleared.");
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            ClearSoundCaches();
        }

        private async Task PlayAmbientSoundAsync(string relativePath, int requestId)
        {
            SoundEffect ambientEffect;
            try
            {
                ambientEffect = await LoadSoundEffectDataAsync(Path.Combine(Constants.DataPath, relativePath)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "[PlayAmbientSound] Failed loading {Path}", relativePath);
                return;
            }

            if (ambientEffect == null)
                return;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (requestId != Volatile.Read(ref _ambientSoundRequestId) || !Constants.SOUND_EFFECTS)
                    return;

                StopAmbientSoundInstance();
                try
                {
                    _activeAmbientSoundInstance = ambientEffect.CreateInstance();
                    _activeAmbientSoundInstance.IsLooped = true;
                    _activeAmbientSoundInstance.Volume = MathHelper.Clamp(Constants.SOUND_EFFECTS_VOLUME / 100f, 0f, 1f);
                    _activeAmbientSoundInstance.Play();
                    _currentAmbientSoundPath = relativePath;
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "[PlayAmbientSound] Error playing {Path}", relativePath);
                    StopAmbientSoundInstance();
                }
            }, MainThreadDispatcher.WorkPriority.High);
        }

        private async Task PlayBackgroundMusicAsync(string relativePath, int requestId, bool loop)
        {
            SoundEffect musicEffect = null;
            try
            {
                musicEffect = await LoadMusicAsync(relativePath, preload: false, requestId: requestId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug($"[PlayBackgroundMusic] Error loading sound '{relativePath}': {ex.Message}");
            }

            if (musicEffect == null)
            {
                lock (_soundCacheLock)
                {
                    if (requestId == Volatile.Read(ref _backgroundMusicRequestId))
                        _requestedMusicPath = null;
                }
                _logger?.LogDebug("[PlayBackgroundMusic] Failed to load SoundEffect for: {Path}", relativePath);
                return;
            }

            MuGame.ScheduleOnMainThread(() =>
            {
                lock (_soundCacheLock)
                {
                    if (requestId != Volatile.Read(ref _backgroundMusicRequestId))
                        return;
                    _requestedMusicPath = null;
                    _musicCacheDirty = true;
                }
                if (!Constants.BACKGROUND_MUSIC || musicEffect.IsDisposed)
                    return;

                // Do not change the playing track (including its end event) if startup fails.
                SoundEffectInstance next = null;
                try
                {
                    next = musicEffect.CreateInstance();
                    next.IsLooped = loop;
                    next.Volume = 0f;
                    next.Play();
                }
                catch (Exception ex)
                {
                    next?.Dispose();
                    _logger?.LogDebug($"[PlayBackgroundMusic] Error playing sound '{relativePath}': {ex.Message}");
                    return;
                }

                FadeOutActiveBackgroundMusic();
                _activeBackgroundMusicInstance = next;
                _currentBackgroundMusicPath = relativePath;
                _backgroundMusicLooped = loop;
                _backgroundMusicFade = 0f;
                _backgroundMusicEndedRaised = false;
            }, MainThreadDispatcher.WorkPriority.High);
        }

        private Task<SoundEffect> LoadSoundEffectDataAsync(string fullPath)
        {
            string cacheKey = fullPath.ToLowerInvariant();
            lock (_soundCacheLock)
            {
                if (_disposed || _failedPaths.Contains(cacheKey))
                    return Task.FromResult<SoundEffect>(null);
                if (_soundEffectCache.TryGetValue(cacheKey, out var cached) && !cached.IsDisposed)
                    return Task.FromResult(cached);

                return BeginSoundLoad(fullPath, cacheKey, null);
            }
        }

        // Caller holds _soundCacheLock. Preload and playback share a single decode.
        private Task<SoundEffect> BeginSoundLoad(string fullPath, string cacheKey, string musicPath)
        {
            if (_soundEffectLoadTasks.TryGetValue(cacheKey, out var existingTask))
                return existingTask;

            var task = LoadSoundEffectDataBoundedAsync(fullPath, cacheKey, Volatile.Read(ref _cacheGeneration), musicPath);
            if (!task.IsCompleted)
                _soundEffectLoadTasks[cacheKey] = task;
            return task;
        }

        private async Task<SoundEffect> LoadSoundEffectDataBoundedAsync(string fullPath, string cacheKey, int generation, string musicPath)
        {
            // A newer request may reuse the same path. Detach a cancelled load under
            // the same lock as BeginSoundLoad, without removing its replacement later.
            bool detached = false;
            bool RetireUnusedMusicLoad()
            {
                if (musicPath == null) return false;
                lock (_soundCacheLock)
                {
                    if (generation != _cacheGeneration) return true;
                    if (_musicCache.Comparer.Equals(musicPath, _requestedMusicPath) ||
                        _musicCache.Comparer.Equals(musicPath, _preloadedMusicPath))
                        return false;
                    detached = true;
                    _soundEffectLoadTasks.Remove(cacheKey);
                    return true;
                }
            }

            await _soundLoadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                SoundEffect effect = await Task.Run(() =>
                {
                    bool enabled = musicPath == null ? Constants.SOUND_EFFECTS : Constants.BACKGROUND_MUSIC;
                    if (!enabled || _disposed || generation != Volatile.Read(ref _cacheGeneration) || RetireUnusedMusicLoad())
                        return null;

                    var decoded = LoadSoundEffectData(fullPath);
                    if (decoded == null)
                    {
                        lock (_soundCacheLock)
                        {
                            if (!_disposed && generation == _cacheGeneration)
                                _failedPaths.Add(fullPath.ToLowerInvariant());
                        }
                    }
                    return decoded;
                }).ConfigureAwait(false);
                if (effect == null)
                    return null;

                lock (_soundCacheLock)
                {
                    if (!_disposed && generation == _cacheGeneration && !RetireUnusedMusicLoad())
                    {
                        if (musicPath == null)
                            _soundEffectCache[cacheKey] = effect;
                        else
                            _musicCache[musicPath] = effect;
                        return effect;
                    }
                }

                effect.Dispose();
                return null;
            }
            finally
            {
                _soundLoadGate.Release();
                lock (_soundCacheLock)
                {
                    if (!detached && generation == _cacheGeneration)
                    {
                        _soundEffectLoadTasks.Remove(cacheKey);
                        if (musicPath != null)
                            _musicCacheDirty = true;
                    }
                }
            }
        }

        private SoundEffect GetCachedSoundEffect(string cacheKey)
        {
            lock (_soundCacheLock)
            {
                if (_soundEffectCache.TryGetValue(cacheKey, out var sfx))
                {
                    if (sfx != null && !sfx.IsDisposed)
                    {
                        return sfx;
                    }
                    _soundEffectCache.Remove(cacheKey);
                }
            }

            return null;
        }

        private bool IsFailedPath(string cacheKey)
        {
            lock (_soundCacheLock)
            {
                return _failedPaths.Contains(cacheKey);
            }
        }

        private bool ShouldThrottleOneShot(string cacheKey, float finalVolume)
        {
            var nowMs = _playStopwatch.Elapsed.TotalMilliseconds;
            lock (_recentOneShotsLock)
            {
                if (_recentOneShots.TryGetValue(cacheKey, out var info))
                {
                    var elapsed = nowMs - info.LastTimeMs;
                    bool isQuieterOrEqual = finalVolume <= info.LastVolume + OneShotVolumeSlack;
                    if (elapsed < OneShotMinIntervalMs && isQuieterOrEqual)
                    {
                        return true;
                    }

                    info.LastTimeMs = nowMs;
                    info.LastVolume = Math.Max(finalVolume, info.LastVolume);
                }
                else
                {
                    _recentOneShots[cacheKey] = new RecentPlayInfo
                    {
                        LastTimeMs = nowMs,
                        LastVolume = finalVolume
                    };
                }
            }

            return false;
        }

        private bool ShouldThrottleCombatSound(string cacheKey, double nowMs)
        {
            lock (_recentOneShotsLock)
            {
                if (!_recentCombatSounds.TryGetValue(cacheKey, out var window) || nowMs - window.StartMs >= OneShotMinIntervalMs)
                    window = (nowMs, 0);
                if (window.Voices >= CombatVoicesPerSample)
                    return true;

                _recentCombatSounds[cacheKey] = (window.StartMs, window.Voices + 1);
                return false;
            }
        }
    }
}
