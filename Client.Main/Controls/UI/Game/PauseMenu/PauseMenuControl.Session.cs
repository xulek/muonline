using System;
using System.Linq;
using System.Threading.Tasks;
using Client.Main.Core.Client;
using Client.Main.Networking;
using Client.Main.Scenes;
using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets; // LogOutType

namespace Client.Main.Controls.UI.Game.PauseMenu
{
    // Session flows started from the game menu: back to character select, back to server select, exit.
    public partial class PauseMenuControl
    {
        private readonly ILogger _logger = MuGame.AppLoggerFactory?.CreateLogger<PauseMenuControl>();
        private EventHandler<System.Collections.Generic.List<(string Name, CharacterClassNumber Class, ushort Level, byte[] Appearance)>> _characterListHandler;
        private EventHandler<LogOutType> _logoutResponseHandler;
        private bool _returnInProgress;
        private bool _exitInProgress;

        private bool IsBusy => _returnInProgress || _exitInProgress;

        internal async Task ReturnToCharacterSelectAsync()
        {
            if (IsBusy) return;
            _returnInProgress = true;
            try
            {
                CharacterSelectClicked?.Invoke(this, EventArgs.Empty);
                await HandleReturnToCharacterSelectAsync();
            }
            finally
            {
                _returnInProgress = false;
            }
        }

        private async Task ExitAsync()
        {
            if (_exitInProgress) return;
            _exitInProgress = true;
            try
            {
                ExitClicked?.Invoke(this, EventArgs.Empty);
                await HandleExitAsync();
            }
            finally
            {
                _exitInProgress = false;
            }
        }

