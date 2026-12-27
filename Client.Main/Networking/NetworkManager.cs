using Client.Main.Configuration;
using Client.Main.Controllers;
using Client.Main.Controls;
using Client.Main.Core.Client;
using Client.Main.Core.Client.CashShop;
using Client.Main.Core.Models;
using Client.Main.Networking.PacketHandling;
using Client.Main.Networking.Services;
using Client.Main.Scenes;
using Client.Main.Worlds;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;
using MUnique.OpenMU.Network;
using MUnique.OpenMU.Network.Packets; // For CharacterClassNumber
using MUnique.OpenMU.Network.Packets.ServerToClient;
using MUnique.OpenMU.Network.SimpleModulus;
using MUnique.OpenMU.Network.Xor;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Client.Main.Networking
{
    public sealed class NetworkManager : IAsyncDisposable
    {
        // Fields
        private static readonly SimpleModulusKeys EncryptKeys = PipelinedSimpleModulusEncryptor.DefaultClientKey;
        private static readonly SimpleModulusKeys DecryptKeys = PipelinedSimpleModulusDecryptor.DefaultClientKey;
        private static readonly byte[] Xor3Keys = DefaultKeys.Xor3Keys;
        private const int ClientVersionLength = 5;
        private const int ClientSerialLength = 16;

        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger<NetworkManager> _logger;
        private readonly MuOnlineSettings _settings;
        private readonly ConnectionManager _connectionManager;
        private readonly PacketRouter _packetRouter;
        private readonly LoginService _loginService;
        private readonly CharacterService _characterService;
        private readonly ConnectServerService _connectServerService;
        private readonly CharacterState _characterState;
        private readonly PartyManager _partyManager;
        private readonly GuildManager _guildManager;
        private readonly GensManager _gensManager = new();
        private readonly CashShopManager _cashShopManager = new();
        private readonly CashShopService _cashShopService;
        private readonly CastleSiegeManager _castleSiegeManager = new();
        private readonly CastleSiegeService _castleSiegeService;
        private readonly FriendManager _friendManager;
        private readonly ScopeManager _scopeManager;
        private readonly Dictionary<byte, byte> _serverDirectionMap;
        private string _selectedCharacterNameForLogin = string.Empty;
        private readonly Ping _pingSender = new Ping();

        private volatile ClientConnectionState _currentState = ClientConnectionState.Initial;
        private readonly object _loginSync = new();
        private long _connectServerAttempt;
        private long _characterSelectionAttempt;
        private bool _loginAccepted;
        private List<ServerInfo> _serverList = new();
        private List<(string Name, CharacterClassNumber Class, ushort Level, byte[] Appearance)> _lastCharacterList;
        // Legacy lists carry no permissions. Season 6 sends a full mask, including zero.
        internal volatile CharacterCreationUnlockFlags CreationUnlocks = AllCreationUnlocks;
        private const CharacterCreationUnlockFlags AllCreationUnlocks =
            CharacterCreationUnlockFlags.Summoner | CharacterCreationUnlockFlags.DarkLord |
            CharacterCreationUnlockFlags.MagicGladiator | CharacterCreationUnlockFlags.RageFighter;
        private CancellationTokenSource _managerCts;
        private CancellationTokenSource _mapReadySession;

        private string _currentHost = string.Empty; // Host of current connection
        private int _currentPort; // Port of current connection

        // Events
        public event EventHandler<ClientConnectionState> ConnectionStateChanged;
        public event EventHandler<List<ServerInfo>> ServerListReceived;
        public event EventHandler<string> ErrorOccurred;
        public event EventHandler<List<(string Name, CharacterClassNumber Class, ushort Level, byte[] Appearance)>> CharacterListReceived;
        public event EventHandler LoginSuccess;
        public event EventHandler EnteredGame;
        public event EventHandler<LoginResponse.LoginResult> LoginFailed;
        public event EventHandler<LogOutType> LogoutResponseReceived;

        // Properties
        public ClientConnectionState CurrentState => _currentState;
        public bool IsConnected => _connectionManager.IsConnected;
        public CharacterState GetCharacterState() => _characterState;
        public QuestLog GetQuestLog() => _packetRouter.QuestLog;
        public void UpdateBuffs() => _packetRouter.UpdateBuffs();
        public BuffManager GetBuffManager() => _packetRouter.BuffManager;
        public Task SendClientReadyAfterMapChangeAsync() => SendClientReadyAfterMapChangeAsync(null);

        internal Task SendClientReadyAfterMapChangeAsync(RespawnRequest request)
        {
            lock (_loginSync)
            {
                if (request != null && (!IsCurrentRespawn(request) || _currentState == ClientConnectionState.Initial))
                    return Task.CompletedTask;

                _mapReadySession ??= CancellationTokenSource.CreateLinkedTokenSource(_managerCts.Token);
                return _characterService.SendClientReadyAfterMapChangeAsync(_mapReadySession.Token);
            }
        }

        public CharacterService GetCharacterService() => _characterService;

        internal async Task RequestChatCommandsAsync()
        {
            if (!IsConnected || _currentState < ClientConnectionState.InGame || TargetVersion != TargetProtocolVersion.Season6)
                return;

            try
            {
                var connection = _connectionManager.Connection;
                await connection.SendAsync(() =>
                {
                    // OpenMU ChatCommandListRequest (C1 F5 00) has no payload.
                    var packet = connection.Output.GetSpan(4);
                    packet[0] = 0xC1;
                    packet[1] = 4;
                    packet[2] = 0xF5;
                    packet[3] = 0;
                    return 4;
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to load the chat command list.");
            }
        }

        public ScopeManager GetScopeManager() => _scopeManager;
        public PartyManager GetPartyManager() => _partyManager;
        public GuildManager GetGuildManager() => _guildManager;
        public GensManager GetGensManager() => _gensManager;
        public CashShopManager GetCashShopManager() => _cashShopManager;
        public CashShopService GetCashShopService() => _cashShopService;
        public CastleSiegeManager GetCastleSiegeManager() => _castleSiegeManager;
        public CastleSiegeService GetCastleSiegeService() => _castleSiegeService;

        /// <summary>Diagnostics only (offline stress scenes): routes a server packet as if it was received.</summary>
        internal Task InjectPacketForDiagnosticsAsync(byte[] packet)
        {
            _packetRouter.SetRoutingMode(false);
            return _packetRouter.RoutePacketAsync(new System.Buffers.ReadOnlySequence<byte>(packet));
        }
        public FriendManager GetFriendManager() => _friendManager;
        public TargetProtocolVersion TargetVersion => _packetRouter.TargetVersion;
        public string CurrentHost => _currentHost;
        public int CurrentPort => _currentPort;
        public IReadOnlyList<(string Name, CharacterClassNumber Class, ushort Level, byte[] Appearance)> GetCachedCharacterList()
            => _lastCharacterList is { } characters ? new List<(string, CharacterClassNumber, ushort, byte[])>(characters) : Array.Empty<(string, CharacterClassNumber, ushort, byte[])>();

        // Constructors
        public NetworkManager(ILoggerFactory loggerFactory, MuOnlineSettings settings, CharacterState characterState, ScopeManager scopeManager)
        {
            _loggerFactory = loggerFactory;
            _logger = loggerFactory.CreateLogger<NetworkManager>();
            _settings = settings;
            _characterState = characterState;
            _scopeManager = scopeManager;
            _partyManager = new PartyManager(_loggerFactory);
            _guildManager = new GuildManager(_loggerFactory);
            _friendManager = new FriendManager(_loggerFactory);
            _scopeManager.GuildManager = _guildManager;

            var clientVersionBytes = BuildClientVersionBytes(settings.ClientVersion, _logger);
            var clientSerialBytes = BuildClientSerialBytes(settings.ClientSerial, _logger);
            var targetVersion = System.Enum.Parse<TargetProtocolVersion>(settings.ProtocolVersion, ignoreCase: true);

            _connectionManager = new ConnectionManager(loggerFactory, EncryptKeys, DecryptKeys);
            _cashShopService = new CashShopService(_connectionManager, loggerFactory.CreateLogger<CashShopService>());
            _castleSiegeService = new CastleSiegeService(_connectionManager, loggerFactory.CreateLogger<CastleSiegeService>());

            _loginService = new LoginService(_connectionManager, _loggerFactory.CreateLogger<LoginService>(), clientVersionBytes, clientSerialBytes, Xor3Keys);
            _characterService = new CharacterService(_connectionManager, _loggerFactory.CreateLogger<CharacterService>(), _characterState)
            {
                UseLegacyChatRoomInvitationFormat = settings.UseLegacyChatRoomInvitationFormat,
                // OpenMU maps 2.04d to season 106, episode 3. The 1.04d client uses fixed items.
                UseExtendedItemFormat = targetVersion == TargetProtocolVersion.Season6 &&
                                        clientVersionBytes.AsSpan().SequenceEqual("20404"u8)
            };
            _connectServerService = new ConnectServerService(_connectionManager, _loggerFactory.CreateLogger<ConnectServerService>());

            _packetRouter = new PacketRouter(loggerFactory, _characterService, _loginService, targetVersion, this, _characterState, _scopeManager, _partyManager, _settings);

            _managerCts = new CancellationTokenSource();

            _serverDirectionMap = settings.DirectionMap?.ToDictionary(kv => Convert.ToByte(kv.Key), kv => kv.Value)
                                  ?? new Dictionary<byte, byte>();
        }

        // Public Methods
        public IReadOnlyDictionary<byte, byte> GetDirectionMap()
        {
            return _serverDirectionMap;
        }

        /// <summary>
        /// Sends a public chat message (including party, guild, gens with prefixes) to the server.
        /// </summary>
        /// <param name="message">The message content, potentially including prefixes like ~, @, $.</param>
        public async Task SendPublicChatMessageAsync(string message)
        {
            if (!IsConnected || _currentState < ClientConnectionState.InGame)
            {
                _logger.LogWarning("Cannot send public chat message, not connected or not in game. State: {State}", _currentState);
                return;
            }

            string characterName = _characterState.Name ?? "Unknown";
            if (characterName == "???" || characterName == "Unknown")
            {
                _logger.LogWarning("Cannot send public chat message, character name not available yet.");
                OnErrorOccurred("Cannot send chat message: Character data not loaded.");
                return;
            }

            _logger.LogInformation("✉️ Sending Public Chat: '{Message}'", message);
            try
            {
                await _connectionManager.Connection.SendAsync(() =>
                    PacketBuilder.BuildPublicChatMessagePacket(_connectionManager.Connection.Output, characterName, message)
                );
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error sending public chat message.");
                OnErrorOccurred("Error sending chat message.");
            }
        }

        /// <summary>
        /// Sends a whisper message to the specified receiver.
        /// </summary>
        /// <param name="receiver">The name of the character to receive the whisper.</param>
        /// <param name="message">The message content.</param>
        public async Task SendWhisperMessageAsync(string receiver, string message)
        {
            if (!IsConnected || _currentState < ClientConnectionState.InGame)
            {
                _logger.LogWarning("Cannot send whisper message, not connected or not in game. State: {State}", _currentState);
                return;
            }

            _logger.LogInformation("Sending Whisper to '{Receiver}': '{Message}'", receiver, message);
            try
            {
                await _connectionManager.Connection.SendAsync(() =>
                   PacketBuilder.BuildWhisperMessagePacket(_connectionManager.Connection.Output, receiver, message)
               );
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error sending whisper message to {Receiver}.", receiver);
                OnErrorOccurred($"Error sending whisper to {receiver}.");
            }
        }

        /// <summary>
        /// Gets a read-only view of the currently cached server list.
        /// </summary>
        /// <returns>A read-only list of ServerInfo objects.</returns>
        public IReadOnlyList<ServerInfo> GetCachedServerList()
        {
            // Return a copy or ReadOnly view to prevent external modification.
            // ToList() creates a new list (a copy).
            // Or use ReadOnlyCollection for a more efficient read-only view:
            return new ReadOnlyCollection<ServerInfo>(_serverList);
        }

        public Task<bool> SendWalkRequestAsync(byte startX, byte startY, byte[] path)
            => _characterService.SendWalkRequestAsync(startX, startY, path);

        public Task SendInstantMoveRequestAsync(byte x, byte y)
            => _characterService.SendInstantMoveRequestAsync(x, y);

        public Task SendHitRequestAsync(ushort targetId, byte attackAnimation, byte lookingDirection)
            => _characterService.SendHitRequestAsync(targetId, attackAnimation, lookingDirection);

        /// <summary>
        /// Sends a warp command request to the server.
        /// </summary>
        /// <param name="warpInfoIndex">The index of the warp destination.</param>
        /// <param name="commandKey">Optional command key, if required by the server (default is 0).</param>
        public async Task SendWarpRequestAsync(ushort warpInfoIndex, uint commandKey = 0)
        {
            if (!IsConnected || _currentState < ClientConnectionState.InGame)
            {
                _logger.LogWarning("Cannot send warp request, not connected or not in game. State: {State}", _currentState);
                OnErrorOccurred("Cannot warp: Not in game.");
                return;
            }

            await _characterService.SendWarpCommandRequestAsync(warpInfoIndex, commandKey);
        }

        public Task ConnectToConnectServerAsync()
        {
            lock (_loginSync)
            {
                if (_managerCts.IsCancellationRequested || _connectionManager.IsConnected)
                    return Task.CompletedTask;

                _serverList = new();
                return ConnectToServerAsync(_settings.ConnectServerHost, _settings.ConnectServerPort, gameServer: false);
            }
        }

        // Start under _loginSync so the transport and its callbacks always belong to the same attempt.
        private async Task ConnectToServerAsync(string host, int port, bool gameServer)
        {
            long attempt = ++_connectServerAttempt;
            var cancellationToken = _managerCts.Token;
            UpdateState(gameServer ? ClientConnectionState.ConnectingToGameServer : ClientConnectionState.ConnectingToConnectServer);
            _packetRouter.SetRoutingMode(!gameServer);
            bool connected = await _connectionManager.ConnectAsync(host, port, gameServer, cancellationToken);
            lock (_loginSync)
            {
                if (attempt != _connectServerAttempt || cancellationToken.IsCancellationRequested)
                    return;
                if (!connected)
                {
                    OnErrorOccurred($"Connection to {(gameServer ? "Game" : "Connect")} Server {host}:{port} failed.");
                    UpdateState(ClientConnectionState.Disconnected);
                    return;
                }

                _currentHost = host;
                _currentPort = port;
                var connection = _connectionManager.Connection;
                connection.PacketReceived += packet => HandlePacketAsync(attempt, packet);
                connection.Disconnected += () => HandleDisconnectAsync(attempt);
                _connectionManager.StartReceiving(cancellationToken);
            }
        }

        /// <summary>
        /// Disconnects any existing Connect Server connection and reconnects using the current settings.
        /// Useful when host/port are changed at runtime (e.g., from UI).
        /// </summary>
        public async Task ForceReconnectToConnectServerAsync()
        {
            _logger.LogInformation("Force reconnecting to Connect Server {Host}:{Port}", _settings.ConnectServerHost, _settings.ConnectServerPort);

            long attempt;
            Task disconnecting;
            lock (_loginSync)
            {
                if (_managerCts.IsCancellationRequested)
                    return;
                attempt = ++_connectServerAttempt;
                disconnecting = _connectionManager.DisconnectAsync();
                if (_currentState != ClientConnectionState.Disconnected)
                    _ = _packetRouter.OnDisconnected();
                UpdateState(ClientConnectionState.ConnectingToConnectServer);
            }
            try
            {
                await disconnecting;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error disconnecting before reconnect.");
            }

            Task reconnecting;
            lock (_loginSync)
            {
                if (attempt != _connectServerAttempt || _managerCts.IsCancellationRequested)
                    return;
                reconnecting = ConnectToConnectServerAsync();
            }
            await reconnecting;
        }

        /// <summary>
        /// Updates the connect server host/port used for subsequent connections.
        /// </summary>
        public void UpdateConnectServerSettings(string host, int port)
        {
            if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
            {
                _logger.LogWarning("Ignoring invalid connect server settings: {Host}:{Port}", host, port);
                return;
            }

            _logger.LogInformation("Applying connect server settings: {Host}:{Port}", host, port);
            lock (_loginSync)
            {
                _settings.ConnectServerHost = host;
                _settings.ConnectServerPort = port;
            }
        }

        public Task RequestServerListAsync() => RequestServerListAsync(initiatedByUi: true);

        public Task RequestServerListAsync(bool initiatedByUi = false)
            => RequestServerDataAsync(null, initiatedByUi);

        public Task RequestGameServerConnectionAsync(ushort serverId) => RequestServerDataAsync(serverId, false);

        private async Task RequestServerDataAsync(ushort? serverId, bool initiatedByUi)
        {
            long attempt;
            Task<bool> sending;
            var pending = serverId.HasValue ? ClientConnectionState.RequestingConnectionInfo : ClientConnectionState.RequestingServerList;
            lock (_loginSync)
            {
                if (_currentState != ClientConnectionState.ReceivedServerList &&
                    (serverId.HasValue || _currentState != ClientConnectionState.ConnectedToConnectServer))
                {
                    if (initiatedByUi)
                        OnErrorOccurred($"Cannot request server list in state: {_currentState}");
                    return;
                }
                attempt = _connectServerAttempt;
                UpdateState(pending);
                sending = serverId.HasValue ? _connectServerService.RequestConnectionInfoAsync(serverId.Value)
                                            : _connectServerService.RequestServerListAsync();
            }

            bool retry = false;
            try
            {
                if (await sending)
                    return;
                retry = serverId.HasValue;
            }
            catch (Exception ex)
            {
                // An address reply has no server ID. Never reuse an ambiguous stream for another choice.
                _logger.LogError(ex, "Connect Server request may already have reached the server.");
            }
            lock (_loginSync)
            {
                if (attempt != _connectServerAttempt || _currentState != pending)
                    return;
                if (retry && IsConnected)
                    UpdateState(ClientConnectionState.ReceivedServerList);
                else
                    _ = DisconnectSessionAsync();
                OnErrorOccurred(serverId.HasValue ? "Could not request the game server address." : "Could not request the server list.");
            }
        }

        /// <summary>
        /// Sends a login request using the provided username and password.
        /// </summary>
        /// <param name="username">Username from UI.</param>
        /// <param name="password">Password from UI.</param>
        public async Task SendLoginRequestAsync(string username, string password)
        {
            long attempt;
            Task<bool> sending;
            lock (_loginSync)
            {
                if (_currentState == ClientConnectionState.Authenticating || _loginAccepted)
                    return;

                if (_currentState != ClientConnectionState.ConnectedToGameServer)
                {
                    OnErrorOccurred($"Cannot send login request in state: {_currentState}");
                    return;
                }

                UpdateState(ClientConnectionState.Authenticating);
                attempt = _connectServerAttempt;
                sending = _loginService.SendLoginRequestAsync(username, password);
            }

            if (!await sending)
            {
                lock (_loginSync)
                {
                    if (attempt == _connectServerAttempt)
                        ProcessLoginResponse(LoginResponse.LoginResult.ConnectionError);
                }
            }
        }

        public async Task<bool> SendSelectCharacterRequestAsync(string characterName)
        {
            long attempt;
            Task timeout;
            Task<bool> sending;
            using var writeCancellation = new CancellationTokenSource();
            lock (_loginSync)
            {
                if (_currentState != ClientConnectionState.ConnectedToGameServer || _managerCts.IsCancellationRequested ||
                    string.IsNullOrWhiteSpace(characterName))
                    return false;

                // Discard any party or effect updates that arrived while the character list was open.
                ClearPartyAndBuffs();
                attempt = ++_characterSelectionAttempt;
                _selectedCharacterNameForLogin = characterName;
                // The Season 6 CharacterInformation packet carries no level; take it from the character list.
                var listed = _lastCharacterList?.FirstOrDefault(c => c.Name == characterName);
                if (listed is { Level: > 0 } entry)
                    _characterState.Level = entry.Level;
                UpdateState(ClientConnectionState.SelectingCharacter);

                // Capture this transport before another connection can replace it.
                timeout = Task.Delay(TimeSpan.FromSeconds(15), _managerCts.Token);
                sending = SendSelectionAsync();
            }

            _ = WatchCharacterSelectionAsync(attempt, timeout);
            if (await Task.WhenAny(sending, timeout).ConfigureAwait(false) == sending)
                return await sending.ConfigureAwait(false);

            writeCancellation.Cancel();
            return false;

            async Task<bool> SendSelectionAsync()
            {
                bool written;
                try
                {
                    written = await _characterService.SelectCharacterAsync(characterName, writeCancellation.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Character selection may already have reached the server.");
                    lock (_loginSync)
                    {
                        if (attempt == _characterSelectionAttempt && _currentState == ClientConnectionState.SelectingCharacter)
                            _ = DisconnectSessionAsync();
                    }
                    return false;
                }

                lock (_loginSync)
                {
                    if (attempt != _characterSelectionAttempt || timeout.IsCompleted || _currentState != ClientConnectionState.SelectingCharacter)
                        return written && attempt == _characterSelectionAttempt && _currentState == ClientConnectionState.InGame;
                    if (written)
                        return true;

                    _selectedCharacterNameForLogin = string.Empty;
                    if (IsConnected)
                        UpdateState(ClientConnectionState.ConnectedToGameServer);
                    else
                        _ = DisconnectSessionAsync();
                    return false;
                }
            }
        }

        private async Task WatchCharacterSelectionAsync(long attempt, Task timeout)
        {
            try
            {
                await timeout.ConfigureAwait(false);
                lock (_loginSync)
                {
                    if (attempt != _characterSelectionAttempt || _currentState != ClientConnectionState.SelectingCharacter)
                        return;

                    // Replies carry no request ID. Detach this transport before another selection can start.
                    _logger.LogWarning("Character selection timed out. Returning to login.");
                    _ = DisconnectSessionAsync();
                }
            }
            catch (OperationCanceledException) when (timeout.IsCanceled)
            {
                // NetworkManager is shutting down.
            }
        }

        internal Task DisconnectSessionAsync()
        {
            lock (_loginSync)
            {
                if (_currentState == ClientConnectionState.Disconnected && !_connectionManager.IsConnected)
                    return Task.CompletedTask;
                ++_connectServerAttempt;
                var disconnecting = _connectionManager.DisconnectAsync();
                UpdateState(ClientConnectionState.Disconnected);
                _ = _packetRouter.OnDisconnected();
                return disconnecting;
            }
        }

        // Internal Methods
        internal sealed record RespawnRequest(ushort CharacterId, ushort MapId, byte Direction,
            bool WasTeleporting, bool RequiresWorldLoad)
        {
            // Until the hero is attached, position corrections belong to this destination.
            internal Vector2? PendingPosition { get; set; }
        }
        private readonly SemaphoreSlim _respawnLock = new(1, 1);
        private RespawnRequest _latestRespawn;
        internal bool HasPendingWorldChange => Volatile.Read(ref _latestRespawn) is { RequiresWorldLoad: true } request &&
            IsCurrentRespawn(request);

        // Offline sessions start in Initial. Reject delayed map packets after logout.
        internal bool CanProcessRespawn => _currentState is
            ClientConnectionState.Initial or ClientConnectionState.SelectingCharacter or ClientConnectionState.InGame;

        internal bool IsCurrentRespawn(RespawnRequest request) =>
            CanProcessRespawn && ReferenceEquals(Volatile.Read(ref _latestRespawn), request) &&
            _characterState.IsInGame && _characterState.Id == request.CharacterId && _characterState.MapId == request.MapId;

        // Return true only when the caller should also move the live model.
        internal bool UpdateHeroPosition(ushort id, byte x, byte y, long generation)
        {
            lock (_loginSync)
            {
                if (!CanProcessRespawn || id != _characterState.Id || generation != _scopeManager.CurrentWorldGeneration)
                    return false;

                _characterState.UpdatePosition(x, y);
                if (Volatile.Read(ref _latestRespawn) is { PendingPosition: not null } request && IsCurrentRespawn(request))
                {
                    request.PendingPosition = new Vector2(x, y);
                    return false;
                }
                return true;
            }
        }

        internal Vector2 TakeRespawnPosition(RespawnRequest request)
        {
            lock (_loginSync)
            {
                if (!IsCurrentRespawn(request) || request.PendingPosition is not { } position)
                    throw new OperationCanceledException("Map change superseded.");
                request.PendingPosition = null;
                return position;
            }
        }

        internal (ushort Id, ushort MapId, byte PositionX, byte PositionY, byte Direction) PrepareInitialWorld(
            string name, CharacterClassNumber characterClass, ushort level)
        {
            lock (_loginSync)
            {
                if (_currentState is not (ClientConnectionState.Initial or ClientConnectionState.InGame))
                    throw new InvalidOperationException("The character session ended while entering the world.");

                // Take the initial spawn and update the roster data under the same lock as
                // a redirect. Never write the old coordinates over a new server destination.
                var state = _characterState;
                state.UpdateCoreCharacterInfo(state.Id, name, characterClass, level, state.PositionX, state.PositionY, state.MapId);
                if (Volatile.Read(ref _latestRespawn) is { RequiresWorldLoad: true } pending && IsCurrentRespawn(pending))
                {
                    // This first load already uses the redirected map. Only its confirmation remains.
                    Volatile.Write(ref _latestRespawn, pending with { RequiresWorldLoad = false });
                }
                return (state.Id, state.MapId, state.PositionX, state.PositionY, state.Direction);
            }
        }

        internal void ProcessCharacterRespawn(ushort mapId, byte x, byte y, byte direction, bool wasTeleporting = false)
        {
            _logger.LogInformation(
                "ProcessCharacterRespawn: MapID={MapId}, X={X}, Y={Y}, Direction={Direction}",
                mapId,
                x,
                y,
                direction);

            RespawnRequest request;
            lock (_loginSync)
            {
                if (!CanProcessRespawn)
                    return;

                // A -> B -> A can cancel B before its scene is committed. A is nevertheless
                // a new server scope and must import its players, NPCs and items again.
                bool changedMap = _currentState == ClientConnectionState.InGame && _characterState.MapId != mapId;
                request = new RespawnRequest(_characterState.Id, mapId, direction, wasTeleporting, changedMap || HasPendingWorldChange)
                {
                    PendingPosition = new Vector2(x, y)
                };
                Volatile.Write(ref _latestRespawn, request);
                // A previous confirmation may still be waiting for the transport's output lock.
                CancelMapReadySession();
                _characterState.UpdateMap(mapId);
                _characterState.UpdatePosition(x, y);
                _characterState.UpdateDirection(direction);
                _characterState.IsInGame = true;

                if (changedMap)
                    _scopeManager?.OnServerMapChanged();

                if (_currentState == ClientConnectionState.SelectingCharacter)
                    return; // The selection scene enters the world from CharacterState.
            }

            MuGame.ScheduleOnMainThread(
                () => ProcessCharacterRespawnOnMainThreadAsync(request),
                MainThreadDispatcher.WorkPriority.Critical,
                "ProcessCharacterRespawn.Begin");
        }

        internal void ResumeDeferredRespawn()
        {
            // A warp can be received while the character selection screen is still active.
            // CharacterState supplies the spawn, but the server still needs the acknowledgement.
            if (Volatile.Read(ref _latestRespawn) is { } request)
                _ = ProcessCharacterRespawnOnMainThreadAsync(request);
        }

        private async Task ProcessCharacterRespawnOnMainThreadAsync(RespawnRequest request)
        {
            if (!IsCurrentRespawn(request))
                return;

            var game = MuGame.Instance;
            if (game?.ActiveScene is not GameScene scene)
            {
                if (game != null && game.ActiveScene is not SelectCharacterScene && _currentState == ClientConnectionState.InGame)
                    game.ChangeScene(new GameScene());
                return;
            }

            await _respawnLock.WaitAsync();
            try
            {
                // A newer server destination supersedes an unfinished one. Wait for the
                // current world to commit or roll back before touching the shared hero.
                do
                {
                    await MuGame.YieldToNextFrameAsync(
                        "ProcessCharacterRespawn.WaitForWorld",
                        MainThreadDispatcher.WorkPriority.Critical);
                    if (!IsCurrentRespawn(request) || !ReferenceEquals(MuGame.Instance?.ActiveScene, scene) || scene.WorldLoadFailed)
                        return;
                }
                while (scene.IsWorldTransitionInProgress);

                if (request.RequiresWorldLoad || scene.World is not WalkableWorldControl currentWorld || currentWorld.MapId != request.MapId)
                {
                    if (request.MapId > byte.MaxValue || !GameScene.MapWorldRegistry.TryGetValue((byte)request.MapId, out var worldType))
                        throw new InvalidOperationException($"Unknown map {request.MapId}.");
                    await scene.ChangeMap(worldType, request);
                    return;
                }

                GameScene.EnsureWorldReady(currentWorld);
                var hero = scene.Hero;
                hero.Reset();
                hero.SetServerLocation(TakeRespawnPosition(request), (Client.Main.Models.Direction)request.Direction);

                if (!ReferenceEquals(currentWorld.Walker, hero))
                    currentWorld.Walker = hero;

                if (!currentWorld.Objects.Contains(hero))
                    currentWorld.Objects.Add(hero);

                hero.SnapToTerrainHeight();
                hero.Hidden = false;
                if (!IsCurrentRespawn(request))
                    return;
                if (request.WasTeleporting)
                    Objects.Effects.TeleportSparkEffect.Spawn(currentWorld, hero.WorldPosition.Translation, hero);
                await SendClientReadyAfterMapChangeAsync(request);
                await MuGame.YieldToNextFrameAsync(
                    "ProcessCharacterRespawn.Finalize",
                    MainThreadDispatcher.WorkPriority.Critical);

                if (IsCurrentRespawn(request) && ReferenceEquals(MuGame.Instance?.ActiveScene, scene))
                    MuGame.ResetFramePerformanceWindow($"respawn map {request.MapId}");
            }
            catch (Exception ex)
            {
                await MuGame.YieldToNextFrameAsync("ProcessCharacterRespawn.Recover", MainThreadDispatcher.WorkPriority.Critical);
                if (!scene.WorldLoadFailed && IsCurrentRespawn(request) && ReferenceEquals(MuGame.Instance?.ActiveScene, scene))
                    scene.ReportWorldLoadFailure(ex);
            }
            finally
            {
                Interlocked.CompareExchange(ref _latestRespawn, null, request);
                _respawnLock.Release();
            }
        }

        internal void UpdateState(ClientConnectionState newState)
        {
            if (newState is ClientConnectionState.Disconnected or ClientConnectionState.ConnectingToGameServer or ClientConnectionState.ConnectingToConnectServer)
            {
                lock (_loginSync)
                {
                    _loginAccepted = false;
                    _selectedCharacterNameForLogin = string.Empty;
                    _lastCharacterList = null;
                    CreationUnlocks = AllCreationUnlocks;
                    _currentHost = string.Empty;
                    _currentPort = 0;
                    SetConnectionState(newState);
                }
                return;
            }

            SetConnectionState(newState);
        }

        private void SetConnectionState(ClientConnectionState newState)
        {
            if (_currentState != newState)
            {
                var oldState = _currentState;
                _logger.LogInformation(">>> UpdateState: Changing state from {OldState} to {NewState}", oldState, newState);
                _currentState = newState;
                _logger.LogInformation("=== UpdateState: _currentState is now {CurrentState}", _currentState);

                long attempt = _connectServerAttempt;
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (attempt != Volatile.Read(ref _connectServerAttempt))
                        return;
                    _logger.LogTrace("--- UpdateState: Raising ConnectionStateChanged event for state {NewState} on main thread.", newState);
                    try
                    {
                        ConnectionStateChanged?.Invoke(this, newState);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "--- UpdateState: Exception during ConnectionStateChanged event invocation for state {NewState}", newState);
                    }
                    _logger.LogTrace("<<< UpdateState: ConnectionStateChanged event raising scheduled/attempted on main thread.");
                });
            }
            else
            {
                _logger.LogTrace(">>> UpdateState: State {NewState} is the same as current. No change.", newState);
            }
        }

        internal void OnErrorOccurred(string message)
        {
            _logger.LogError("Network Error: {Message}", message);
            long attempt = Volatile.Read(ref _connectServerAttempt);
            MuGame.ScheduleOnMainThread(() =>
            {
                if (attempt == Volatile.Read(ref _connectServerAttempt))
                    ErrorOccurred?.Invoke(this, message);
            });
        }

        internal void ProcessCharacterList(List<(string Name, CharacterClassNumber Class, ushort Level, byte[] Appearance)> characters)
        {
            // A delayed roster refresh cannot override a selection. Logout explicitly reopens the roster.
            if (_currentState != ClientConnectionState.ConnectedToGameServer)
                return;
            long attempt = Volatile.Read(ref _connectServerAttempt);
            // Cache the last received list for potential fallback usage
            try { _lastCharacterList = characters?.Select(c => (c.Name, c.Class, c.Level, c.Appearance?.ToArray() ?? Array.Empty<byte>())).ToList() ?? new(); }
            catch { _lastCharacterList = characters ?? new(); }
            _logger.LogInformation(">>> ProcessCharacterList: Received list with {Count} characters. Raising event on UI thread...", characters?.Count ?? 0);
            MuGame.ScheduleOnMainThread(() =>
            {
                if (attempt != Volatile.Read(ref _connectServerAttempt) || _currentState != ClientConnectionState.ConnectedToGameServer)
                    return;
                _logger.LogTrace("--- ProcessCharacterList: Raising CharacterListReceived event on main thread.");
                try
                {
                    CharacterListReceived?.Invoke(this, characters ?? new());
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "--- ProcessCharacterList: Exception during CharacterListReceived event invocation.");
                }
                _logger.LogTrace("<<< ProcessCharacterList: CharacterListReceived event raising scheduled/attempted.");
            });
        }

        internal void ProcessHelloPacket()
        {
            if (_currentState != ClientConnectionState.ConnectingToConnectServer)
                return;
            _logger.LogInformation("Processing Hello packet. Updating state and requesting server list.");
            UpdateState(ClientConnectionState.ConnectedToConnectServer);
            _ = RequestServerListAsync(initiatedByUi: false);
        }

        internal void StoreServerList(List<ServerInfo> servers)
        {
            if (_currentState is not (ClientConnectionState.RequestingServerList or ClientConnectionState.ReceivedServerList))
                return;
            _serverList = servers ?? new List<ServerInfo>(); // Ensure it's not null
            var received = _serverList;
            UpdateState(ClientConnectionState.ReceivedServerList);
            _logger.LogInformation("Server list received ({Count} servers) and cached.", _serverList.Count);

            MuGame.ScheduleOnMainThread(() =>
            {
                if (ReferenceEquals(received, _serverList) && _currentState == ClientConnectionState.ReceivedServerList)
                    ServerListReceived?.Invoke(this, received.ToList());
            });
        }

        internal async Task SwitchToGameServer(string host, int port)
        {
            long attempt;
            Task disconnecting;
            lock (_loginSync)
            {
                if (_currentState != ClientConnectionState.RequestingConnectionInfo || _managerCts.IsCancellationRequested)
                    return;
                attempt = ++_connectServerAttempt;
                UpdateState(ClientConnectionState.ReceivedConnectionInfo);
                disconnecting = _connectionManager.DisconnectAsync();
            }
            try
            {
                await disconnecting;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error closing the Connect Server connection.");
            }

            Task connecting;
            lock (_loginSync)
            {
                if (attempt != _connectServerAttempt || _managerCts.IsCancellationRequested)
                    return;
                connecting = ConnectToServerAsync(host, port, gameServer: true);
            }
            await connecting;
        }

        internal void ProcessGameServerEntered()
        {
            _logger.LogInformation(">>> ProcessGameServerEntered: Received welcome packet. Calling UpdateState(ConnectedToGameServer)...");
            lock (_loginSync)
            {
                if (_currentState == ClientConnectionState.Authenticating || _loginAccepted)
                    return;
                UpdateState(ClientConnectionState.ConnectedToGameServer);
            }
            _logger.LogInformation("<<< ProcessGameServerEntered: UpdateState called.");
        }

        private void ProcessLoginSuccess()
        {
            _logger.LogInformation(">>> ProcessLoginSuccess: Login OK. Updating state back to ConnectedToGameServer and requesting character list...");
            // Change state back to allow character selection
            UpdateState(ClientConnectionState.ConnectedToGameServer);
            // Raise LoginSuccess event for UI
            long attempt = _connectServerAttempt;
            MuGame.ScheduleOnMainThread(() =>
            {
                if (attempt == Volatile.Read(ref _connectServerAttempt) && _loginAccepted)
                    LoginSuccess?.Invoke(this, EventArgs.Empty);
            });
            // Send character list request
            _ = _characterService.RequestCharacterListAsync();
            _logger.LogInformation("<<< ProcessLoginSuccess: State updated and CharacterList requested.");
        }

        internal void ProcessLoginResponse(LoginResponse.LoginResult result)
        {
            lock (_loginSync)
            {
                if (_currentState != ClientConnectionState.Authenticating)
                    return;

                if (result == LoginResponse.LoginResult.Okay)
                {
                    _loginAccepted = true;
                    ProcessLoginSuccess();
                    return;
                }

                string reasonString = result.ToString();
                _logger.LogError("Login failed: {ReasonString}", reasonString);
                OnErrorOccurred($"Login failed: {reasonString}");
                long attempt = _connectServerAttempt;
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (attempt != Volatile.Read(ref _connectServerAttempt) || _currentState != ClientConnectionState.ConnectedToGameServer || _loginAccepted)
                        return;
                    _logger.LogDebug("NetworkManager: Invoking LoginFailed event with reason: {ResultEnum} (Value: {ResultByte})", result, (byte)result);
                    LoginFailed?.Invoke(this, result);
                });
                UpdateState(ClientConnectionState.ConnectedToGameServer); // Allow retry
            }
        }

        internal async Task ProcessLogoutResponseAsync(LogOutType type)
        {
            _logger.LogInformation(">>> ProcessLogoutResponse: Received logout response type {Type}", type);
            if (type == LogOutType.BackToServerSelection)
            {
                _ = DisconnectSessionAsync();
                QueueLogoutResponse(type);
                return;
            }
            _characterState.IsInGame = false;
            _guildManager.Reset();
            _friendManager.Reset();
            ResetCharacterSession();

            switch (type)
            {
                case LogOutType.BackToCharacterSelection:
                    _selectedCharacterNameForLogin = string.Empty;
                    UpdateState(ClientConnectionState.ConnectedToGameServer);
                    QueueLogoutResponse(type);
                    try
                    {
                        await _characterService.RequestCharacterListAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error requesting character list after logout response.");
                    }
                    return;

                case LogOutType.CloseGame:
                    _logger.LogInformation("Logout type CloseGame received. No additional action taken by client.");
                    break;
            }

            QueueLogoutResponse(type);
        }

        private void QueueLogoutResponse(LogOutType type)
        {
            long attempt = Volatile.Read(ref _connectServerAttempt);
            MuGame.ScheduleOnMainThread(() =>
            {
                if (attempt != Volatile.Read(ref _connectServerAttempt))
                    return;
                try
                {
                    LogoutResponseReceived?.Invoke(this, type);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error notifying LogoutResponseReceived subscribers.");
                }
            });
        }

        internal void ResetCharacterSession()
        {
            Volatile.Write(ref _latestRespawn, null);
            CancelMapReadySession();
            _characterService.ResetNpcDialog();
            _characterState.ResetInventoryMoves();
            ClearPartyAndBuffs();
            _characterState.Resets = null;
            _characterState.ClearItemExpirations();
            MuGame.ScheduleOnMainThread(() =>
            {
                _packetRouter.QuestLog.Reset();
                _gensManager.Reset();
                _cashShopManager.Reset();
                Data.MoveCommandDataManager.Instance.ClearServerWarpList();
                MuHelperState.Reset();
                _castleSiegeManager.Reset();
                if (ValleyOfLorenWorld.CastleSiegeBattleActive)
                    ValleyOfLorenWorld.SetCastleSiegeBattleActive(false);
                KanturuEventState.Reset();
                CrywolfEventState.SetState(0, 0);
                RaklionEventState.SetState(0, 0);
                EventItemState.LuckyCoinsRegistered = 0;
                EventItemState.EventChipsRegistered = 0;
                EventItemState.EventChipsInInventory = 0;
                Controls.UI.Game.InstancedEventHud.Instance.Hide();
                Controls.UI.Game.InstancedEventResultWindow.Instance.Visible = false;
            });
        }

        private void CancelMapReadySession()
        {
            CancellationTokenSource session;
            lock (_loginSync)
            {
                session = _mapReadySession;
                _mapReadySession = null;
            }
            session?.Cancel();
            session?.Dispose();
        }

        private void ClearPartyAndBuffs()
        {
            _partyManager.ClearParty();
            _packetRouter.ClearCharacterBuffs();
        }

        internal void ProcessCharacterInformation()
        {
            lock (_loginSync)
            {
                if (_currentState != ClientConnectionState.SelectingCharacter || string.IsNullOrEmpty(_selectedCharacterNameForLogin))
                    return;

                _characterState.Name = _selectedCharacterNameForLogin;
                _logger.LogInformation("CharacterState.Name set to '{Name}' based on selection.", _characterState.Name);
                _selectedCharacterNameForLogin = string.Empty; // Clear the temporary storage
                UpdateState(ClientConnectionState.InGame);
            }

            _logger.LogInformation("--- ProcessCharacterInformation: Raising EnteredGame event directly...");
            try
            {
                EnteredGame?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) { _logger.LogError(ex, "--- ProcessCharacterInformation: Exception during EnteredGame event invocation."); }

            // Legacy quest state list (A0) - required for classic class-change quest UI (Sebina/Marlon/Devin).
            _ = _characterService.RequestLegacyQuestStateListAsync();

            _logger.LogInformation("<<< ProcessCharacterInformation: State updated and EnteredGame event raised.");
        }

        /// <summary>
        /// Reports the current connection's TCP RTT on Android, or ICMP latency elsewhere.
        /// </summary>
        /// <param name="timeoutMs">The timeout for the ping in milliseconds.</param>
        /// <returns>The round-trip time in milliseconds, or null if the ping failed or host is not set.</returns>
        public async Task<int?> PingServerAsync(int timeoutMs = 1000)
        {
            if (string.IsNullOrWhiteSpace(_currentHost))
                return null;

            try
            {
                // System.Net.Ping spawns a process on Android. Even from a worker
                // thread, the fork stalls rendering every time the HUD refreshes.
                if (OperatingSystem.IsAndroid())
                    return _connectionManager.GetAndroidRoundTripTimeMs();

                var reply = await _pingSender.SendPingAsync(_currentHost, timeoutMs);
                return reply.Status == System.Net.NetworkInformation.IPStatus.Success
                    ? (int?)reply.RoundtripTime
                    : null;
            }
            catch
            {
                return null;
            }
        }

        // Private Methods
        private ValueTask HandlePacketAsync(long attempt, ReadOnlySequence<byte> sequence)
        {
            if (_currentState == ClientConnectionState.InGame)
                return attempt == Volatile.Read(ref _connectServerAttempt)
                    ? new ValueTask(_packetRouter.RoutePacketAsync(sequence)) : ValueTask.CompletedTask;

            lock (_loginSync)
            {
                if (attempt != _connectServerAttempt || _currentState == ClientConnectionState.Disconnected)
                    return ValueTask.CompletedTask;
                return new ValueTask(_packetRouter.RoutePacketAsync(sequence));
            }
        }

        private ValueTask HandleDisconnectAsync(long attempt)
        {
            // Disposing a superseded OpenMU connection can synchronously wait for this event.
            if (attempt != Volatile.Read(ref _connectServerAttempt))
                return ValueTask.CompletedTask;
            lock (_loginSync)
            {
                if (attempt != _connectServerAttempt || _currentState == ClientConnectionState.Disconnected)
                    return ValueTask.CompletedTask;
                _logger.LogWarning("Connection lost. Previous state: {PreviousState}", _currentState);
                UpdateState(ClientConnectionState.Disconnected);
                return new ValueTask(_packetRouter.OnDisconnected());
            }
        }

        private static byte[] BuildClientVersionBytes(string clientVersion, ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(clientVersion))
            {
                logger.LogWarning("ClientVersion is empty; defaulting to 00000 for protocol handshake.");
                return new byte[ClientVersionLength];
            }

            string trimmed = clientVersion.Trim();

            if (IsFiveDigitVersion(trimmed))
            {
                return Encoding.ASCII.GetBytes(trimmed);
            }

            if (TryNormalizeClientVersion(trimmed, out string normalized))
            {
                logger.LogInformation("Normalized ClientVersion '{Input}' -> '{Normalized}'.", trimmed, normalized);
                return Encoding.ASCII.GetBytes(normalized);
            }

            logger.LogWarning("ClientVersion '{Input}' not recognized; using padded ASCII bytes.", trimmed);
            return ToFixedLengthAsciiBytes(trimmed, ClientVersionLength);
        }

        private static byte[] BuildClientSerialBytes(string clientSerial, ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(clientSerial))
            {
                logger.LogWarning("ClientSerial is empty; defaulting to zeros for protocol handshake.");
                return new byte[ClientSerialLength];
            }

            string trimmed = clientSerial.Trim();
            var bytes = Encoding.ASCII.GetBytes(trimmed);
            if (bytes.Length == ClientSerialLength)
            {
                return bytes;
            }

            if (bytes.Length > ClientSerialLength)
            {
                logger.LogWarning("ClientSerial '{Input}' exceeds {Length} bytes; truncating.", trimmed, ClientSerialLength);
                var truncated = new byte[ClientSerialLength];
                Array.Copy(bytes, truncated, ClientSerialLength);
                return truncated;
            }

            logger.LogWarning("ClientSerial '{Input}' shorter than {Length} bytes; padding with zeros.", trimmed, ClientSerialLength);
            var padded = new byte[ClientSerialLength];
            Array.Copy(bytes, padded, bytes.Length);
            return padded;
        }

        private static bool IsFiveDigitVersion(string value)
        {
            if (value.Length != ClientVersionLength)
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch < '0' || ch > '9')
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryNormalizeClientVersion(string input, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string trimmed = input.Trim();
            if (IsFiveDigitVersion(trimmed))
            {
                normalized = trimmed;
                return true;
            }

            string[] parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                if (!TryParseSingleDigit(parts[0], out int major))
                {
                    return false;
                }

                int minor;
                int patch;
                if (parts.Length == 2)
                {
                    if (!TryParseMinorAndPatch(parts[1], out minor, out patch))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!TryParseTwoDigitNumber(parts[1], out minor))
                    {
                        return false;
                    }

                    if (!TryParsePatchToken(parts[2], out patch))
                    {
                        return false;
                    }
                }

                normalized = $"{major}{minor:00}{patch:00}";
                return normalized.Length == ClientVersionLength;
            }

            return false;
        }

        private static bool TryParseSingleDigit(string token, out int value)
        {
            value = 0;
            foreach (char ch in token)
            {
                if (char.IsDigit(ch))
                {
                    value = ch - '0';
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseTwoDigitNumber(string token, out int value)
        {
            value = 0;
            int digits = 0;
            foreach (char ch in token)
            {
                if (!char.IsDigit(ch))
                {
                    break;
                }

                value = (value * 10) + (ch - '0');
                digits++;
                if (digits == 2)
                {
                    break;
                }
            }

            return digits > 0;
        }

        private static bool TryParseMinorAndPatch(string token, out int minor, out int patch)
        {
            minor = 0;
            patch = 0;
            int digitCount = 0;
            int patchDigits = 0;
            int patchDigitCount = 0;
            char letter = '\0';

            foreach (char ch in token)
            {
                if (char.IsDigit(ch))
                {
                    if (digitCount < 2)
                    {
                        minor = (minor * 10) + (ch - '0');
                    }
                    else if (patchDigitCount < 2)
                    {
                        patchDigits = (patchDigits * 10) + (ch - '0');
                        patchDigitCount++;
                    }

                    digitCount++;
                }
                else if (letter == '\0' && char.IsLetter(ch))
                {
                    letter = ch;
                }
            }

            if (digitCount == 0)
            {
                return false;
            }

            if (letter != '\0')
            {
                patch = LetterToNumber(letter);
                return patch > 0;
            }

            if (patchDigitCount > 0)
            {
                patch = patchDigits;
                return true;
            }

            patch = 0;
            return true;
        }

        private static bool TryParsePatchToken(string token, out int patch)
        {
            patch = 0;
            int digits = 0;
            foreach (char ch in token)
            {
                if (char.IsDigit(ch))
                {
                    if (digits < 2)
                    {
                        patch = (patch * 10) + (ch - '0');
                        digits++;
                    }
                }
                else if (char.IsLetter(ch))
                {
                    patch = LetterToNumber(ch);
                    return patch > 0;
                }
            }

            return digits > 0;
        }

        private static int LetterToNumber(char letter)
        {
            if (!char.IsLetter(letter))
            {
                return 0;
            }

            char lower = char.ToLowerInvariant(letter);
            if (lower < 'a' || lower > 'z')
            {
                return 0;
            }

            return lower - 'a' + 1;
        }

        private static byte[] ToFixedLengthAsciiBytes(string value, int length)
        {
            var bytes = Encoding.ASCII.GetBytes(value ?? string.Empty);
            if (bytes.Length == length)
            {
                return bytes;
            }

            var result = new byte[length];
            Array.Copy(bytes, result, Math.Min(bytes.Length, length));
            return result;
        }

        // IAsyncDisposable Implementation
        public async ValueTask DisposeAsync()
        {
            _logger.LogInformation("Disposing NetworkManager...");
            lock (_loginSync)
            {
                ++_connectServerAttempt;
                _managerCts.Cancel();
            }
            _pingSender.Dispose();
            await _connectionManager.DisposeAsync();
            CancelMapReadySession();
            _managerCts.Dispose();
            _logger.LogInformation("NetworkManager disposed.");
            GC.SuppressFinalize(this);
        }
    }
}
