// File: Client/Main/Networking/PacketHandling/PacketRouter.cs
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets.ServerToClient;
using MUnique.OpenMU.Network.Packets.ConnectServer;
using Client.Main.Configuration;     // For MuOnlineSettings
using Client.Main.Core.Utilities;    // For PacketHandlerAttribute, SubCodeHolder
using Client.Main.Networking.Services; // For CharacterService, LoginService
using Client.Main.Networking.PacketHandling.Handlers;
using Client.Main.Core.Client;

namespace Client.Main.Networking.PacketHandling
{
    /// <summary>
    /// Routes incoming network packets to the appropriate handlers
    /// for Connect Server or Game Server connections.
    /// </summary>
    public class PacketRouter
    {
        // ──────────────────────────── Constants ────────────────────────────
        public const byte NoSubCode = 0xFF;

        // ──────────────────────────── Fields ────────────────────────────
        private readonly ILogger<PacketRouter> _logger;
        private readonly NetworkManager _networkManager;
        private readonly MuOnlineSettings _settings;
        private readonly CharacterState _characterState;

        private readonly CharacterDataHandler _characterDataHandler;
        private readonly InventoryHandler _inventoryHandler;
        private readonly ScopeHandler _scopeHandler;
        private readonly ChatMessageHandler _chatMessageHandler;
        private readonly ConnectServerHandler _connectServerHandler;
        private readonly MiscGamePacketHandler _miscGamePacketHandler;
        private readonly LegacyQuestHandler _legacyQuestHandler;
        private readonly QuestHandler _questHandler;
        private readonly PartyHandler _partyHandler;
        private readonly ShopHandler _shopHandler;
        private readonly TradeHandler _tradeHandler;
        private readonly BloodCastleHandler _bloodCastleHandler;
        private readonly MiniGameHandler _miniGameHandler;
        private readonly EventZoneHandler _eventZoneHandler = new();
        private readonly CastleSiegeHandler _castleSiegeHandler;
        private readonly InstancedEventHandler _instancedEventHandler;
        private readonly GuildHandler _guildHandler;
        private readonly GensHandler _gensHandler;
        private readonly CashShopHandler _cashShopHandler;
        private readonly MuHelperHandler _muHelperHandler;
        private readonly MessengerHandler _messengerHandler;
        private readonly GameplayHandler _gameplayHandler;
        private readonly PetHandler _petHandler;
        private readonly BuffManager _buffManager;

        private readonly Dictionary<(byte MainCode, byte SubCode), Func<Memory<byte>, Task>> _packetHandlers
            = new();

        private bool _isConnectServerRouting;

        // Unhandled packets are counted per (mode, code, sub) so each kind is reported once
        // instead of flooding the log; the summary is written when the connection drops.
        private readonly ConcurrentDictionary<(bool ConnectServer, byte Code, byte SubCode), int> _unhandledPackets = new();

        // ───────────────────────── Properties ─────────────────────────
        public TargetProtocolVersion TargetVersion { get; }

        public BuffManager BuffManager => _buffManager;
        public QuestLog QuestLog => _questHandler.Quests;

        public void UpdateBuffs() => _buffManager.Update();

        internal void ClearCharacterBuffs()
        {
            _characterState.ClearActiveBuffs();
            _buffManager.Clear();
            _characterDataHandler.ResetElfBuffs();
        }