        private async Task HandleReturnToCharacterSelectAsync()
        {
            if (MuGame.Instance?.ActiveScene is not GameScene scene || !ReferenceEquals(scene.PauseMenu, this))
                return;

            var net = MuGame.Network;
            bool IsCurrent() => ReferenceEquals(MuGame.Instance?.ActiveScene, scene) && ReferenceEquals(MuGame.Network, net);

            void ReturnToLogin()
            {
                if (net?.IsConnected == true)
                    _ = net.DisconnectSessionAsync();
                MuGame.Instance.ChangeScene(new LoginScene());
            }

            try
            {
                Visible = false;
                CloseSettings();

                // Close NPC/Vault before switching
                try
                {
                    NpcShopControl.Instance.Visible = false;
                    VaultControl.Instance.Visible = false;
                    var svc = MuGame.Network?.GetCharacterService();
                    if (svc != null)
                        _ = svc.SendCloseNpcRequestAsync();
                    MuGame.Network?.GetCharacterState()?.ClearShopItems();
                }
                catch { }

                if (net == null || !net.IsConnected)
                {
                    MuGame.Instance.ChangeScene(new LoginScene());
                    return;
                }

                UnsubscribeCharacterListHandler(net);
                UnsubscribeLogoutHandler(net);

                var characterListTcs = new TaskCompletionSource<System.Collections.Generic.List<(string Name, CharacterClassNumber Class, ushort Level, byte[] Appearance)>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _characterListHandler = (_, list) => characterListTcs.TrySetResult(list);
                net.CharacterListReceived += _characterListHandler;

                var logoutTcs = new TaskCompletionSource<LogOutType>(TaskCreationOptions.RunContinuationsAsynchronously);
                _logoutResponseHandler = (_, type) => logoutTcs.TrySetResult(type);
                net.LogoutResponseReceived += _logoutResponseHandler;

                _logger?.LogInformation("PauseMenu: Sending logout request (BackToCharacterSelection). Current state: {State}", net.CurrentState);
                // A failed map confirmation can still hold the transport lock. Include the
                // logout write in the response timeout so the recovery screen remains usable.
                var sending = net.GetCharacterService().SendLogoutRequestAsync(LogOutType.BackToCharacterSelection);
                await Task.WhenAny(logoutTcs.Task, Task.Delay(6000));
                await MuGame.YieldToNextFrameAsync("PauseMenu.CharacterSelect.Logout");
                if (!IsCurrent())
                    return;

                if (!logoutTcs.Task.IsCompletedSuccessfully)
                {
                    _logger?.LogWarning("Logout response timed out.");
                    if (scene.WorldLoadFailed || !sending.IsCompleted || !net.IsConnected || net.CurrentState != ClientConnectionState.InGame)
                        ReturnToLogin();
                    else
                        Visible = true;
                    return;
                }

                var logoutResult = await logoutTcs.Task;
                if (logoutResult != LogOutType.BackToCharacterSelection)
                {
                    _logger?.LogInformation("Logout returned type {Type}; aborting character selection flow.", logoutResult);

                    if (logoutResult == LogOutType.BackToServerSelection)
                    {
                        MuGame.Instance.ChangeScene(new LoginScene());
                    }
                    else
                    {
                        Visible = true;
                    }
                    return;
                }

                // Wait for the refreshed character list which is requested after logout response.
                await Task.WhenAny(characterListTcs.Task, Task.Delay(6000));
                await MuGame.YieldToNextFrameAsync("PauseMenu.CharacterSelect.Roster");
                if (!IsCurrent())
                    return;
                if (!net.IsConnected || net.CurrentState != ClientConnectionState.ConnectedToGameServer)
                {
                    if (!net.IsConnected)
                        ReturnToLogin();
                    return;
                }

                if (characterListTcs.Task.IsCompletedSuccessfully)
                    MuGame.Instance.ChangeScene(new SelectCharacterScene(await characterListTcs.Task, net));
                else if (net.GetCachedCharacterList() is { Count: > 0 } cached)
                {
                    _logger?.LogWarning("Using cached character list after logout timeout.");
                    MuGame.Instance.ChangeScene(new SelectCharacterScene(cached.ToList(), net));
                }
                else
                    ReturnToLogin();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error while returning to character select");
                if (IsCurrent())
                {
                    if (scene.WorldLoadFailed || net?.CurrentState != ClientConnectionState.InGame)
                        ReturnToLogin();
                    else
                        Visible = true;
                }
            }
            finally
            {
                UnsubscribeLogoutHandler(net);
                UnsubscribeCharacterListHandler(net);
            }
        }

        private async Task HandleReturnToServerSelectAsync()
        {
            var scene = MuGame.Instance.ActiveScene;
            try
            {
                Visible = false;
                CloseSettings();

                // Close NPC/Vault before switching
                try
                {
                    NpcShopControl.Instance.Visible = false;
                    VaultControl.Instance.Visible = false;
                    var svc = MuGame.Network?.GetCharacterService();
                    if (svc != null)
                        _ = svc.SendCloseNpcRequestAsync();
                    MuGame.Network?.GetCharacterState()?.ClearShopItems();
                }
                catch { }

                var net = MuGame.Network;
                if (net == null || !net.IsConnected)
                {
                    MuGame.Instance.ChangeScene(new LoginScene());
                    return;
                }

                UnsubscribeCharacterListHandler(net);
                UnsubscribeLogoutHandler(net);

                var logoutTcs = new TaskCompletionSource<LogOutType>(TaskCreationOptions.RunContinuationsAsynchronously);
                void LogoutHandler(object sender, LogOutType type)
                {
                    logoutTcs.TrySetResult(type);
                }
                _logoutResponseHandler = LogoutHandler;
                net.LogoutResponseReceived += _logoutResponseHandler;

                _logger?.LogInformation("PauseMenu: Sending logout request (BackToServerSelection). Current state: {State}", net.CurrentState);
                await net.GetCharacterService().SendLogoutRequestAsync(LogOutType.BackToServerSelection);

                var completed = await Task.WhenAny(logoutTcs.Task, Task.Delay(6000));
                if (completed != logoutTcs.Task)
                {
                    _logger?.LogWarning("Logout response timed out. Staying in game.");
                    UnsubscribeLogoutHandler(net);
                    Visible = true;
                    return;
                }

                var logoutResult = await logoutTcs.Task;
                UnsubscribeLogoutHandler(net);

                if (logoutResult != LogOutType.BackToServerSelection)
                {
                    _logger?.LogInformation("Logout returned type {Type}; keeping player in current scene.", logoutResult);
                    Visible = true;
                    return;
                }

                // LoginScene owns the next connection once it can display a connection error.
                await MuGame.YieldToNextFrameAsync("PauseMenu.ReturnToServerSelection");
                if (ReferenceEquals(MuGame.Instance.ActiveScene, scene))
                    MuGame.Instance.ChangeScene(new LoginScene());
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error while returning to server select");
                await MuGame.YieldToNextFrameAsync("PauseMenu.ReturnToServerSelectionFailed");
                if (ReferenceEquals(MuGame.Instance.ActiveScene, scene))
                    MuGame.Instance.ChangeScene(new LoginScene());
            }
        }

