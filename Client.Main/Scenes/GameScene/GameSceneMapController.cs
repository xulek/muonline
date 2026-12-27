using Client.Main.Controls.UI.Loading;
using System;
using System.Threading.Tasks;
using System.Diagnostics.CodeAnalysis;
using Client.Main.Controllers;
using Client.Main.Controls;
using Client.Main.Core.Utilities;
using Client.Main.Graphics;
using Client.Main.Controls.UI;
using Client.Main.Controls.UI.Game;
using Client.Main.Controls.UI.Game.Hud;
using Client.Main.Controls.UI.Game.Map;
using Client.Main.Models;
using Client.Main.Networking;
using Client.Main.Objects;
using Client.Main.Objects.Effects;
using Client.Main.Objects.Player;
using Client.Main.Worlds;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;

namespace Client.Main.Scenes
{
    internal sealed class GameSceneMapController
    {
        private readonly GameScene _scene;
        private readonly GameControl _hud;
        private readonly LoadingScreenView _loadingView;
        private readonly ChatLogWindow _chatLog;
        private readonly ChatInputBoxControl _chatInput;
        private readonly MapListControl _mapListControl;
        private readonly DebugPanel _debugPanel;
        private readonly CursorControl _cursor;
        private readonly GameSceneScopeImportController _scopeImportController;
        private readonly ILogger _logger;

        private LoadingScreenControl _loadingScreen;
        private bool _isChangingWorld;
        private MapNameControl _currentMapNameControl;

        public GameSceneMapController(
            GameScene scene,
            GameControl hud,
            LoadingScreenView loadingView,
            ChatLogWindow chatLog,
            ChatInputBoxControl chatInput,
            MapListControl mapListControl,
            DebugPanel debugPanel,
            CursorControl cursor,
            GameSceneScopeImportController scopeImportController,
            ILogger logger,
            LoadingScreenControl loadingScreen = null)
        {
            _scene = scene;
            _hud = hud;
            _loadingView = loadingView;
            _chatLog = chatLog;
            _chatInput = chatInput;
            _mapListControl = mapListControl;
            _debugPanel = debugPanel;
            _cursor = cursor;
            _scopeImportController = scopeImportController;
            _logger = logger;
            _loadingScreen = loadingScreen;
        }

        public bool IsChangingWorld => _isChangingWorld;
        public LoadingScreenControl LoadingScreen => _loadingScreen;

        public void EnsureLoadingScreen(string message = "Loading Game...")
        {
            if (_loadingScreen == null)
            {
                _loadingScreen = new LoadingScreenControl { Visible = true, Message = message };
                _scene.Controls.Add(_loadingScreen);
                _loadingScreen.BringToFront();
            }
            else
            {
                _loadingScreen.Visible = true;
                _loadingScreen.Message = message;
                _loadingScreen.BringToFront();
            }
        }

        public void DisposeLoadingScreen()
        {
            if (_loadingScreen != null)
            {
                _scene.Controls.Remove(_loadingScreen);
                _loadingScreen.Dispose();
                _loadingScreen = null;
            }
        }

        public void UpdateLoadProgress(string message, float progress)
        {
            void ApplyProgress()
            {
                if (_loadingScreen == null)
                    return;

                _loadingScreen.Message = message;
                _loadingScreen.Progress = progress;
            }

            if (MuGame.IsMainThread)
            {
                ApplyProgress();
                return;
            }

            MuGame.ScheduleOnMainThread(
                ApplyProgress,
                MainThreadDispatcher.WorkPriority.High,
                "MapChange.UpdateLoadProgress");
        }

        public void UpdateLoading(GameTime gameTime)
        {
            _loadingScreen?.Update(gameTime);
        }

        private void DisposeDetachedWorld(WorldControl world)
        {
            _scene.Controls.Remove(world);
            try
            {
                world.Dispose();
            }
            catch (Exception ex)
            {
                // Never reattach a partially disposed world or block the surviving map.
                _logger?.LogError(ex, "Failed to dispose detached World{WorldIndex}.", world.WorldIndex);
            }
        }

        public async Task ChangeMap(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type worldType,
            NetworkManager.RespawnRequest request)
        {
            ArgumentNullException.ThrowIfNull(worldType);
            bool IsCurrent() => ReferenceEquals(MuGame.Instance?.ActiveScene, _scene) &&
                _scene.Status != GameControlStatus.Disposed &&
                (request == null || MuGame.Network?.IsCurrentRespawn(request) == true);

            if (!IsCurrent() || _scene.WorldLoadFailed)
                return;

            WorldControl previousWorld = _scene.World;
            WorldControl nextWorld = null;
            Vector2 previousLocation = _scene.Hero.Location;
            Direction previousDirection = _scene.Hero.Direction;
            CameraState previousCamera = Camera.Instance.CaptureState();

            void CheckDestination()
            {
                if (!IsCurrent())
                    throw new OperationCanceledException("Map change superseded.");
            }

            _isChangingWorld = true;
            try
            {
                // End the network-handler/respawn dispatcher action before any scene mutation.
                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.Begin",
                    MainThreadDispatcher.WorkPriority.Critical);

                CheckDestination();
                // Keep all old roots alive until activation. Only suppress their audio.
                if (previousWorld != null)
                    previousWorld.AudioSuppressed = true;

                EnsureLoadingScreen("Loading world...");
                _loadingScreen.Progress = 0f;
                _loadingView?.SetDestination(worldType);
                await LoadingScreenView.PreloadAsync(_loadingView?.Art);

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.PrepareHero",
                    MainThreadDispatcher.WorkPriority.Critical);