        // ───────────────────────── Constructors ─────────────────────────
        public PacketRouter(
            ILoggerFactory loggerFactory,
            CharacterService characterService,
            LoginService loginService,        // (unused here, but may be needed)
            TargetProtocolVersion targetVersion,
            NetworkManager networkManager,
            CharacterState characterState,
            ScopeManager scopeManager,
            PartyManager partyManager,
            MuOnlineSettings settings)
        {
            _logger = loggerFactory.CreateLogger<PacketRouter>();
            TargetVersion = targetVersion;
            _networkManager = networkManager;
            _settings = settings;
            _characterState = characterState;

            // Instantiate BuffManager (shared across handlers)
            _buffManager = new BuffManager(loggerFactory);

            // Instantiate handlers
            _characterDataHandler = new CharacterDataHandler(loggerFactory, characterState, networkManager, targetVersion, _buffManager);
            _inventoryHandler = new InventoryHandler(loggerFactory, characterState, networkManager, targetVersion);
            _scopeHandler = new ScopeHandler(loggerFactory, scopeManager, characterState, networkManager, partyManager, targetVersion, settings);
            _chatMessageHandler = new ChatMessageHandler(loggerFactory);
            _connectServerHandler = new ConnectServerHandler(loggerFactory, networkManager);
            _miscGamePacketHandler = new MiscGamePacketHandler(loggerFactory, networkManager, characterService, characterState, scopeManager, targetVersion);
            _legacyQuestHandler = new LegacyQuestHandler(loggerFactory, characterState, characterService);
            _questHandler = new QuestHandler(loggerFactory, characterService);
            _partyHandler = new PartyHandler(loggerFactory, partyManager, characterService, scopeManager, characterState);
            _shopHandler = new ShopHandler(loggerFactory, characterState, networkManager, targetVersion);
            _tradeHandler = new TradeHandler(loggerFactory, characterState, networkManager, targetVersion);
            _bloodCastleHandler = new BloodCastleHandler(loggerFactory, characterState, networkManager);
            _miniGameHandler = new MiniGameHandler(loggerFactory, characterState, characterService);
            _instancedEventHandler = new InstancedEventHandler(characterState);
            _castleSiegeHandler = new CastleSiegeHandler(loggerFactory, networkManager.GetCastleSiegeManager());
            _guildHandler = new GuildHandler(loggerFactory, characterState, characterService, networkManager);
            _gensHandler = new GensHandler(loggerFactory, networkManager);
            _cashShopHandler = new CashShopHandler(loggerFactory, networkManager);
            _muHelperHandler = new MuHelperHandler(loggerFactory, characterState);
            _messengerHandler = new MessengerHandler(loggerFactory, characterService, networkManager);
            _gameplayHandler = new GameplayHandler(loggerFactory, characterState, targetVersion);
            _petHandler = new PetHandler(loggerFactory);

            RegisterAttributeBasedHandlers();
            RegisterConnectServerHandlers();
        }

        // ─────────────────────── Routing Mode ────────────────────────

        /// <summary>
        /// Switches between Connect Server and Game Server packet routing.
        /// </summary>
        public void SetRoutingMode(bool isConnectServer)
        {
            _isConnectServerRouting = isConnectServer;
            _logger.LogInformation("Routing mode set to: {Mode}", isConnectServer ? "Connect Server" : "Game Server");
        }

        // ─────────────────────── Public API ─────────────────────────

        /// <summary>
        /// Routes an incoming packet based on current routing mode.
        /// </summary>
        public Task RoutePacketAsync(ReadOnlySequence<byte> sequence)
        {
            var packet = sequence.ToArray().AsMemory();
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                if (_settings?.PacketLogging?.LogPacketsHex == true)
                {
                    var span = packet.Span;
                    int maxBytes = Math.Clamp(_settings.PacketLogging.LogPacketsHexMaxBytes, 1, span.Length);
                    string hex = Convert.ToHexString(span.Slice(0, maxBytes));
                    if (span.Length > maxBytes)
                        hex = $"{hex}…(+{span.Length - maxBytes}B)";

                    _logger.LogDebug("Received packet ({Length} bytes): {Data}", span.Length, hex);
                }
                else
                {
                    _logger.LogDebug("Received packet ({Length} bytes).", packet.Length);
                }
            }

            return _isConnectServerRouting
                ? RouteConnectServerPacketAsync(packet)
                : RouteGameServerPacketAsync(packet);
        }