        private async Task HandleExitAsync()
        {
            try
            {
                Visible = false;
                CloseSettings();

                var net = MuGame.Network;
                if (net != null && net.IsConnected)
                {
                    UnsubscribeLogoutHandler(net);

                    var logoutTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void LogoutHandler(object sender, LogOutType type)
                    {
                        if (type == LogOutType.CloseGame)
                        {
                            logoutTcs.TrySetResult(true);
                        }
                    }

                    _logoutResponseHandler = LogoutHandler;
                    net.LogoutResponseReceived += _logoutResponseHandler;

                    _logger?.LogInformation("PauseMenu: Sending logout request (CloseGame). Current state: {State}", net.CurrentState);
                    try
                    {
                        await net.GetCharacterService().SendLogoutRequestAsync(LogOutType.CloseGame);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "PauseMenu: Logout request (CloseGame) failed, proceeding with local shutdown.");
                        logoutTcs.TrySetResult(false);
                    }

                    await Task.WhenAny(logoutTcs.Task, Task.Delay(3000));

                    UnsubscribeLogoutHandler(net);
                }

                MuGame.ScheduleOnMainThread(() =>
                {
#if !IOS
                    MuGame.Instance.Exit();
#endif
                });
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "PauseMenu: Error while exiting the game. Forcing shutdown.");
#if !IOS
                MuGame.ScheduleOnMainThread(() => MuGame.Instance.Exit());
#endif
            }
        }

        public override void Dispose()
        {
            try
            {
                var net = MuGame.Network;
                UnsubscribeCharacterListHandler(net);
                UnsubscribeLogoutHandler(net);
            }
            finally
            {
                base.Dispose();
            }
        }

        internal void HandleServerLogout(object sender, LogOutType type)
        {
            if (type != LogOutType.BackToCharacterSelection || sender is not NetworkManager net ||
                _characterListHandler != null)
                return;

            _characterListHandler = (_, list) =>
            {
                UnsubscribeCharacterListHandler(net);
                if (MuGame.Instance?.ActiveScene is GameScene gameScene && ReferenceEquals(gameScene.PauseMenu, this))
                    MuGame.Instance.ChangeScene(new SelectCharacterScene(list, net));
            };
            net.CharacterListReceived += _characterListHandler;
        }

        private void UnsubscribeCharacterListHandler(NetworkManager net)
        {
            if (net != null && _characterListHandler != null)
            {
                try { net.CharacterListReceived -= _characterListHandler; } catch { }
            }
            _characterListHandler = null;
        }

        private void UnsubscribeLogoutHandler(NetworkManager net)
        {
            if (net != null && _logoutResponseHandler != null)
            {
                try { net.LogoutResponseReceived -= _logoutResponseHandler; } catch { }
            }
            _logoutResponseHandler = null;
        }
    }
}