                CheckDestination();
                _hud.Visible = false;
                _scene.Hero.Hidden = true;
                _scene.Hero.Reset();
                _loadingScreen.Progress = 0.05f;

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.CreateWorld",
                    MainThreadDispatcher.WorkPriority.Critical);

                CheckDestination();
                nextWorld = (WorldControl)Activator.CreateInstance(worldType);
                nextWorld.Visible = false;
                if (nextWorld is WalkableWorldControl walkable)
                    walkable.Walker = _scene.Hero;

                // Warm the destination audio cache while the world is still initializing.
                string nextMusic = nextWorld.BackgroundMusicPath;
                if (string.IsNullOrEmpty(nextMusic) && nextWorld.HasWorldInfo)
                    nextMusic = WorldAudioDatabase.GetMusic(nextWorld.MapId);
                if (!string.IsNullOrEmpty(nextMusic))
                    SoundController.Instance.PreloadBackgroundMusic(nextMusic);

                string nextAmbient = nextWorld.AmbientSoundPath;
                if (string.IsNullOrEmpty(nextAmbient) && nextWorld.HasWorldInfo)
                    nextAmbient = WorldAudioDatabase.GetAmbient(nextWorld.MapId);
                if (!string.IsNullOrEmpty(nextAmbient))
                    SoundController.Instance.PreloadSound(nextAmbient);