        /// <summary>
        /// Handles disconnection events.
        /// </summary>
        public Task OnDisconnected()
        {
            _logger.LogWarning("Disconnected from {Server}.", _isConnectServerRouting ? "Connect Server" : "Game Server");
            LogUnhandledSummary();
            _unhandledPackets.Clear();

            // Requests sent before the connection dropped will never be answered.
            if (!_isConnectServerRouting)
            {
                _characterState?.ResetAfterDisconnect();
                _networkManager?.GetGuildManager()?.Reset();
                _networkManager?.GetFriendManager()?.Reset();
                _networkManager?.ResetCharacterSession();
            }

            return Task.CompletedTask;
        }

        // ───────────────────────── Routing ────────────────────────────

        private Task RouteGameServerPacketAsync(Memory<byte> packet)
        {
            if (!TryParseGameServerHeader(packet.Span, out var headerType, out var code, out var subCode))
            {
                _logger.LogWarning("Failed to parse Game Server header: {Data}", Convert.ToHexString(packet.Span));
                return Task.CompletedTask;
            }

            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("GS Packet: Header={H:X2}, Code={C:X2}, Sub={S}", headerType, code, subCode);
            return DispatchPacketInternalAsync(packet, code, subCode, headerType);
        }

        private Task RouteConnectServerPacketAsync(Memory<byte> packet)
        {
            if (!TryParseConnectServerHeader(packet.Span, out var headerType, out var code, out var subCode))
            {
                _logger.LogWarning("Failed to parse Connect Server header: {Data}", Convert.ToHexString(packet.Span));
                return Task.CompletedTask;
            }

            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("CS Packet: Header={H:X2}, Code={C:X2}, Sub={S}", headerType, code, subCode);
            return DispatchPacketInternalAsync(packet, code, subCode, headerType);
        }

        // ───────────────────────── Dispatch ───────────────────────────

        private Task DispatchPacketInternalAsync(Memory<byte> packet, byte code, byte subCode, byte headerType)
        {
            bool trace = _logger.IsEnabled(LogLevel.Trace);
            if (trace)
                _logger.LogTrace("Dispatching {Mode} packet: Code={C:X2}, Sub={S}, Len={L}",
                    _isConnectServerRouting ? "CS" : "GS", code, subCode == NoSubCode ? "N/A" : subCode.ToString("X2"), packet.Length);

            if (ShouldSkipPacket(code))
                return Task.CompletedTask;

            var key = (code, subCode);
            if (_packetHandlers.TryGetValue(key, out var handler))
            {
                if (trace)
                    _logger.LogTrace("Executing handler for {C:X2}-{S}", code, subCode);
                return ExecuteHandlerAsync(handler, packet, code, subCode);
            }

            // Fallback to main-code-only handler
            if (subCode != NoSubCode && _packetHandlers.TryGetValue((code, NoSubCode), out handler))
            {
                if (trace)
                    _logger.LogTrace("Executing main-code handler for {C:X2}-FF", code);
                return ExecuteHandlerAsync(handler, packet, code, NoSubCode);
            }

            LogUnhandled(code, subCode, headerType, packet.Length);
            return Task.CompletedTask;
        }

        private bool ShouldSkipPacket(byte code)
        {
            // The server sends CharacterInformation before entering the world. The old
            // character's party, scope effects and item buffs can still arrive until then.
            // Offline packet playback runs in Initial.
            if (_networkManager.CurrentState is not (ClientConnectionState.Initial or ClientConnectionState.InGame) &&
                (code == PartyRequest.Code || code == PartyList.Code || code == RemovePartyMember.Code || code == PartyHealthUpdate.Code ||
                 code == MagicEffectStatus.Code || code == MagicEffectCancelled.Code || code == AddCharactersToScope.Code ||
                 code == ConsumeItemWithEffect.Code || code == EffectItemConsumption.Code))
                return true;

            if (code == WeatherStatusUpdate.Code && !_settings.PacketLogging.ShowWeather)
            {
                _logger.LogTrace("Skipping weather packet by config.");
                return true;
            }
            return false;
        }

        private async Task ExecuteHandlerAsync(Func<Memory<byte>, Task> handler, Memory<byte> packet, byte code, byte subCode)
        {
            try
            {
                await handler(packet);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in handler {C:X2}-{S}", code, subCode);
                if (!_isConnectServerRouting && (code == ObjectMoved.Code || code == ObjectWalked.Code))
                {
                    // Ensure walk lock is released on error
                    // _networkManager.SignalMovementHandledIfWalking();
                }
            }
        }

        // ─────────────────── Registration ───────────────────────────

        private void RegisterAttributeBasedHandlers()
        {
            var handlers = new IGamePacketHandler[]
            {
                _characterDataHandler,
                _inventoryHandler,
                _scopeHandler,
                _chatMessageHandler,
                _miscGamePacketHandler,
                _legacyQuestHandler,
                _questHandler,
                _partyHandler,
                _shopHandler,
                _tradeHandler,
                _bloodCastleHandler,
                _miniGameHandler,
                _eventZoneHandler,
                _castleSiegeHandler,
                _instancedEventHandler,
                _guildHandler,
                _gensHandler,
                _cashShopHandler,
                _muHelperHandler,
                _messengerHandler,
                _gameplayHandler,
                _petHandler
            };

            int registered = 0;
            foreach (var instance in handlers)
            {
                var methods = instance.GetType()
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.GetCustomAttribute<PacketHandlerAttribute>() != null);

                foreach (var method in methods)
                {
                    var attr = method.GetCustomAttribute<PacketHandlerAttribute>()!;
                    if (method.ReturnType != typeof(Task)
                     || method.GetParameters().Length != 1
                     || method.GetParameters()[0].ParameterType != typeof(Memory<byte>))
                    {
                        _logger.LogWarning("Invalid handler signature: {Type}.{Method}", instance.GetType().Name, method.Name);
                        continue;
                    }

                    var del = (Func<Memory<byte>, Task>)Delegate.CreateDelegate(
                        typeof(Func<Memory<byte>, Task>), instance, method);

                    var key = (attr.MainCode, attr.SubCode);
                    if (_packetHandlers.TryAdd(key, del))
                    {
                        registered++;
                        _logger.LogTrace("Registered GS handler {C:X2}-{S} => {Type}.{Method}",
                            attr.MainCode, attr.SubCode, instance.GetType().Name, method.Name);
                    }
                    else
                    {
                        _logger.LogWarning("Duplicate handler for {C:X2}-{S}, skipping {Type}.{Method}",
                            attr.MainCode, attr.SubCode, instance.GetType().Name, method.Name);
                    }
                }
            }
            _logger.LogInformation("Registered {Count} Game Server handlers.", registered);
        }

        private void RegisterConnectServerHandlers()
        {
            _packetHandlers[(Hello.Code, Hello.SubCode)] = _connectServerHandler.HandleHelloAsync;
            _packetHandlers[(ServerListRequest.Code, ServerListResponse.SubCode)]
                = _connectServerHandler.HandleServerListResponseAsync;
            _packetHandlers[(ConnectionInfoRequest.Code, ConnectionInfo.SubCode)]
                = _connectServerHandler.HandleConnectionInfoResponseAsync;

            _logger.LogInformation("Registered Connect Server handlers.");
        }

        // ───────────────────────── Header Parsing ───────────────────────

        private bool TryParseGameServerHeader(ReadOnlySpan<byte> span, out byte headerType, out byte code, out byte subCode)
        {
            headerType = 0; code = 0; subCode = NoSubCode;
            if (span.Length < 3) return false;

            headerType = span[0];
            try
            {
                switch (headerType)
                {
                    case 0xC1:
                    case 0xC3:
                        code = span[2];
                        // OpenMU uses a slot or result byte for 0x22 in all versions.
                        // The pickup handler also distinguishes the two meanings of 0xFE by length.
                        bool hasSubCode = code != ItemAddedToInventory.Code && SubCodeHolder.ContainsSubCode(code);
                        subCode = (span.Length >= 4 && hasSubCode)
                                  ? span[3]
                                  : NoSubCode;
                        return true;

                    case 0xC2:
                    case 0xC4:
                        if (span.Length < 4) return false;
                        code = span[3];
                        bool hasSubCodeWide = code != ItemAddedToInventory.Code && SubCodeHolder.ContainsSubCode(code);
                        subCode = (span.Length >= 5 && hasSubCodeWide)
                                  ? span[4]
                                  : NoSubCode;
                        return true;

                    default:
                        _logger.LogWarning("Unknown GS header type: {H:X2}", headerType);
                        return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing GS header: {Data}", Convert.ToHexString(span));
                return false;
            }
        }

        private bool TryParseConnectServerHeader(ReadOnlySpan<byte> span, out byte headerType, out byte code, out byte subCode)
        {
            headerType = 0; code = 0; subCode = NoSubCode;
            if (span.Length < 3) return false;

            headerType = span[0];
            try
            {
                switch (headerType)
                {
                    case 0xC1:
                        code = span[2];
                        subCode = (span.Length >= 4 && ConnectServerSubCodeHolder.ContainsSubCode(code))
                                  ? span[3]
                                  : NoSubCode;
                        return true;

                    case 0xC2:
                        if (span.Length < 4) return false;
                        code = span[3];
                        subCode = (span.Length >= 5 && ConnectServerSubCodeHolder.ContainsSubCode(code))
                                  ? span[4]
                                  : NoSubCode;
                        return true;

                    default:
                        _logger.LogWarning("Unknown CS header type: {H:X2}", headerType);
                        return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing CS header: {Data}", Convert.ToHexString(span));
                return false;
            }
        }

        // ────────────────────────── Logging ────────────────────────────

        private void LogUnhandled(byte code, byte subCode, byte headerType, int length)
        {
            var key = (_isConnectServerRouting, code, subCode);
            int count = _unhandledPackets.AddOrUpdate(key, 1, (_, c) => c + 1);
            if (!_logger.IsEnabled(count == 1 ? LogLevel.Information : LogLevel.Trace))
                return;
            string mode = _isConnectServerRouting ? "CS" : "GS";
            string sub = subCode == NoSubCode ? "N/A" : subCode.ToString("X2");

            if (count == 1)
            {
                // Sub=N/A for a code that actually carries a sub-code usually means the code
                // is missing from SubCodeHolder, so the router never read the sub-code byte.
                _logger.LogInformation(
                    "Unhandled {Mode} packet (first occurrence): Header={H:X2}, Code={C:X2}, Sub={S}, Len={L}",
                    mode, headerType, code, sub, length);
            }
            else
            {
                _logger.LogTrace("Unhandled {Mode} packet: Code={C:X2}, Sub={S} (seen {Count}x)",
                    mode, code, sub, count);
            }
        }

        /// <summary>
        /// Snapshot of packets that arrived without a registered handler, keyed by mode, code and sub-code.
        /// </summary>
        public IReadOnlyDictionary<(bool ConnectServer, byte Code, byte SubCode), int> GetUnhandledPacketCounts()
            => new Dictionary<(bool ConnectServer, byte Code, byte SubCode), int>(_unhandledPackets);

        private void LogUnhandledSummary()
        {
            if (_unhandledPackets.IsEmpty || !_logger.IsEnabled(LogLevel.Information))
                return;

            var lines = _unhandledPackets
                .OrderByDescending(kv => kv.Value)
                .Select(kv => $"{(kv.Key.ConnectServer ? "CS" : "GS")} {kv.Key.Code:X2}-{(kv.Key.SubCode == NoSubCode ? "N/A" : kv.Key.SubCode.ToString("X2"))} x{kv.Value}");
            _logger.LogInformation("Unhandled packets this session ({Kinds} kinds): {Summary}",
                _unhandledPackets.Count, string.Join(", ", lines));
        }
    }
}