                // Attach the shell so initialization can resolve Scene and GraphicsDevice, but
                // keep it hidden and leave Scene.World on the old world until warm-up completes.
                _scene.Controls.Add(nextWorld);
                _loadingScreen.Progress = 0.1f;

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.InitializeWorld",
                    MainThreadDispatcher.WorkPriority.Critical);

                CheckDestination();
                _logger?.LogDebug("GameScene.ChangeMap<{World}>: Initializing hidden world...", worldType.Name);
                await nextWorld.Initialize();

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.AttachHiddenWorld",
                    MainThreadDispatcher.WorkPriority.Critical);

                CheckDestination();
                GameScene.EnsureWorldReady(nextWorld);
                if (request != null && request.MapId != nextWorld.MapId)
                    throw new InvalidOperationException($"Map {request.MapId} resolved to a different world.");

                previousWorld?.Objects.Remove(_scene.Hero);
                if (request != null)
                    _scene.Hero.SetServerLocation(MuGame.Network.TakeRespawnPosition(request), (Direction)request.Direction);
                _scene.Hero.World = nextWorld;
                _scene.Hero.SnapToTerrainHeight(updateCamera: false);
                if (!nextWorld.Objects.Contains(_scene.Hero))
                    nextWorld.Objects.Add(_scene.Hero);
                _scene.SetWorldInternal(nextWorld);

                // The local PlayerObject survives map changes, therefore the server does not have
                // to resend slot 8. Explicitly restore the helper from the current equipment state
                // and reset its world-local spawn/interpolation state for the destination map.
                await _scene.Hero.RestoreEquippedHelperAfterWorldChangeAsync();

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.ImportPlayers",
                    MainThreadDispatcher.WorkPriority.High);
                CheckDestination();
                _loadingScreen.Progress = 0.45f;
                await (_scopeImportController?.ImportPendingRemotePlayersAsync() ?? Task.CompletedTask);
                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.ImportNpcs",
                    MainThreadDispatcher.WorkPriority.High);
                CheckDestination();
                await (_scopeImportController?.ImportPendingNpcsMonstersAsync() ?? Task.CompletedTask);
                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.ImportDrops",
                    MainThreadDispatcher.WorkPriority.High);
                CheckDestination();
                await (_scopeImportController?.ImportPendingDroppedItemsAsync() ?? Task.CompletedTask);

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.PrepareResources",
                    MainThreadDispatcher.WorkPriority.Critical);
                CheckDestination();
                await nextWorld.PrepareInitialRenderResourcesAsync(
                    $"MapChange.{worldType.Name}.PrewarmModel");
                if (!MuGame.IsMainThread)
                    await MuGame.YieldToNextFrameAsync($"MapChange.{worldType.Name}.PrepareHeroBuffers");
                CheckDestination();
                _scene.Hero.PrepareRenderResourcesForFirstFrame();

                _loadingScreen.Progress = 0.7f;
                await _scene.QueueWorldActivationAfterLoadingFrame(() =>
                {
                    CheckDestination();
                    GameScene.EnsureWorldReady(nextWorld);
                    // Re-sample the destination terrain at the exact activation point. This
                    // also updates the camera target before the first visible gameplay frame.
                    _scene.Hero.SnapToTerrainHeight();
                    _scene.Hero.Hidden = false;
                    nextWorld.PrepareInitialVisibilitySnapshot();
                    nextWorld.Visible = true;
                    CharacterSpawnEffect.Start(_scene.Hero);
                    if (request?.WasTeleporting == true)
                        TeleportSparkEffect.Spawn(nextWorld, _scene.Hero.WorldPosition.Translation, _scene.Hero);
                }, $"MapChange.{worldType.Name}.Activate", cleanupLoadingUi: false);

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.DisposePrevious",
                    MainThreadDispatcher.WorkPriority.High);

                CheckDestination();
                if (previousWorld != null)
                {
                    DisposeDetachedWorld(previousWorld);
                    previousWorld = null;
                }
                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.NotifyReady",
                    MainThreadDispatcher.WorkPriority.High);

                if (!IsCurrent())
                    return;
                GameScene.EnsureWorldReady(nextWorld);
                _loadingScreen.Progress = 0.95f;
                if (request != null)
                    await MuGame.Network.SendClientReadyAfterMapChangeAsync(request);

                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.Finalize",
                    MainThreadDispatcher.WorkPriority.Critical);

                if (!IsCurrent())
                    return;
                nextWorld.PrepareInitialVisibilitySnapshot();
                _scene.ScheduleMapNameUpdateNextFrame($"MapChange.{worldType.Name}.UpdateMapName");
                _ = _scene.RefreshMiniMapAsync();
                MuGame.ResetFramePerformanceWindow($"world {nextWorld.WorldIndex} ready");
                _logger?.LogDebug("GameScene.ChangeMap<{World}>: ChangeMap completed.", worldType.Name);

                // Break the nested async continuation chain before the cleanup/final caller
                // continuations can run inside MapChange.*.Finalize.
                await Task.Yield();
            }
            catch (Exception ex)
            {
                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.Rollback",
                    MainThreadDispatcher.WorkPriority.Critical);

                if (!ReferenceEquals(MuGame.Instance?.ActiveScene, _scene) || _scene.Status == GameControlStatus.Disposed)
                    throw;

                if (request != null && IsCurrent())
                    _scene.ReportWorldLoadFailure(ex);

                if (previousWorld != null)
                {
                    // The previous world is still alive, so a complete rollback is safe even
                    // when the replacement had already been published for one loading frame.
                    if (nextWorld != null && !ReferenceEquals(nextWorld, previousWorld))
                    {
                        nextWorld.Objects.Remove(_scene.Hero);
                        DisposeDetachedWorld(nextWorld);
                        nextWorld = null;
                    }

                    _scene.SetWorldInternal(previousWorld);
                    if (previousWorld is WalkableWorldControl previousWalkable)
                        previousWalkable.Walker = _scene.Hero;

                    _scene.Hero.SetServerLocation(previousLocation, previousDirection);
                    _scene.Hero.World = previousWorld;
                    _scene.Hero.SnapToTerrainHeight();
                    if (!previousWorld.Objects.Contains(_scene.Hero))
                        previousWorld.Objects.Add(_scene.Hero);

                    Camera.Instance.ApplyState(previousCamera);
                    _scene.Hero.Hidden = false;
                    previousWorld.PrepareInitialVisibilitySnapshot();
                    previousWorld.Visible = true;
                    previousWorld.AudioSuppressed = false;
                    previousWorld.ApplyWorldAudio();
                }
                else if (nextWorld != null)
                {
                    // The old world was already disposed. Keep the initialized replacement
                    // attached instead of leaving the scene without a valid WorldControl.
                    _scene.SetWorldInternal(nextWorld);
                    nextWorld.Visible = true;
                    _scene.Hero.Hidden = false;
                }

                throw;
            }
            finally
            {
                await MuGame.YieldToNextFrameAsync(
                    $"MapChange.{worldType.Name}.Cleanup",
                    MainThreadDispatcher.WorkPriority.Critical);

                _isChangingWorld = false;
                if (_scene.Status != GameControlStatus.Disposed)
                {
                    DisposeLoadingScreen();
                    if (_loadingView != null)
                        _loadingView.Visible = false;
                    _hud.Visible = true;
                }
            }
        }

        public void UpdateMapName()
        {
            if (string.IsNullOrEmpty(_scene.World?.Name))
                return;

            if (_currentMapNameControl == null)
            {
                _currentMapNameControl = new MapNameControl();
                _scene.Controls.Add(_currentMapNameControl);
            }

            _currentMapNameControl.ShowMapName(_scene.World.Name);
            _currentMapNameControl.BringToFront();
            _chatLog?.BringToFront();
            _chatInput?.BringToFront();
            _mapListControl?.BringToFront();
            _debugPanel?.BringToFront();
            _cursor?.BringToFront();
        }
    }
}
