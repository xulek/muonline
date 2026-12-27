using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets.ServerToClient;
using Client.Main.Core.Utilities;
using Client.Main.Core.Models;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using MUnique.OpenMU.Network.Packets;
using Client.Main.Controls;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using Client.Main.Models;
using Client.Main.Objects;
using Client.Main.Objects.Player;
using Client.Main.Objects.Monsters;
using Client.Main.Objects.Effects;
using Client.Main.Core.Client;
using Client.Main.Configuration;
using Client.Main.Scenes;
using Client.Main.Controllers;
using System.Threading;
using Client.Data.ATT;

namespace Client.Main.Networking.PacketHandling.Handlers
{
    /// <summary>
    /// Handles packets related to objects entering or leaving scope, moving, and dying.
    /// </summary>
    public partial class ScopeHandler : IGamePacketHandler
    {
        private static readonly string[] _recentHitPackets = new string[12];
        private static int _recentHitPacketIndex = -1;

        internal static string[] RecentHitPackets => _recentHitPackets;
        internal static int RecentHitPacketIndex => System.Threading.Volatile.Read(ref _recentHitPacketIndex);

        // ─────────────────────────── Fields ───────────────────────────
        private readonly ILogger<ScopeHandler> _logger;
        private readonly ScopeManager _scopeManager;
        private readonly CharacterState _characterState;
        private readonly NetworkManager _networkManager;
        private readonly PartyManager _partyManager;
        private readonly MuOnlineSettings _settings;
        private readonly TargetProtocolVersion _targetVersion;
        private readonly ILoggerFactory _loggerFactory;
        private readonly bool _useExtendedWalkAndItemFormat;
        private readonly Dictionary<byte, byte> _serverToClientDirMap;

        private static readonly ConcurrentQueue<NpcSpawnRequest> _npcSpawnQueue = new();
        private static readonly ConcurrentQueue<PlayerSpawnRequest> _playerSpawnQueue = new();
        private static readonly ConcurrentDictionary<NpcSpawnRequest, byte> _scheduledNpcSpawns = new();
        private static int _npcSpawnsInFlight;
        private static long _nextNpcScopeReconcileTick;
        private static int _playerSpawnWorkerRunning;
        private const int MaxNpcSpawnsPerFrame = 8;
        private const int MaxConcurrentNpcSpawns = 8;
        private const int NpcScopeReconcileIntervalMs = 750;
        private static ScopeHandler _activeInstance;

        // ─────────────────────── Constructors ────────────────────────
        public ScopeHandler(
            ILoggerFactory loggerFactory,
            ScopeManager scopeManager,
            CharacterState characterState,
            NetworkManager networkManager,
            PartyManager partyManager,
            TargetProtocolVersion targetVersion,
            MuOnlineSettings settings)
        {
            _logger = loggerFactory.CreateLogger<ScopeHandler>();
            _scopeManager = scopeManager;
            _characterState = characterState;
            _networkManager = networkManager;
            _partyManager = partyManager;
            _settings = settings;
            _targetVersion = targetVersion;
            _loggerFactory = loggerFactory;
            _activeInstance = this;

            // OpenMU uses the same [MinimumClient(106, 3)] cutoff for walks and item data.
            _useExtendedWalkAndItemFormat = networkManager.GetCharacterService().UseExtendedItemFormat;

            // Build server→client direction map (inverse of the client→server DirectionMap).
            _serverToClientDirMap = new Dictionary<byte, byte>();
            var clientToServer = networkManager.GetDirectionMap();
            if (clientToServer != null)
            {
                foreach (var kvp in clientToServer)
                {
                    _serverToClientDirMap[kvp.Value] = kvp.Key;
                }
            }

            _logger.LogInformation(
                "ScopeHandler: UseExtendedWalkFormat={ExtendedWalk}, ServerToClientDirMap entries={Count}",
                _useExtendedWalkAndItemFormat,
                _serverToClientDirMap.Count);
        }

        private void QueueNpcSpawn(NpcScopeObject npc, WalkableWorldControl world = null)
        {
            world ??= MuGame.Instance?.ActiveScene?.World as WalkableWorldControl;
            // A loading world will import its own snapshot. Never consume a destination
            // packet in a previous world, even when both visits have the same map ID.
            if (npc == null || !IsSpawnTargetWorldValid(world, npc.MapId) ||
                !ReferenceEquals(_scopeManager.GetScopeObjectByMaskedId(npc.Id), npc))
                return;

            var request = new NpcSpawnRequest(world.WorldInstanceId, npc);
            if (_scheduledNpcSpawns.TryAdd(request, 0))
                _npcSpawnQueue.Enqueue(request);
        }

        /// <summary>
        /// Maps a server direction byte (0-7) to the client Direction enum using the inverse direction map.
        /// </summary>
        private Client.Main.Models.Direction MapServerDirection(byte serverDirection)
        {
            if (serverDirection > 7)
                return Client.Main.Models.Direction.South;

            if (_serverToClientDirMap.TryGetValue(serverDirection, out byte clientDir))
                return (Client.Main.Models.Direction)clientDir;

            return (Client.Main.Models.Direction)serverDirection;
        }

        private static void RecordHitPacket(ReadOnlySpan<byte> packetSpan)
        {
            try
            {
                var hex = BitConverter.ToString(packetSpan.ToArray()).Replace("-", " ");
                var entry = $"Len={packetSpan.Length} Data={hex}";
                var index = Interlocked.Increment(ref _recentHitPacketIndex);
                _recentHitPackets[index % _recentHitPackets.Length] = entry;
            }
            catch
            {
                // Diagnostic helper should never throw into caller.
            }
        }

        // ───────────────────── Internal API ────────────────────────
        private void EnsureNearbyScopedNpcsMaterialized(WalkableWorldControl world)
        {
            if (world?.Walker == null || _scopeManager == null)
                return;

            const int nearbyTileRange = 12;
            const int nearbyTileRangeSq = nearbyTileRange * nearbyTileRange;
            int queued = 0;

            foreach (var scopeObject in _scopeManager.GetScopeItems(ScopeObjectType.Npc))
            {
                if (scopeObject is not NpcScopeObject npc)
                    continue;

                int dx = npc.PositionX - _characterState.PositionX;
                int dy = npc.PositionY - _characterState.PositionY;
                if ((dx * dx) + (dy * dy) > nearbyTileRangeSq)
                    continue;

                ushort maskedId = (ushort)(npc.Id & 0x7FFF);
                if (world.TryGetWalkerById(maskedId, out var existing) && ReferenceEquals(existing.ScopeEntry, npc))
                {
                    if (existing.Status == GameControlStatus.Ready &&
                        (existing.Hidden || !world.IsObjectVisibleInSnapshot(existing)))
                    {
                        world.ActivateObjectForRendering(
                            existing,
                            forceFullVisibilityRebuild: true);
                    }

                    continue;
                }

                QueueNpcSpawn(npc, world);
                queued++;
            }

            if (queued > 0)
            {
                _logger.LogDebug("Queued {Count} nearby scoped NPC/monster spawns after local damage packet.", queued);
                PumpNpcSpawnQueue(world, 32);
            }
        }

        /// <summary>
        /// A superseded map load may have read the same players already. Import from
        /// live scope without consuming entries needed by the replacement world.
        /// </summary>
        internal static List<PlayerScopeObject> SnapshotPendingPlayers(ushort mapId)
        {
            var result = new List<PlayerScopeObject>();
            var handler = _activeInstance;
            if (handler == null || handler._characterState.MapId != mapId)
                return result;

            foreach (var entry in handler._scopeManager.GetScopeItems(ScopeObjectType.Player))
            {
                if (entry is PlayerScopeObject player && IsCurrentPlayer(mapId, player))
                    result.Add(player);
            }
            return result;
        }

        internal static bool IsCurrentPlayer(ushort mapId, PlayerScopeObject player)
        {
            var handler = _activeInstance;
            return handler != null && player.MapId == mapId &&
                   handler._characterState.MapId == mapId && player.Id != handler._characterState.Id &&
                   ReferenceEquals(handler._scopeManager.GetScopeObjectByMaskedId(player.Id), player);
        }

        internal static void EnqueuePendingNpcsMonsters(WalkableWorldControl world)
        {
            var handler = _activeInstance;
            if (handler == null || handler._characterState.MapId != world.MapId)
                return;

            foreach (var entry in handler._scopeManager.GetScopeItems(ScopeObjectType.Npc))
            {
                if (entry is NpcScopeObject npc && !ReferenceEquals(world.FindWalkerById(npc.Id)?.ScopeEntry, npc))
                    handler.QueueNpcSpawn(npc, world);
            }
        }

        // Import and normal packet handling can finish in either order. The first
        // publication wins for one descriptor. A new descriptor replaces a stale actor.
        internal static bool TryPublishWalker(WalkableWorldControl world, WalkerObject walker)
        {
            var entry = walker.ScopeEntry;
            if (walker.Status != GameControlStatus.Ready || !IsSpawnTargetWorldValid(world, entry.MapId) ||
                !ReferenceEquals(_activeInstance?._scopeManager.GetScopeObjectByMaskedId(entry.Id), entry))
                return false;

            if (world.TryGetWalkerById(entry.Id, out var existing) &&
                (ReferenceEquals(world.Walker, existing) || ReferenceEquals(existing.ScopeEntry, entry)))
                return false;

            // Movement may have arrived after Load() began, before a walker existed.
            walker.Location = new Vector2(entry.PositionX, entry.PositionY);
            walker.SnapToTerrainHeight(updateCamera: false);
            if (walker.Hidden)
                walker.PrepareRenderResourcesForFirstFrame();
            if (existing != null)
                WorldMutationQueue.RemoveAndDispose(world, existing);
            world.Objects.Add(walker);
            return true;
        }

        // ───────────────────── Packet Handlers ──────────────────────

        [PacketHandler(0x12, PacketRouter.NoSubCode)] // AddCharacterToScope
        public Task HandleAddCharacterToScopeAsync(Memory<byte> packet)
        {
            try
            {
                ParseAndAddCharactersToScope(packet);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing AddCharactersToScope (0x12).");
            }
            return Task.CompletedTask;
        }

        private void ParseAndAddCharactersToScope(Memory<byte> packet)
        {
            // Each parser validates its complete layout before publishing. Preserve the
            // legacy-first order when both layouts could match a single packet.
            if (!TryParseLegacyCharactersScopePacket(packet) && !TryParseExtendedCharacterScopePacket(packet))
            {
                _logger.LogWarning("Failed to parse AddCharacterToScope packet (0x12). Length={Length}", packet.Length);
            }
        }

        private bool TryParseLegacyCharactersScopePacket(Memory<byte> packet)
        {
            try
            {
                if (!IsLikelyLegacyCharactersScopePacket(packet.Span))
                {
                    return false;
                }

                var scope = new AddCharactersToScopeRef(packet.Span);

                for (int i = 0; i < scope.CharacterCount; i++)
                {
                    var c = scope[i];
                    ushort raw = c.Id;

                    if (c.EffectCount > 0)
                    {
                        for (int e = 0; e < c.EffectCount; e++)
                        {
                            byte effectId = c[e].Id;
                            _characterState.ActivateBuff(effectId, raw);
                            ElfBuffEffectManager.Instance?.HandleBuff(effectId, raw, true);
                        }
                    }

                    UpsertAndSpawnRemotePlayer(
                        raw,
                        c.CurrentPositionX,
                        c.CurrentPositionY,
                        c.Name,
                        ClassFromStandardAppearance(c.Appearance),
                        c.Appearance);
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Legacy AddCharactersToScope parse failed.");
                return false;
            }
        }

        private bool TryParseExtendedCharacterScopePacket(Memory<byte> packet)
        {
            try
            {
                if (!TryParseExtendedPacketMetadata(packet.Span, out byte serverClassValue, out int effectCount))
                {
                    return false;
                }

                var character = new AddCharacterToScopeExtended(packet);
                ushort raw = character.Id;
                var appearanceAndEffects = character.AppearanceAndEffects;
                var appearance = appearanceAndEffects.Slice(2, 25);

                for (int i = 0; i < effectCount; i++)
                {
                    byte effectId = appearanceAndEffects[28 + i];
                    _characterState.ActivateBuff(effectId, raw);
                    ElfBuffEffectManager.Instance?.HandleBuff(effectId, raw, true);
                }

                UpsertAndSpawnRemotePlayer(
                    raw,
                    character.CurrentPositionX,
                    character.CurrentPositionY,
                    character.Name,
                    MapClassValueToEnum(serverClassValue),
                    appearance);

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Extended AddCharacterToScope parse failed.");
                return false;
            }
        }

        private void UpsertAndSpawnRemotePlayer(
            ushort rawId,
            byte x,
            byte y,
            string name,
            CharacterClassNumber cls,
            ReadOnlySpan<byte> appearance)
        {
            ushort maskedId = (ushort)(rawId & 0x7FFF);

            var player = _scopeManager.AddOrUpdatePlayerInScope(
                maskedId, rawId, x, y, name, cls, appearance.ToArray());
            if (player == null || maskedId == _characterState.Id)
                return;

            // Both the immediate spawn and the loading screen use the same descriptor.
            if (MuGame.Instance?.ActiveScene?.World is WalkableWorldControl w
                && w.Status == GameControlStatus.Ready
                && w.MapId == player.MapId)
            {
                _playerSpawnQueue.Enqueue(new PlayerSpawnRequest(w, player));
                TryStartPlayerSpawnWorker();
            }
        }

        private static CharacterClassNumber ClassFromStandardAppearance(ReadOnlySpan<byte> app)
        {
            if (app.Length == 0) return CharacterClassNumber.DarkWizard;
            return MapClassValueToEnum((app[0] >> 3) & 0b1_1111);
        }

        private static bool IsLikelyLegacyCharactersScopePacket(ReadOnlySpan<byte> packet)
        {
            if (packet.Length < 5)
            {
                return false;
            }

            int characterCount = packet[4];
            int offset = 5;
            for (int i = 0; i < characterCount; i++)
            {
                if (offset + 36 > packet.Length)
                {
                    return false;
                }

                if (!IsLikelyLegacyCharacterName(packet.Slice(offset + 22, 10)))
                {
                    return false;
                }

                int effectCount = packet[offset + 35];
                offset += 36 + effectCount;
                if (offset > packet.Length)
                {
                    return false;
                }
            }

            return offset == packet.Length;
        }

        private static bool IsLikelyLegacyCharacterName(ReadOnlySpan<byte> rawNameBytes)
        {
            bool seenNonZeroByte = false;
            bool foundTerminator = false;

            for (int i = 0; i < rawNameBytes.Length; i++)
            {
                byte b = rawNameBytes[i];
                if (b == 0)
                {
                    foundTerminator = true;
                    continue;
                }

                if (foundTerminator)
                {
                    return false;
                }

                if (b < 0x20 || b == 0x7F)
                {
                    return false;
                }

                seenNonZeroByte = true;
            }

            return seenNonZeroByte;
        }

        private static bool TryParseExtendedPacketMetadata(ReadOnlySpan<byte> packet, out byte serverClassValue, out int effectCount)
        {
            serverClassValue = 0;
            effectCount = 0;

            if (packet.Length < 54)
            {
                return false;
            }

            var appearanceAndEffects = packet[26..];
            if (appearanceAndEffects.Length < 28)
            {
                return false;
            }

            byte flags = appearanceAndEffects[1];
            if ((flags & 0xC0) != 0)
            {
                return false;
            }

            serverClassValue = appearanceAndEffects[0];
            if (!IsKnownServerClassValue(serverClassValue))
            {
                return false;
            }

            effectCount = appearanceAndEffects[27];
            return appearanceAndEffects.Length == 28 + effectCount;
        }

        private static CharacterClassNumber MapClassValueToEnum(int value)
        {
            return IsKnownServerClassValue(value)
                ? (CharacterClassNumber)value
                : CharacterClassNumber.DarkWizard;
        }

        private static bool IsKnownServerClassValue(int value)
        {
            return value is 0 or 2 or 3 or 4 or 6 or 7 or 8 or 10 or 11 or 12 or 13 or
                16 or 17 or 20 or 22 or 23 or 24 or 25;
        }

        private void TryStartPlayerSpawnWorker()
        {
            if (Interlocked.CompareExchange(ref _playerSpawnWorkerRunning, 1, 0) != 0)
                return;

            _ = ProcessPlayerSpawnQueueAsync();
        }

        private async Task ProcessPlayerSpawnQueueAsync()
        {
            try
            {
                while (_playerSpawnQueue.TryDequeue(out var request))
                {
                    try
                    {
                        await ProcessPlayerSpawnAsync(request.World, request.Player);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[Spawn] Error processing player spawn for {Name} ({MaskedId:X4}).", request.Player.Name, request.Player.Id);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _playerSpawnWorkerRunning, 0);
                if (!_playerSpawnQueue.IsEmpty)
                    TryStartPlayerSpawnWorker();
            }
        }

        private async Task ProcessPlayerSpawnAsync(WalkableWorldControl world, PlayerScopeObject player)
        {
            ushort maskedId = player.Id;
            string name = player.Name;
            _logger.LogDebug("[Spawn] Starting creation for {Name} ({MaskedId:X4}).", name, maskedId);

            if (MuGame.Instance?.ActiveScene?.World != world || world.Status != GameControlStatus.Ready ||
                !IsCurrentPlayer(world.MapId, player))
            {
                _logger.LogWarning("[Spawn] World changed or not ready. Aborting spawn for {Name}.", name);
                return;
            }

            var p = new PlayerObject(new AppearanceData(player.AppearanceData))
            {
                NetworkId = maskedId,
                ScopeEntry = player,
                CharacterClass = player.Class,
                Name = name,
                Location = new Vector2(player.PositionX, player.PositionY),
                World = world
            };
            _logger.LogDebug("[Spawn] PlayerObject created for {Name}.", name);

            var preloadTask = p.PreloadAppearanceModelsAsync();

            // Load assets in background
            try
            {
                var loadTask = p.Load();
                await Task.WhenAll(preloadTask, loadTask);
                _logger.LogDebug("[Spawn] Assets preloaded and Load() completed for {Name}.", name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Spawn] Error loading assets for {Name} ({MaskedId:X4}).", name, maskedId);
                MuGame.ScheduleOnMainThread(() => p.Dispose());
                return;
            }

            // Add to world on main thread
            MuGame.ScheduleOnMainThread(() =>
            {
                // Double-check world is still valid
                if (MuGame.Instance?.ActiveScene?.World != world || world.Status != GameControlStatus.Ready ||
                    !IsCurrentPlayer(world.MapId, player))
                {
                    _logger.LogWarning("[Spawn] World changed or not ready during spawn. Aborting spawn for {Name}.", name);
                    p.Dispose();
                    return;
                }

                if (!TryPublishWalker(world, p))
                {
                    p.Dispose();
                    return;
                }

                ElfBuffEffectManager.Instance?.EnsureBuffsForPlayer(maskedId);

                if ((player.RawId & 0x8000) != 0)
                    CharacterSpawnEffect.Start(p);

                _logger.LogDebug("[Spawn] Successfully spawned {Name} ({MaskedId:X4}) into world.", name, maskedId);
            });
        }

        [PacketHandler(0x13, PacketRouter.NoSubCode)] // AddNpcToScope
        public Task HandleAddNpcToScopeAsync(Memory<byte> packet)
        {
            ParseAndQueueNpcSpawns(packet);
            return Task.CompletedTask;
        }

        /// <summary>Summoned monsters and transformed players spawned through the NPC queue: masked id → shown name.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, (string Name, bool IsPlayer)> _monsterNameOverrides = new();

        /// <summary>
        /// AddSummonedMonstersToScope (C2 0x1F): monsters summoned by players (Elf / Summoner skills).
        /// Shown like normal monsters with the owner in the name (ReceiveCreateSummonViewport, GlobalText 485).
        /// </summary>
        [PacketHandler(0x1F, PacketRouter.NoSubCode)]
        public Task HandleAddSummonedMonstersToScopeAsync(Memory<byte> packet)
        {
            var span = packet.Span;
            if (span.Length < 5) return Task.CompletedTask;
            int count = span[4];
            int offset = 5;
            for (int i = 0; i < count && offset + 20 <= span.Length; i++)
            {
                var entry = span[offset..];
                ushort rawId = (ushort)((entry[0] << 8) | entry[1]);
                ushort type = (ushort)((entry[2] << 8) | entry[3]);
                byte x = entry[4], y = entry[5];
                byte direction = (byte)((entry[8] >> 4) & 0x0F);
                string owner = ReadFixedString(entry.Slice(9, 10));
                int effects = entry[19];
                if (entry.Length < 20 + effects)
                {
                    _logger.LogWarning("Summoned monster scope packet has truncated effects at index {Index}.", i);
                    break;
                }
                offset += 20 + effects;

                ushort maskedId = (ushort)(rawId & 0x7FFF);
                string monster = NpcDatabase.GetNpcName(type);
                string name = string.IsNullOrEmpty(owner) ? monster : $"{monster} ({owner})";
                _monsterNameOverrides[maskedId] = (name, false);
                QueueNpcSpawn(_scopeManager.AddOrUpdateNpcInScope(
                    maskedId, rawId, x, y, type, name, isSummoned: true, direction: (byte)MapServerDirection(direction)));
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// AddTransformedCharactersToScope (C2 0x45): players wearing a transformation ring. The client shows the
        /// monster given by Skin with the character name (ReceiveCreateTransformViewport: CreateMonster + KIND_PLAYER).
        /// </summary>
        [PacketHandler(0x45, PacketRouter.NoSubCode)]
        public Task HandleAddTransformedCharactersToScopeAsync(Memory<byte> packet)
        {
            var span = packet.Span;
            if (span.Length < 5) return Task.CompletedTask;
            int count = span[4];
            int offset = 5;
            for (int i = 0; i < count && offset + 38 <= span.Length; i++)
            {
                var entry = span[offset..];
                ushort rawId = (ushort)((entry[0] << 8) | entry[1]);
                byte x = entry[2], y = entry[3];
                ushort skin = (ushort)((entry[4] << 8) | entry[5]);
                string name = ReadFixedString(entry.Slice(6, 10));
                byte direction = (byte)((entry[18] >> 4) & 0x0F);
                int effects = entry[37];
                if (entry.Length < 38 + effects)
                {
                    _logger.LogWarning("Transformed character scope packet has truncated effects at index {Index}.", i);
                    break;
                }
                offset += 38 + effects;

                ushort maskedId = (ushort)(rawId & 0x7FFF);
                if (maskedId == _characterState.Id)
                    continue; // the hero keeps its own player model

                _monsterNameOverrides[maskedId] = (name, true);
                QueueNpcSpawn(_scopeManager.AddOrUpdateNpcInScope(
                    maskedId, rawId, x, y, skin, name, direction: (byte)MapServerDirection(direction)));
                _logger.LogDebug("Transformed player {Name} ({Id:X4}) shown as monster {Skin}.", name, maskedId, skin);
            }

            return Task.CompletedTask;
        }

        private static string ReadFixedString(ReadOnlySpan<byte> data)
        {
            int end = data.IndexOf((byte)0);
            return System.Text.Encoding.UTF8.GetString(end < 0 ? data : data[..end]);
        }

        private void ParseAndQueueNpcSpawns(Memory<byte> packet)
        {
            int npcCount = 0, firstOffset = 0, dataSize = 0;
            Func<Memory<byte>, (ushort id, ushort type, byte x, byte y, byte direction)> readNpc = null!;

            switch (_targetVersion)
            {
                case TargetProtocolVersion.Season6:
                    var s6 = new AddNpcsToScope(packet);
                    npcCount = s6.NpcCount;
                    firstOffset = 5;
                    dataSize = AddNpcsToScope.NpcData.Length;
                    readNpc = m => { var d = new AddNpcsToScope.NpcData(m); return (d.Id, (ushort)(d.TypeNumber & 0x03FF), d.CurrentPositionX, d.CurrentPositionY, d.Rotation); };
                    break;
                case TargetProtocolVersion.Version097:
                    var v97 = new AddNpcsToScope095(packet);
                    npcCount = v97.NpcCount;
                    firstOffset = 5;
                    dataSize = AddNpcsToScope095.NpcData.Length;
                    readNpc = m => { var d = new AddNpcsToScope095.NpcData(m); return (d.Id, d.TypeNumber, d.CurrentPositionX, d.CurrentPositionY, d.Rotation); };
                    break;
                case TargetProtocolVersion.Version075:
                    var v75 = new AddNpcsToScope075(packet);
                    npcCount = v75.NpcCount;
                    firstOffset = 5;
                    dataSize = AddNpcsToScope075.NpcData.Length;
                    readNpc = m => { var d = new AddNpcsToScope075.NpcData(m); return (d.Id, d.TypeNumber, d.CurrentPositionX, d.CurrentPositionY, d.Rotation); };
                    break;
                default:
                    _logger.LogWarning("Unsupported protocol version {Version} for AddNpcToScope.", _targetVersion);
                    return;
            }

            _logger.LogDebug("ScopeHandler: AddNpcToScope received {Count} objects.", npcCount);

            int currentPacketOffset = firstOffset;

            for (int i = 0; i < npcCount; i++)
            {
                if (currentPacketOffset + dataSize > packet.Length)
                {
                    _logger.LogWarning("ScopeHandler: Packet too short for NPC data at index {Index}.", i);
                    break;
                }

                // Season 6 appends EffectCount bytes to each fixed NPC record.
                // They must be skipped even though scope buff application is separate.
                int extraEffects = _targetVersion == TargetProtocolVersion.Season6
                    ? packet.Span[currentPacketOffset + dataSize - 1]
                    : 0;
                if (currentPacketOffset + dataSize + extraEffects > packet.Length)
                {
                    _logger.LogWarning("ScopeHandler: Packet too short for NPC effects at index {Index}.", i);
                    break;
                }

                var (rawId, type, x, y, direction) = readNpc(packet.Slice(currentPacketOffset));
                currentPacketOffset += dataSize + extraEffects;

                ushort maskedId = (ushort)(rawId & 0x7FFF);
                string name = NpcDatabase.GetNpcName(type);

                _monsterNameOverrides.TryRemove(maskedId, out _);
                QueueNpcSpawn(_scopeManager.AddOrUpdateNpcInScope(
                    maskedId, rawId, x, y, type, name, direction: (byte)MapServerDirection(direction)));
            }
        }

        internal static int PendingNpcSpawnWorkCount =>
            _npcSpawnQueue.Count + Math.Max(0, Volatile.Read(ref _npcSpawnsInFlight));

        internal static bool HasPendingNpcSpawnWork => PendingNpcSpawnWorkCount > 0;

        internal static void PumpNpcSpawnQueue(WalkableWorldControl world, int maxPerFrame = MaxNpcSpawnsPerFrame)
        {
            if (world == null || world.Status != GameControlStatus.Ready)
            {
                return;
            }

            var handler = _activeInstance;
            if (handler == null || world.MapId != handler._characterState.MapId)
            {
                return;
            }

            // Reconciliation is internally throttled and per-world spawn tracking
            // prevents duplicates even while other NPCs are still loading. Running it here
            // avoids starving a missing stationary NPC behind unrelated spawn work.
            handler.ReconcileMissingScopedNpcs(world);

            if (_npcSpawnQueue.IsEmpty)
            {
                return;
            }

            int startedThisFrame = 0;
            while (startedThisFrame < maxPerFrame
                && Volatile.Read(ref _npcSpawnsInFlight) < MaxConcurrentNpcSpawns
                && _npcSpawnQueue.TryDequeue(out var request))
            {
                if (world.WorldInstanceId != request.WorldId ||
                    !ReferenceEquals(handler._scopeManager.GetScopeObjectByMaskedId(request.Npc.Id), request.Npc))
                {
                    _scheduledNpcSpawns.TryRemove(request, out _);
                    continue;
                }

                startedThisFrame++;
                _ = handler.StartNpcSpawnAsync(request, world);
            }
        }

        private void ReconcileMissingScopedNpcs(WalkableWorldControl world)
        {
            long now = Environment.TickCount64;
            long next = Volatile.Read(ref _nextNpcScopeReconcileTick);
            if (now < next)
                return;

            if (Interlocked.CompareExchange(
                    ref _nextNpcScopeReconcileTick,
                    now + NpcScopeReconcileIntervalMs,
                    next) != next)
            {
                return;
            }

            int queued = 0;
            foreach (var scopeObject in _scopeManager.GetScopeItems(ScopeObjectType.Npc))
            {
                if (scopeObject is not NpcScopeObject npc)
                    continue;

                ushort maskedId = (ushort)(npc.Id & 0x7FFF);
                if (world.TryGetWalkerById(maskedId, out WalkerObject existing) &&
                    ReferenceEquals(existing.ScopeEntry, npc))
                {
                    bool readyExisting =
                        ReferenceEquals(existing.World, world) &&
                        existing.Status == GameControlStatus.Ready &&
                        world.Objects.Contains(existing);

                    if (readyExisting)
                    {
                        if (existing.Hidden || !world.IsObjectVisibleInSnapshot(existing))
                        {
                            world.ActivateObjectForRendering(
                                existing,
                                forceFullVisibilityRebuild: true);
                        }

                        // An idle walker that is not on the server's tile missed a walk: walk it there.
                        if (!existing.IsMoving && !existing.MovementIntent && existing.IsAlive())
                        {
                            var scopeTile = new Vector2(npc.PositionX, npc.PositionY);
                            float drift = MathF.Max(MathF.Abs((int)existing.Location.X - scopeTile.X),
                                MathF.Abs((int)existing.Location.Y - scopeTile.Y));
                            if (drift > 1f)
                                existing.MoveFromServerWalk(scopeTile);
                        }

                        continue;
                    }

                    bool initializationStillPending =
                        ReferenceEquals(existing.World, world) &&
                        existing.Status is GameControlStatus.NonInitialized or GameControlStatus.Initializing &&
                        world.IsObjectInitializationPending(existing);

                    if (initializationStillPending)
                        continue;

                    world.RemoveObject(existing);
                    if (existing.Status != GameControlStatus.Disposed)
                        existing.Dispose();
                }

                QueueNpcSpawn(npc, world);
                queued++;
            }

            if (queued > 0)
            {
                _logger.LogInformation(
                    "Reconciled {Count} scoped NPC/monster entries missing from the ready world.",
                    queued);
            }
        }

        private static bool IsSpawnTargetWorldValid(WalkableWorldControl world, ushort mapId)
        {
            return world != null &&
                   world.Status == GameControlStatus.Ready &&
                   world.MapId == mapId &&
                   ReferenceEquals(world.Scene?.World, world);
        }

        private async Task StartNpcSpawnAsync(NpcSpawnRequest request, WalkableWorldControl world)
        {
            Interlocked.Increment(ref _npcSpawnsInFlight);
            try
            {
                await ProcessNpcSpawnAsync(request.Npc, world).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ScopeHandler: Error processing NPC/Monster spawn {SpawnId:X4}.", request.Npc.Id);
            }
            finally
            {
                _scheduledNpcSpawns.TryRemove(request, out _);
                Interlocked.Decrement(ref _npcSpawnsInFlight);
            }
        }

        private async Task ProcessNpcSpawnAsync(NpcScopeObject npc, WalkableWorldControl worldRef)
        {
            ushort maskedId = npc.Id;
            ushort rawId = npc.RawId;
            ushort type = npc.TypeNumber;
            ushort mapId = npc.MapId;
            if (!IsSpawnTargetWorldValid(worldRef, mapId) ||
                !ReferenceEquals(_scopeManager.GetScopeObjectByMaskedId(maskedId), npc))
                return;

            if (!NpcDatabase.TryGetNpcType(type, out var npcClassType))
            {
                _logger.LogWarning("ScopeHandler: NPC type not found in NpcDatabase for TypeID {TypeId}.", type);
                return;
            }

            if (!(Activator.CreateInstance(npcClassType) is WalkerObject obj))
            {
                _logger.LogWarning("ScopeHandler: Could not create instance of NPC type {NpcClassType} for TypeID {TypeId}.", npcClassType, type);
                return;
            }

            // Configure the object's properties
            obj.NetworkId = maskedId;
            obj.ScopeEntry = npc;
            if (obj is MonsterObject summoned)
                summoned.IsSummoned = npc.IsSummoned;
            if (obj is MonsterObject named && _monsterNameOverrides.TryGetValue(maskedId, out var nameOverride))
            {
                named.DisplayNameOverride = nameOverride.Name;
                named.IsTransformedPlayer = nameOverride.IsPlayer;
            }
            obj.Location = new Vector2(npc.PositionX, npc.PositionY);
            obj.Direction = (Client.Main.Models.Direction)npc.Direction;
            obj.World = worldRef;
            obj.Hidden = true;

            // Load assets in background
            try
            {
                await obj.Load();
                await obj.PrepareGpuTexturesForFirstFrameAsync().ConfigureAwait(false);

                if (obj.Status != GameControlStatus.Ready)
                {
                    throw new InvalidOperationException(
                        $"NPC/Monster {maskedId:X4} ({obj.GetType().Name}) finished Load() with status {obj.Status}.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ScopeHandler: Error loading NPC/Monster {MaskedId:X4} ({WalkerType}).", maskedId, obj.GetType().Name);
                MuGame.ScheduleOnMainThread(() => obj.Dispose());
                return;
            }

            if (!ReferenceEquals(_scopeManager.GetScopeObjectByMaskedId(maskedId), npc))
            {
                MuGame.ScheduleOnMainThread(() => obj.Dispose());
                return;
            }

            // Keep the spawn marked as scheduled until the main-thread insertion has
            // completed. Otherwise the reconciliation pass can enqueue the same NPC again
            // in the small window between background loading and world insertion.
            var insertionCompletion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            MuGame.ScheduleOnMainThread(() =>
            {
                try
                {
                    if (!TryPublishWalker(worldRef, obj))
                    {
                        obj.Dispose();
                        insertionCompletion.TrySetResult(false);
                        return;
                    }

                    if ((rawId & 0x8000) != 0 && obj is MonsterObject monster &&
                        obj.Model?.Actions != null &&
                        (int)MonsterActionType.Appear < obj.Model.Actions.Length &&
                        obj.Model.Actions[(int)MonsterActionType.Appear] != null)
                    {
                        monster.PlayAction((ushort)MonsterActionType.Appear);
                        monster.OnAppearAnimationStart();
                    }
                    else if (obj is Nightmare nightmare && IsNightmareTeleportSpawn(rawId, type, mapId))
                    {
                        nightmare.PlayTeleport(arriving: true);
                    }

                    insertionCompletion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    WorldMutationQueue.RemoveAndDispose(worldRef, obj);
                    insertionCompletion.TrySetException(ex);
                }
            }, MainThreadDispatcher.WorkPriority.High, $"ProcessNpcSpawn.Publish.{maskedId:X4}");

            bool inserted = await insertionCompletion.Task.ConfigureAwait(false);
            if (!inserted)
                return;

            await MuGame.YieldToNextFrameAsync(
                $"ProcessNpcSpawn.Activate.{maskedId:X4}",
                MainThreadDispatcher.WorkPriority.High);

            if (IsSpawnTargetWorldValid(worldRef, mapId) &&
                ReferenceEquals(_scopeManager.GetScopeObjectByMaskedId(maskedId), npc) &&
                worldRef.FindWalkerById(maskedId) == obj)
            {
                worldRef.ActivateObjectForRendering(obj, forceFullVisibilityRebuild: true);
            }
            else
            {
                worldRef.RemoveObject(obj);
                obj.Dispose();
            }
        }

        private readonly record struct NpcSpawnRequest(long WorldId, NpcScopeObject Npc);
        private readonly record struct PlayerSpawnRequest(WalkableWorldControl World, PlayerScopeObject Player);

        [PacketHandler(0x25, PacketRouter.NoSubCode)]
        public async Task HandleAppearanceChangedAsync(Memory<byte> packet)
        {
            try
            {
                const byte UNEQUIP_MARKER = 0xFF;
                const ushort ID_MASK = 0x7FFF;

                var span = packet.Span;

                // Season 6 servers can send two variants:
                // - Standard AppearanceChanged (length 13): player id + 8 bytes packed item appearance.
                // - AppearanceChangedExtended (length 14): explicit slot/group/number/level fields.
                if (span.Length == 14)
                {
                    const int EXT_PLAYER_ID_OFFSET = 4;
                    const int EXT_ITEM_SLOT_OFFSET = 6;
                    const int EXT_ITEM_GROUP_OFFSET = 7;
                    const int EXT_ITEM_NUMBER_OFFSET = 8;
                    const int EXT_ITEM_LEVEL_OFFSET = 10;
                    const int EXT_EXCELLENT_FLAGS_OFFSET = 11;
                    const int EXT_ANCIENT_DISCRIMINATOR_OFFSET = 12;
                    const int EXT_SET_COMPLETE_OFFSET = 13;

                    ushort extRawKey = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(EXT_PLAYER_ID_OFFSET, 2));
                    ushort extMaskedId = (ushort)(extRawKey & ID_MASK);

                    byte extItemSlot = span[EXT_ITEM_SLOT_OFFSET];
                    byte extItemGroup = span[EXT_ITEM_GROUP_OFFSET];

                    if (extItemGroup == UNEQUIP_MARKER)
                    {
                        await HandleUnequipAsync(extMaskedId, extItemSlot);
                        return;
                    }

                    ushort extItemNumber = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(EXT_ITEM_NUMBER_OFFSET, 2));
                    byte extItemLevel = span[EXT_ITEM_LEVEL_OFFSET];
                    byte extExcellentFlags = span[EXT_EXCELLENT_FLAGS_OFFSET];
                    byte extAncientDiscriminator = span[EXT_ANCIENT_DISCRIMINATOR_OFFSET];
                    bool extIsAncientSetComplete = span[EXT_SET_COMPLETE_OFFSET] != 0;

                    const int EXT_MAX_ITEM_INDEX = 512;
                    int extFinalItemType = (extItemGroup * EXT_MAX_ITEM_INDEX) + extItemNumber;

                    _logger.LogDebug("Parsed AppearanceChangedExtended for ID {Id:X4}: Slot={Slot}, Group={Group}, Number={Number}, Type={Type}, Level={Level}",
                        extMaskedId, extItemSlot, extItemGroup, extItemNumber, extFinalItemType, extItemLevel);

                    _logger.LogDebug("[ScopeHandler] AppearanceChangedExtended ID {Id:X4}: ExcFlags=0x{ExcFlags:X2}, AncDisc=0x{AncDisc:X2}, SetComplete={SetComplete}",
                        extMaskedId, extExcellentFlags, extAncientDiscriminator, extIsAncientSetComplete);

                    await HandleEquipAsync(extMaskedId, extItemSlot, extItemGroup, extItemNumber, extFinalItemType, extItemLevel,
                        itemOptions: 0, extExcellentFlags, extAncientDiscriminator, extIsAncientSetComplete);
                    return;
                }

                // Standard packed variant.
                const int STD_MIN_LENGTH = 7; // header(3) + id(2) + at least 2 bytes of item data
                const int STD_PLAYER_ID_OFFSET = 3;
                const int STD_ITEM_DATA_OFFSET = 5;
                const int WEAPON_SLOT_THRESHOLD = 2;
                const int WEAPON_GROUP = 0;
                const int ARMOR_GROUP_OFFSET = 5;

                if (span.Length < STD_MIN_LENGTH)
                {
                    _logger.LogWarning("AppearanceChanged packet (0x25) too short: {Length}.", span.Length);
                    return;
                }

                ushort stdRawKey = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(span.Slice(STD_PLAYER_ID_OFFSET, 2));
                ushort stdMaskedId = (ushort)(stdRawKey & ID_MASK);

                var itemData = span.Slice(STD_ITEM_DATA_OFFSET);
                if (itemData.Length < 2)
                {
                    _logger.LogWarning("AppearanceChanged packet (0x25) item data too short: {Length}.", itemData.Length);
                    return;
                }

                byte itemSlot = (byte)((itemData[1] >> 4) & 0x0F);

                if (itemData[0] == UNEQUIP_MARKER)
                {
                    await HandleUnequipAsync(stdMaskedId, itemSlot);
                    return;
                }

                byte glowLevel = (byte)(itemData[1] & 0x0F);

                ushort itemNumber = itemData[0];
                byte itemGroup;

                if (itemSlot < WEAPON_SLOT_THRESHOLD)
                {
                    // For weapon slots the group is encoded in itemData[2] high nibble,
                    // and the item number high bits in its low nibble (same layout as viewport equipment).
                    if (itemData.Length > 2)
                    {
                        itemGroup = (byte)((itemData[2] >> 4) & 0x0F);
                        itemNumber = (ushort)(itemNumber | ((itemData[2] & 0x0F) << 8));
                    }
                    else
                    {
                        itemGroup = (byte)WEAPON_GROUP;
                    }
                }
                else
                {
                    itemGroup = (byte)(itemSlot + ARMOR_GROUP_OFFSET);
                }

                byte itemLevel = ConvertGlowToItemLevel(glowLevel);

                byte itemOptions = itemData.Length > 3 ? itemData[3] : (byte)0;
                byte excellentFlags = itemData.Length > 4 ? itemData[4] : (byte)0;
                byte ancientDiscriminator = itemData.Length > 5 ? itemData[5] : (byte)0;
                bool isAncientSetComplete = itemData.Length > 6 && itemData[6] != 0;

                const int MAX_ITEM_INDEX = 512;
                int finalItemType = (itemGroup * MAX_ITEM_INDEX) + itemNumber;

                _logger.LogDebug("Parsed AppearanceChanged for ID {Id:X4}: Slot={Slot}, Group={Group}, Number={Number}, Type={Type}, Level={Level}",
                    stdMaskedId, itemSlot, itemGroup, itemNumber, finalItemType, itemLevel);

                _logger.LogDebug("[ScopeHandler] AppearanceChanged ID {Id:X4}: ExcFlags=0x{ExcFlags:X2}, AncDisc=0x{AncDisc:X2}, SetComplete={SetComplete}",
                    stdMaskedId, excellentFlags, ancientDiscriminator, isAncientSetComplete);

                await HandleEquipAsync(stdMaskedId, itemSlot, itemGroup, itemNumber, finalItemType, itemLevel,
                    itemOptions, excellentFlags, ancientDiscriminator, isAncientSetComplete);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing AppearanceChanged (0x25).");
            }
        }

        private Task HandleUnequipAsync(ushort maskedId, byte itemSlot)
        {
            MuGame.ScheduleOnMainThread(async () =>
            {
                if (MuGame.Instance.ActiveScene?.World is not WorldControl world)
                {
                    _logger.LogWarning("No world available for unequip operation");
                    return;
                }

                if (world.TryGetWalkerById(maskedId, out var walker) && walker is PlayerObject player)
                {
                    try
                    {
                        await player.UpdateEquipmentSlotAsync(itemSlot, null);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error unequipping item from slot {Slot}", itemSlot);
                    }
                }
                else
                {
                    _logger.LogWarning("Player with ID {Id:X4} not found for unequip operation", maskedId);
                }
            });
            return Task.CompletedTask;
        }

        private Task HandleEquipAsync(ushort maskedId, byte itemSlot, byte itemGroup, ushort itemNumber,
            int finalItemType, byte itemLevel, byte itemOptions, byte excellentFlags,
            byte ancientDiscriminator, bool isAncientSetComplete)
        {
            MuGame.ScheduleOnMainThread(async () =>
            {
                if (MuGame.Instance.ActiveScene?.World is not WorldControl world) return;

                if (world.TryGetWalkerById(maskedId, out var walker) && walker is PlayerObject player)
                {
                    var equipmentData = new EquipmentSlotData
                    {
                        ItemGroup = itemGroup,
                        ItemNumber = itemNumber,
                        ItemType = finalItemType,
                        ItemLevel = itemLevel,
                        ItemOptions = itemOptions,
                        ExcellentFlags = excellentFlags,
                        AncientDiscriminator = ancientDiscriminator,
                        IsAncientSetComplete = isAncientSetComplete
                    };

                    await player.UpdateEquipmentSlotAsync(itemSlot, equipmentData);
                }
                else
                {
                    _logger.LogWarning("Player with ID {Id:X4} not found in scope.", maskedId);
                }
            });
            return Task.CompletedTask;
        }

        [PacketHandler(0x11, PacketRouter.NoSubCode)] // ObjectHit / ObjectGotHit
        public Task HandleObjectHitAsync(Memory<byte> packet)
        {
            try
            {
                bool logHit = _logger.IsEnabled(LogLevel.Debug);
                if (logHit)
                    RecordHitPacket(packet.Span);

                bool isExtendedPacket = packet.Length >= ObjectHitExtended.Length;
                ushort rawId;
                uint healthDmg;
                uint shieldDmg;
                DamageKind damageKind;
                bool isDoubleDamage;
                bool isTripleDamage;
                byte? healthStatus = null;
                byte? shieldStatus = null;

                if (isExtendedPacket)
                {
                    var extended = new ObjectHitExtended(packet);
                    rawId = extended.ObjectId;
                    healthDmg = extended.HealthDamage;
                    shieldDmg = extended.ShieldDamage;
                    damageKind = extended.Kind;
                    isDoubleDamage = extended.IsDoubleDamage;
                    isTripleDamage = extended.IsTripleDamage;
                    healthStatus = extended.HealthStatus;
                    shieldStatus = extended.ShieldStatus;
                }
                else
                {
                    if (packet.Length < ObjectHit.Length)
                    {
                        _logger.LogWarning("ObjectHit packet (0x11) too short: {Length}", packet.Length);
                        return Task.CompletedTask;
                    }

                    var hitInfo = new ObjectHit(packet);
                    rawId = hitInfo.ObjectId;
                    healthDmg = hitInfo.HealthDamage;
                    shieldDmg = hitInfo.ShieldDamage;
                    damageKind = hitInfo.Kind;
                    isDoubleDamage = hitInfo.IsDoubleDamage;
                    isTripleDamage = hitInfo.IsTripleDamage;
                }

                ushort maskedId = (ushort)(rawId & 0x7FFF);
                ulong totalDmg = (ulong)healthDmg + shieldDmg;

                float? healthFraction = null;
                float? shieldFraction = null;
                const float statusScale = 1f / 250f; // Extended status uses 250 for full and 255 for unknown.

                if (healthStatus is { } hs && hs != byte.MaxValue)
                {
                    healthFraction = Math.Clamp(hs * statusScale, 0f, 1f);
                }
                else if (logHit)
                {
                    if (healthStatus.HasValue)
                        _logger.LogDebug("ObjectHit 0x11: HealthStatus unknown (0xFF) for {Id:X4}.", maskedId);
                    else
                        _logger.LogDebug("ObjectHit 0x11: HealthStatus missing (short packet) for {Id:X4}.", maskedId);
                }

                if (shieldStatus is { } ss && ss != byte.MaxValue)
                {
                    shieldFraction = Math.Clamp(ss * statusScale, 0f, 1f);
                }

                if (logHit)
                {
                    string objectName = _scopeManager.TryGetScopeObjectName(maskedId, out var nm) ? (nm ?? "Object") : "Object";
                    _logger.LogDebug(
                        "💥 {ObjectName} (ID: {Id:X4}) received hit: HP {HpDmg}, SD {SdDmg}, Type: {DamageKind}, 2x: {IsDouble}, 3x: {IsTriple}",
                        objectName, maskedId, healthDmg, shieldDmg, damageKind, isDoubleDamage, isTripleDamage);
                }

                var hitEntry = _scopeManager.GetScopeObjectByMaskedId(maskedId);
                long generation = _scopeManager.CurrentWorldGeneration;

                // Display floating damage text on the main thread
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (!TryGetEventWorld(generation, out var world))
                        return;

                    WalkerObject target;
                    if (maskedId == _characterState.Id)
                    {
                        EnsureNearbyScopedNpcsMaterialized(world);
                        target = world.Walker;
                        if (target == null)
                        {
                            _logger.LogWarning("Local player (ID {Id:X4}) hit but walker is null.", maskedId);
                            return;
                        }
                    }
                    else if (!world.TryGetWalkerById(maskedId, out target) ||
                             !ReferenceEquals(target.ScopeEntry, hitEntry))
                    {
                        _logger.LogWarning("Cannot find walker {Id:X4} to show damage text.", maskedId);
                        return;
                    }

                    if (target is MonsterObject monster)
                    {
                        monster.UpdateHealthFractions(healthFraction, shieldFraction, healthDmg, shieldDmg);
                        if (totalDmg > 0 && !monster.IsDead)
                        {
                            monster.SpawnHitEffect();
                            monster.OnReceiveDamage();
                            // Preserve either normal attack while reacting to the hit.
                            if (monster.CurrentAction != (int)MonsterActionType.Attack1 &&
                                monster.CurrentAction != (int)MonsterActionType.Attack2 &&
                                monster.CurrentAction != (int)MonsterActionType.Shock)
                                monster.PlayAction((byte)MonsterActionType.Shock);
                        }
                    }
                    else if (totalDmg > 0 && target is PlayerObject hitPlayer && world.Walker != null &&
                             !hitPlayer.SuppressesHitReaction)
                    {
                        PlayPlayerHitSound(hitPlayer, world);
                    }

                    // This setting controls only floating text, not health or hit reactions.
                    if (!_settings.PacketLogging.ShowDamage)
                        return;

                    // Use server-provided damage type for authentic MU Online colors
                    Color dmgColor;
                    string dmgText;

                    if (totalDmg == 0)
                    {
                        dmgColor = Color.White;
                        dmgText = "Miss";
                    }
                    else
                    {
                        // Local player damage is always red, others use server-provided damage type colors
                        if (maskedId == _characterState.Id)
                        {
                            dmgColor = Color.Red;
                        }
                        else
                        {
                            // Map DamageKind to colors for other players/monsters
                            dmgColor = damageKind switch
                            {
                                DamageKind.NormalRed => Color.Orange,
                                DamageKind.IgnoreDefenseCyan => Color.Cyan,
                                DamageKind.ExcellentLightGreen => Color.LightGreen,
                                DamageKind.CriticalBlue => Color.DeepSkyBlue,
                                DamageKind.ReflectedLightPink => Color.LightPink,
                                DamageKind.PoisonDarkGreen => Color.DarkGreen,
                                DamageKind.DarkPink => Color.DeepPink,
                                DamageKind.White => Color.White,
                                _ => Color.Red // fallback to normal red
                            };
                        }

                        // Add damage multiplier indicators for double/triple damage
                        string multiplier = "";
                        if (isTripleDamage)
                            multiplier = "!!!";
                        else if (isDoubleDamage)
                            multiplier = "!!";

                        dmgText = $"{totalDmg}{multiplier}";
                    }

                    var txt = DamageTextObject.Rent(
                        dmgText,
                        maskedId,
                        dmgColor
                    );
                    WorldMutationQueue.Add(world, txt);
                    if (logHit)
                        _logger.LogDebug("Spawned DamageTextObject '{Text}' for {Id:X4}", txt.Text, maskedId);
                });

                // Update local player's health/shield
                if (maskedId == _characterState.Id)
                {
                    uint currentHpBeforeHit = _characterState.CurrentHealth;
                    uint currentSdBeforeHit = _characterState.CurrentShield;
                    uint newHp = currentHpBeforeHit - Math.Min(currentHpBeforeHit, healthDmg);
                    uint newSd = currentSdBeforeHit - Math.Min(currentSdBeforeHit, shieldDmg);
                    _characterState.UpdateCurrentHealthShield(newHp, newSd);

                    if (totalDmg > 0)
                    {
                        MuGame.ScheduleOnMainThread(() =>
                        {
                            if (TryGetEventWorld(generation, out var hitWorld) && hitWorld.Walker is PlayerObject hero)
                                hero.OnPlayerTookDamage();
                        });
                    }

                    if (newHp == 0 && currentHpBeforeHit > 0)
                    {
                        _logger.LogWarning("💀 Local player (ID: {Id:X4}) died!", maskedId);
                        MuGame.ScheduleOnMainThread(() =>
                        {
                            if (TryGetEventWorld(generation, out var walkableWorld) && walkableWorld.Walker != null)
                            {
                                var localPlayer = walkableWorld.Walker;

                                if (localPlayer is PlayerObject playerObj)
                                {
                                    playerObj.IsResting = false;
                                    playerObj.IsSitting = false;
                                    playerObj.RestPlaceTarget = null;
                                    playerObj.SitPlaceTarget = null;
                                }

                                localPlayer.PlayAction((ushort)PlayerAction.PlayerDie1);
                                _logger.LogDebug("Triggered PlayerDie1 animation for local player.");
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing ObjectHit (0x11).");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x20, PacketRouter.NoSubCode)] // ItemsDropped / MoneyDropped075
        public Task HandleItemsDroppedAsync(Memory<byte> packet)
        {
            try
            {
                ParseAndAddDroppedItemsToScope(packet);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing ItemsDropped (20).");
            }
            return Task.CompletedTask;
        }

        private void ParseAndAddDroppedItemsToScope(Memory<byte> packet)
        {
            const int prefixSize = 5; // C2 header and count
            const int entryHeaderSize = 4; // id, x, y
            var span = packet.Span;
            if (span.Length < prefixSize || span[0] is not (0xC2 or 0xC4) || span[3] != 0x20 ||
                BinaryPrimitives.ReadUInt16BigEndian(span[1..]) != span.Length)
            {
                _logger.LogWarning("Invalid ItemsDropped header ({Length} bytes).", span.Length);
                return;
            }

            int count = span[4];
            // OpenMU sends Zen separately under the same code. Its 24-bit amount has
            // different offsets in 0.75 and 0.97/classic. Extended Zen uses 0x2F.
            uint? zen = null;
            if (count == 1 && _targetVersion == TargetProtocolVersion.Version075 &&
                span.Length == MoneyDropped075.Length && span[9] == 0xEF)
            {
                MoneyDropped075 money = packet;
                zen = money.Amount;
            }
            else if (count == 1 && _targetVersion != TargetProtocolVersion.Version075 && !_useExtendedWalkAndItemFormat &&
                     span.Length == MoneyDropped.Length && span[9] == 15 && (span[14] >> 4) == 14)
            {
                MoneyDropped money = packet;
                zen = money.Amount;
            }

            if (zen is uint amount)
            {
                ushort rawId = BinaryPrimitives.ReadUInt16BigEndian(span[5..]);
                ushort maskedId = (ushort)(rawId & 0x7FFF);
                var money = _scopeManager.AddOrUpdateMoneyInScope(maskedId, rawId, span[7], span[8], amount);
                _logger.LogDebug("Dropped Money: Amount={Amount}, ID={Id:X4}", amount, maskedId);
                EnqueueDroppedItemProcessing(money, maskedId, "Sound/pDropMoney.wav", (rawId & 0x8000) != 0);
                return;
            }

            int payloadLength = span.Length - prefixSize;
            int fixedSize = _targetVersion switch
            {
                TargetProtocolVersion.Version075 => payloadLength == count * (entryHeaderSize + 7) ? 7 : 3,
                TargetProtocolVersion.Version097 => payloadLength == count * (entryHeaderSize + 11) ? 11 : 4,
                TargetProtocolVersion.Season6 => _useExtendedWalkAndItemFormat ? 0 : 12,
                _ => -1
            };

            // Validate every boundary before publishing a drop. The one-byte count
            // bounds the temporary length table to 255 bytes.
            Span<byte> lengths = stackalloc byte[count];
            int offset = prefixSize;
            for (int i = 0; i < count; i++)
            {
                offset += entryHeaderSize;
                int length = fixedSize;
                if (offset > span.Length || length < 0 ||
                    (length == 0 && !ItemDataParser.TryGetExtendedItemLength(span[offset..], out length)) ||
                    length > span.Length - offset)
                {
                    _logger.LogWarning("Invalid dropped item at index {Index}.", i);
                    return;
                }
                lengths[i] = (byte)length;
                offset += length;
            }
            if (offset != span.Length)
            {
                _logger.LogWarning("Unexpected trailing data in ItemsDropped ({Count} items).", count);
                return;
            }

            offset = prefixSize;
            for (int i = 0; i < count; i++)
            {
                ushort rawId = BinaryPrimitives.ReadUInt16BigEndian(span[offset..]);
                ushort maskedId = (ushort)(rawId & 0x7FFF);
                byte x = span[offset + 2];
                byte y = span[offset + 3];
                offset += entryHeaderSize;
                ReadOnlySpan<byte> data = span.Slice(offset, lengths[i]);
                offset += lengths[i];
                if (data.Length is 3 or 4)
                    data = ItemDataParser.ReadStoredItem(data, _targetVersion);

                var item = _scopeManager.AddOrUpdateItemInScope(maskedId, rawId, x, y, data);
                _logger.LogDebug("Dropped Item: ID={Id:X4}, DataLen={Len}", maskedId, data.Length);
                ItemDataParser.TryGetGroupAndNumber(data, out var group, out var number);
                string soundPath = ItemDatabase.IsGemstone(group, number)
                    ? "Sound/Jewel_Sound.wav"
                    : ItemDatabase.IsStandardJewel(group, number)
                        ? "Sound/eGem.wav"
                        : "Sound/pDropItem.wav";
                EnqueueDroppedItemProcessing(item, maskedId, soundPath, (rawId & 0x8000) != 0);
            }
        }

        [PacketHandler(0x21, PacketRouter.NoSubCode)] // ItemDropRemoved
        public Task HandleItemDropRemovedAsync(Memory<byte> packet)
        {
            try
            {
                ParseAndRemoveDroppedItemsFromScope(packet);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing ItemDropRemoved (0x21).");
            }
            return Task.CompletedTask;
        }

        private void ParseAndRemoveDroppedItemsFromScope(Memory<byte> packet)
        {
            const int headerSize = 4;
            const int prefix = headerSize + 1;   // +count

            if (packet.Length < prefix)
            {
                _logger.LogWarning("ItemDropRemoved packet too short: {Length}", packet.Length);
                return;
            }

            var removed = new ItemDropRemoved(packet);
            byte count = removed.ItemCount;
            _logger.LogDebug("Received ItemDropRemoved: {Count} objects.", count);

            const int idSize = 2;
            int expectedLen = prefix + count * idSize;
            if (packet.Length < expectedLen)
            {
                count = (byte)((packet.Length - prefix) / idSize);
                _logger.LogWarning("Packet shorter than expected – adjusted removal count to {Count}.", count);
            }

            long generation = _scopeManager.CurrentWorldGeneration;
            var objectsToRemove = new List<ushort>(count);

            for (int i = 0; i < count; i++)
            {
                try
                {
                    var entry = removed[i];
                    ushort rawId = entry.Id;
                    ushort masked = (ushort)(rawId & 0x7FFF);

                    if (_scopeManager.GetScopeObjectByMaskedId(masked) is PlayerScopeObject or NpcScopeObject)
                        continue;

                    _pendingDrops.TryRemove(masked, out _);
                    _scopeManager.RemoveObjectFromScope(masked);
                    objectsToRemove.Add(masked);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing dropped item removal at idx {Idx}.", i);
                }
            }

            // Remove objects on main thread in one batched action.
            MuGame.ScheduleOnMainThread(() =>
            {
                if (!TryGetEventWorld(generation, out var world)) return;

                foreach (var masked in objectsToRemove)
                {
                    var obj = world.FindDroppedItemById(masked);
                    if (obj != null && !obj.Represents(_scopeManager.GetScopeObjectByMaskedId(masked)))
                    {
                        WorldMutationQueue.RemoveAndRecycle(world, obj);
                        _logger.LogDebug("Removed DroppedItemObject {Id:X4} from world (scope gone).", masked);
                    }
                }
            });
        }

        [PacketHandler(0x2F, PacketRouter.NoSubCode)] // MoneyDroppedExtended
        public Task HandleMoneyDroppedExtendedAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < MoneyDroppedExtended.Length)
                {
                    _logger.LogWarning("MoneyDroppedExtended packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }
                var drop = new MoneyDroppedExtended(packet);
                ushort raw = drop.Id;
                ushort masked = (ushort)(raw & 0x7FFF);
                uint amount = drop.Amount;
                byte x = drop.PositionX;
                byte y = drop.PositionY;
                bool isFreshDrop = drop.IsFreshDrop;

                var entry = _scopeManager.AddOrUpdateMoneyInScope(masked, raw, x, y, amount);
                _logger.LogDebug("💰 MoneyDroppedExtended: ID={Id:X4}, Amount={Amount}, Pos=({X},{Y})", masked, amount, x, y);
                EnqueueDroppedItemProcessing(
                    entry,
                    masked,
                    "Sound/pDropMoney.wav",
                    isFreshDrop);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing MoneyDroppedExtended (0x2F).");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0x14, PacketRouter.NoSubCode)] // MapObjectOutOfScope
        public Task HandleMapObjectOutOfScopeAsync(Memory<byte> packet)
        {
            var outPkt = new MapObjectOutOfScope(packet);
            int count = outPkt.ObjectCount;
            ushort selfId = (ushort)(_characterState.Id & 0x7FFF);
            long generation = _scopeManager.CurrentWorldGeneration;
            var objectsToRemove = new List<ushort>(count);

            for (int i = 0; i < count; i++)
            {
                ushort raw = outPkt[i].Id;
                ushort masked = (ushort)(raw & 0x7FFF);
                if (masked == selfId && selfId != 0 && selfId != 0x7FFF)
                {
                    _logger.LogDebug("Ignoring OutOfScope for local player ID {Id:X4}.", masked);
                    continue;
                }

                objectsToRemove.Add(masked);
                _monsterNameOverrides.TryRemove(masked, out _);
                _networkManager.GetGensManager().RemovePlayer(masked);
                _scopeManager.RemoveObjectFromScope(masked);
            }

            // A fresh spawn can publish at higher priority than this removal.
            MuGame.ScheduleOnMainThread(() =>
            {
                if (!TryGetEventWorld(generation, out var world))
                    return;

                foreach (var masked in objectsToRemove)
                {
                    var current = _scopeManager.GetScopeObjectByMaskedId(masked);
                    RemoveStaleWalker(world, world.FindWalkerById(masked), current);

                    var drop = world.FindDroppedItemById(masked);
                    if (drop != null && !drop.Represents(current))
                        WorldMutationQueue.RemoveAndRecycle(world, drop);
                }
            });

            return Task.CompletedTask;
        }

        private static void RemoveStaleWalker(WalkableWorldControl world, WalkerObject walker, ScopeObject current)
        {
            if (walker != null && walker != world.Walker && ReferenceEquals(walker.World, world) &&
                (current == null || !ReferenceEquals(walker.ScopeEntry, current)))
                WorldMutationQueue.RemoveAndDispose(world, walker);
        }

        [PacketHandler(0x15, PacketRouter.NoSubCode)] // ObjectMoved
        public Task HandleObjectMovedAsync(Memory<byte> packet)
        {
            ushort maskedId = 0xFFFF;
            try
            {
                if (packet.Length < ObjectMoved.Length)
                {
                    _logger.LogWarning("ObjectMoved packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                var move = new ObjectMoved(packet);
                ushort raw = move.ObjectId;
                maskedId = (ushort)(raw & 0x7FFF);
                byte x = move.PositionX;
                byte y = move.PositionY;
                _logger.LogDebug("Parsed ObjectMoved: ID={Id:X4}, Pos=({X},{Y})", maskedId, x, y);

                _scopeManager.TryUpdateScopeObjectPosition(maskedId, x, y);

                // Ignore old corrections if a newer spawn has already reused this ID.
                var movedEntry = _scopeManager.GetScopeObjectByMaskedId(maskedId);
                long generation = _scopeManager.CurrentWorldGeneration;
                if (maskedId == _characterState.Id && !_networkManager.UpdateHeroPosition(maskedId, x, y, generation))
                    return Task.CompletedTask;

                MuGame.ScheduleOnMainThread(() =>
                {
                    if (TryGetEventWorld(generation, out var world))
                    {
                        var objToMove = world.FindWalkerById(maskedId);
                        if (objToMove != null && (objToMove == world.Walker || ReferenceEquals(objToMove.ScopeEntry, movedEntry)))
                        {
                            objToMove.Location = new Vector2(x, y);
                            _logger.LogDebug("Updated visual position for {Type} {Id:X4}", objToMove.GetType().Name, maskedId);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing ObjectMoved (0x15).");
            }
            return Task.CompletedTask;
        }

        [PacketHandler(0xD4, PacketRouter.NoSubCode)] // ObjectWalked
        public Task HandleObjectWalkedAsync(Memory<byte> packet)
        {
            if (packet.Length < 7) return Task.CompletedTask;

            ushort raw;
            ushort maskedId;
            byte x, y;
            Vector2? source = null;

            if (_useExtendedWalkAndItemFormat && packet.Length >= ObjectWalkedExtended.GetRequiredSize(0))
            {
                // Server sends ObjectWalkedExtended for client versions >= 1.06.3 (e.g. 2.04d).
                // Bytes [5-6] = SourceX/Y, [7-8] = TargetX/Y.
                var walkExtended = new ObjectWalkedExtended(packet);
                raw = walkExtended.ObjectId;
                maskedId = (ushort)(raw & 0x7FFF);
                x = walkExtended.TargetX;
                y = walkExtended.TargetY;
                source = new Vector2(walkExtended.SourceX, walkExtended.SourceY);
            }
            else
            {
                // Server sends ObjectWalked for older client versions (e.g. 1.04d).
                // Bytes [5-6] = TargetX/Y directly.
                var walk = new ObjectWalked(packet);
                raw = walk.ObjectId;
                maskedId = (ushort)(raw & 0x7FFF);
                x = walk.TargetX;
                y = walk.TargetY;
            }

            _scopeManager.TryUpdateScopeObjectPosition(maskedId, x, y);
            var walkedEntry = _scopeManager.GetScopeObjectByMaskedId(maskedId);
            long generation = _scopeManager.CurrentWorldGeneration;
            if (maskedId == _characterState.Id && !_networkManager.UpdateHeroPosition(maskedId, x, y, generation))
                return Task.CompletedTask;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (!TryGetEventWorld(generation, out var world))
                    return;

                // ────────────────────────────────────────────────
                //  local player?  → do not override animation
                // ────────────────────────────────────────────────
                if (maskedId == _characterState.Id)
                {

                    var self = world.Walker;

                    if (self != null && self.NetworkId == maskedId)
                    {
                        // Mirror SourceMain behavior: while local movement is in progress,
                        // ignore delayed walk echoes from server to avoid "one-click-behind" movement.
                        if (self.MovementIntent || self.IsMoving)
                        {
                            return;
                        }

                        self.MoveTo(new Vector2(x, y), sendToServer: false, usePathfinding: false);
                        return;
                    }
                }

                if (!world.TryGetWalkerById(maskedId, out var walker) || !ReferenceEquals(walker.ScopeEntry, walkedEntry))
                {
                    _logger.LogTrace("HandleObjectWalked: Walker {Id:X4} not found.", maskedId);
                    return;
                }

                walker.MoveFromServerWalk(new Vector2(x, y), source);

                // Remote players: UpdateRemotePlayer picks the walk / run / weapon / mount action every frame
                // (SetPlayerWalk). Forcing the generic walk here restarted that action on every walk packet.
                if (walker is PlayerObject)
                {
                }
                else if (walker is MonsterObject)
                {
                    walker.PlayAction((ushort)MonsterActionType.Walk, fromServer: true);
                }
                else if (walker is NPCObject)
                {
                    const PlayerAction walkAction = PlayerAction.PlayerWalkMale;
                    if (walker.CurrentAction != (int)walkAction)
                        walker.PlayAction((ushort)walkAction, fromServer: true);
                }
            });

            return Task.CompletedTask;
        }


        private static WalkerObject ResolveDeathTarget(WalkableWorldControl world, WalkerObject walker,
            ScopeObject killedEntry, ScopeObject current)
        {
            if (walker == null || !ReferenceEquals(walker.World, world))
                return null;

            if (walker == world.Walker || ReferenceEquals(walker.ScopeEntry, killedEntry))
                return walker;

            // A replacement may have died before it was published. Retire the
            // previous visual without playing its successor's death animation.
            RemoveStaleWalker(world, walker, current);
            return null;
        }

        [PacketHandler(0x17, PacketRouter.NoSubCode)]
        public Task HandleObjectGotKilledAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < ObjectGotKilled.Length)
                {
                    _logger.LogWarning("ObjectGotKilled packet too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                var death = new ObjectGotKilled(packet);
                ushort killed = death.KilledId;
                ushort killer = death.KillerId;
                long generation = _scopeManager.CurrentWorldGeneration;
                var killedEntry = _scopeManager.GetScopeObjectByMaskedId(killed);

                string killerName = _scopeManager.TryGetScopeObjectName(killer, out var kn) ? (kn ?? "Unknown") : "Unknown";
                string killedName = _scopeManager.TryGetScopeObjectName(killed, out var kd) ? (kd ?? "Unknown") : "Unknown";

                if (killed == _characterState.Id)
                {
                    _logger.LogWarning("💀 You died! Killed by {Killer}", killerName);
                    _characterState.UpdateCurrentHealthShield(0, 0);

                    // CRITICAL: Don't remove local player from scope - let respawn handle it
                    // _scopeManager.RemoveObjectFromScope(killed); // REMOVED THIS LINE
                }
                else
                {
                    _logger.LogInformation("💀 {Killed} died. Killed by {Killer}", killedName, killerName);
                    _monsterNameOverrides.TryRemove(killed, out _);
                    _scopeManager.RemoveObjectFromScope(killed);
                }

                MuGame.ScheduleOnMainThread(() =>
                {
                    if (!TryGetEventWorld(generation, out var world)) return;

                    var walker = ResolveDeathTarget(world, world.FindWalkerById(killed),
                        killedEntry, _scopeManager.GetScopeObjectByMaskedId(killed));
                    if (walker != null)
                    {
                        // Handle local player death differently
                        if (killed == _characterState.Id && walker is PlayerObject localPlayer)
                        {
                            PlayPlayerDeathSound(localPlayer, world);
                            // Reset all animation states
                            localPlayer.IsResting = false;
                            localPlayer.IsSitting = false;
                            localPlayer.RestPlaceTarget = null;
                            localPlayer.SitPlaceTarget = null;

                            // Play death animation but DON'T remove from world
                            localPlayer.PlayAction((ushort)PlayerAction.PlayerDie1);
                            _logger.LogDebug("💀 Local player death animation started - staying in world for respawn");
                            return; // Don't remove local player
                        }

                        // Handle remote player death
                        if (walker is PlayerObject remotePlayer && !remotePlayer.IsMainWalker)
                        {
                            PlayPlayerDeathSound(remotePlayer, world);
                            remotePlayer.IsResting = false;
                            remotePlayer.IsSitting = false;
                            remotePlayer.RestPlaceTarget = null;
                            remotePlayer.SitPlaceTarget = null;

                            remotePlayer.PlayAction((ushort)PlayerAction.PlayerDie1);
                            _logger.LogDebug("💀 Remote player {Name} ({Id:X4}) death animation started",
                                            remotePlayer.Name, killed);

                            // Remove after death animation
                            Task.Delay(3000).ContinueWith(_ =>
                            {
                                MuGame.ScheduleOnMainThread(() =>
                                {
                                    if (TryGetEventWorld(generation, out var activeWorld) &&
                                        ReferenceEquals(activeWorld, world) && world.Objects.Contains(remotePlayer))
                                        RemoveStaleWalker(world, remotePlayer, _scopeManager.GetScopeObjectByMaskedId(killed));
                                });
                            });
                        }
                        // Handle monster death
                        else if (walker is MonsterObject monster)
                        {
                            monster.PlayAction((byte)MonsterActionType.Die);
                            monster.OnDeathAnimationStart();
                            if (world is Client.Main.Worlds.ChaosCastleEventWorldBase chaosWorld && chaosWorld.Walker != null)
                            {
                                string sound = MuGame.Random.Next(2) == 0
                                    ? "Sound/eMonsterBoom1.wav"
                                    : "Sound/eMonsterBoom2.wav";
                                SoundController.Instance.PlayBufferWithAttenuation(sound, monster.Position, chaosWorld.Walker.Position);
                            }
                            monster.StartDeathFade();
                            _logger.LogDebug("💀 Monster {Id:X4} death animation started", killed);
                        }
                        else if (walker is NPCObject)
                        {
                            RemoveStaleWalker(world, walker, _scopeManager.GetScopeObjectByMaskedId(killed));
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing ObjectGotKilled (0x17).");
            }
            return Task.CompletedTask;
        }

        private static void PlayPlayerHitSound(PlayerObject player, WalkableWorldControl world)
        {
            string sound;
            if (PlayerActionMapper.IsCharacterFemale(player.CharacterClass))
                sound = MuGame.Random.Next(2) == 0 ? "Sound/pFemaleScream1.wav" : "Sound/pFemaleScream2.wav";
            else if (player.CharacterClass is CharacterClassNumber.DarkLord or CharacterClassNumber.LordEmperor && MuGame.Random.Next(5) != 0)
                sound = "Sound/pDarkPain.wav";
            else
                sound = MuGame.Random.Next(3) switch
                {
                    0 => "Sound/pMaleScream1.wav",
                    1 => "Sound/pMaleScream2.wav",
                    _ => "Sound/pMaleScream3.wav",
                };
            SoundController.Instance.PlayBufferWithAttenuation(sound, player.Position, world.Walker.Position);
            if (player.IsRidingFenrir && MuGame.Random.Next(3) == 0)
                SoundController.Instance.PlayBufferWithAttenuation("Sound/pWpain2.wav", player.Position, world.Walker.Position);
        }

        private static void PlayPlayerDeathSound(PlayerObject player, WorldControl world)
        {
            if (world is not WalkableWorldControl walkableWorld || walkableWorld.Walker == null)
                return;

            string sound = world is Client.Main.Worlds.ChaosCastleEventWorldBase
                ? (MuGame.Random.Next(2) == 0 ? "Sound/eMonsterBoom1.wav" : "Sound/eMonsterBoom2.wav")
                : PlayerActionMapper.IsCharacterFemale(player.CharacterClass)
                    ? "Sound/pFemaleScream2.wav"
                    : player.CharacterClass is CharacterClassNumber.DarkLord or CharacterClassNumber.LordEmperor
                        ? "Sound/pDarkDeath.wav"
                        : "Sound/pMaleDie.wav";
            SoundController.Instance.PlayBufferWithAttenuation(sound, player.Position, walkableWorld.Walker.Position);
            if (world is not Client.Main.Worlds.ChaosCastleEventWorldBase && player.IsRidingFenrir)
                SoundController.Instance.PlayBufferWithAttenuation("Sound/pWdeath.wav", player.Position, walkableWorld.Walker.Position);
        }

        private static bool IsNightmareTeleportSpawn(ushort rawId, ushort type, int mapId) =>
            mapId == 39 && type == 361 && (rawId & 0xC000) == 0x4000;

        // PRECEIVE_MONSTERSKILL: big-endian skill, native little-endian source/target WORDs.
        [PacketHandler(0x69, PacketRouter.NoSubCode)]
        public Task HandleMonsterSkillAsync(Memory<byte> packet)
        {
            var parsed = ParseMonsterSkill(packet);
            if (parsed is null)
                return Task.CompletedTask;

            var (skill, sourceId, targetId) = parsed.Value;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (MuGame.Instance?.ActiveScene?.World is not WalkableWorldControl world ||
                    !world.TryGetWalkerById(sourceId, out var source) || source is not MonsterObject monster)
                    return;

                WalkerObject target = world.Walker;
                if (target?.NetworkId != targetId && !world.TryGetWalkerById(targetId, out target))
                    return;

                var action = world.MapId switch
                {
                    33 => ResolveAidaMonsterSkill(monster, skill),
                    34 => ResolveCrywolfMonsterSkill(monster, skill),
                    37 or 38 => ResolveKanturuFieldMonsterSkill(monster, skill),
                    39 => ResolveKanturuMonsterSkill(monster, skill),
                    57 or 58 => ResolveRaklionMonsterSkill(monster, skill),
                    >= 69 and <= 72 => ResolveImperialMonsterSkill(monster, skill),
                    _ => null,
                };
                if (action is null)
                    return;

                monster.ApplyMonsterSkill(action.Value, skill, targetId, MuGame.Instance.GameTime.TotalGameTime.TotalSeconds, target);
            });
            return Task.CompletedTask;
        }

        private static (ushort Skill, ushort Source, ushort Target)? ParseMonsterSkill(Memory<byte> packet)
        {
            if (packet.Length < 9)
                return null;

            int idOffset = packet.Length >= 10 ? 6 : 5;
            return (
                BinaryPrimitives.ReadUInt16BigEndian(packet.Span.Slice(3, 2)),
                (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(packet.Span.Slice(idOffset, 2)) & 0x7FFF),
                (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(packet.Span.Slice(idOffset + 2, 2)) & 0x7FFF));
        }

        // Local/monsterskill.bmd in the supplied data lists 18, 19, 20, 21
        // in slots 0..3 for type 361 (ZzzCharacter.cpp:2254-2316).
        private static MonsterActionType? ResolveKanturuMonsterSkill(MonsterObject monster, ushort skill) => (monster, skill) switch
        {
            (Nightmare, 18) => MonsterActionType.Attack1,
            (Nightmare, 19) => MonsterActionType.Attack2,
            (Nightmare, 20) => MonsterActionType.Attack3,
            (Nightmare, 21) => MonsterActionType.Attack4,
            (MayaHandLeft or MayaHandRight, 23) => MonsterActionType.Attack1,
            (MayaHandLeft or MayaHandRight, 24) => MonsterActionType.Attack2,
            _ => null,
        };

        private static MonsterActionType? ResolveRaklionMonsterSkill(MonsterObject monster, ushort skill) => (monster, skill) switch
        {
            (IceWalker, 29) or (GiantMammoth and not DarkMammoth, 30) or (IceGiant and not DarkGiant, 31) or
            (Coolutin and not DarkCoolutin, 32) or (IronKnight and not DarkIronKnight, 33) => MonsterActionType.Attack2,
            (DarkMammoth, 75) or (DarkGiant, 76) or (DarkCoolutin, 77) or (DarkIronKnight, 32) => MonsterActionType.Attack2,
            (SelupanBoss, 34) => MonsterActionType.Attack2,
            (SelupanBoss, 35) => MonsterActionType.Attack1,
            (SelupanBoss, 36) => MonsterActionType.Attack3,
            (SelupanBoss, 37) => MonsterActionType.Appear,
            (SelupanBoss, 38 or 39 or 40 or 42) => MonsterActionType.Attack4,
            _ => null,
        };

        private static MonsterActionType? ResolveAidaMonsterSkill(MonsterObject monster, ushort skill) => (monster, skill) switch
        {
            (HellMaine, 2) => MonsterActionType.Attack1,
            (HellMaine, 3) or (BloodyBlueGolem, 68) or (BloodyWitchQueen, 69) => MonsterActionType.Attack2,
            _ => null,
        };

        private static MonsterActionType? ResolveKanturuFieldMonsterSkill(MonsterObject monster, ushort skill) => (monster, skill) switch
        {
            (Kentauros or KentaurosWarrior, 14) or (Persona, 15) or (TwinTail, 16) or (Dreadfear, 17) or
            (BerserkerWarrior, 70) or (GenociderWarrior, 71) => MonsterActionType.Attack2,
            _ => null,
        };

        private static MonsterActionType? ResolveCrywolfMonsterSkill(MonsterObject monster, ushort skill) => (monster, skill) switch
        {
            (Balgass, 12) => MonsterActionType.Attack1,
            (Balgass, 13) => MonsterActionType.Attack2,
            _ => null,
        };

        private static MonsterActionType? ResolveImperialMonsterSkill(MonsterObject monster, ushort skill) => (monster, skill) switch
        {
            (GaionKharein, 67) => MonsterActionType.Attack1,
            (GaionKharein, 64) or (Jerint, 55) => MonsterActionType.Attack2,
            (GaionKharein, 65) or (Jerint, 61) => MonsterActionType.Attack3,
            (GaionKharein, 66) => MonsterActionType.Attack4,
            (GaionKharein or Jerint, 59) => MonsterActionType.Appear,
            (Raymond, 60) or (Erkanne, 62) or (Destler, 57) or (Vermont, 60) or (Kato, 58) or (Gallia, 58) => MonsterActionType.Attack2,
            (Raymond, 52) or (Erkanne, 63) or (Destler, 58) or (Vermont, 61) or (Kato, 60) or (Gallia, 60) => MonsterActionType.Attack3,
            (Raymond or Erkanne or Destler or Vermont or Kato or Gallia, 59) => MonsterActionType.Appear,
            (CombatInstructor, 47) or (KnightCommander, 47) or (ShieldBearer, 45) or (MasterAssassin, 47) => MonsterActionType.Attack2,
            (GrandWizard, 51 or 52) => MonsterActionType.Attack2,
            (Forsaker, 46) => MonsterActionType.Attack2,
            (CavalryCaptain, 54) => MonsterActionType.Attack2,
            (MasterAssassin, 53) or (CavalryCaptain, 56) => MonsterActionType.Attack3,
            (CombatInstructor, 49) or (KnightCommander, 50) or (ShieldBearer, 44) or (CavalryCaptain, 55) => MonsterActionType.Appear,
            _ => null,
        };

        [PacketHandler(0x18, PacketRouter.NoSubCode)] // ObjectAnimation
        public Task HandleObjectAnimationAsync(Memory<byte> packet)
        {
            var anim = new ObjectAnimation(packet);
            ushort rawId = anim.ObjectId;
            ushort maskedId = (ushort)(rawId & 0x7FFF);
            byte serverActionId = anim.Animation;
            byte serverDirection = anim.Direction;
            ushort targetId = anim.TargetId;

            MuGame.ScheduleOnMainThread(() =>
            {
                if (MuGame.Instance.ActiveScene?.World is not WorldControl world) return;

                var player = world.FindPlayerById(maskedId);

                if (!world.TryGetWalkerById(maskedId, out var walker) && player == null)
                {
                    _logger.LogTrace("HandleObjectAnimation: Walker with MaskedID {MaskedId} (RawID {RawId}) not found in world.", maskedId, rawId);
                    return;
                }

                if (player != null)
                {
                    walker = player;
                }

                if (walker == null || walker.Status == GameControlStatus.Disposed)
                {
                    _logger.LogWarning("HandleObjectAnimation: Walker {MaskedId} is null or disposed, cannot animate.", maskedId);
                    return;
                }

                var clientDirection = MapServerDirection(serverDirection);
                if (walker is MonsterObject monster)
                {
                    var action = (MonsterActionType)(serverActionId >> 5);
                    if (action is MonsterActionType.Attack1 or MonsterActionType.Attack2)
                    {
                        monster.ApplyNormalAttack(targetId, MuGame.Instance.GameTime.TotalGameTime.TotalSeconds, clientDirection);
                    }
                    else
                    {
                        monster.Direction = clientDirection;
                        monster.SnapFacingToDirection();
                        monster.PlayAction((ushort)action, fromServer: true);
                    }
                    return;
                }

                if (walker is not PlayerObject playerToAnimate)
                {
                    _logger.LogWarning("HandleObjectAnimation: Walker {MaskedId} is not PlayerObject or MonsterObject. Type: {WalkerType}", maskedId, walker.GetType().Name);
                    return;
                }

                var clientActionToPlay = PlayerActionMapper.GetClientAction(serverActionId, playerToAnimate.CharacterClass);
                string actionNameForLog = clientActionToPlay.ToString();
                if (serverActionId is >= 161 and <= 163)
                {
                    SoundController.Instance.PlayBuffer("Sound/xmasturn.wav");
                }
                else if (serverActionId == (byte)ServerPlayerActionType.RageBuff1)
                {
                    SoundController.Instance.PlayBuffer("Sound/Ragefighter/Rage_Buff_1.wav");
                }
                else if (serverActionId == (byte)ServerPlayerActionType.RageBuff2)
                {
                    SoundController.Instance.PlayBuffer("Sound/Ragefighter/Rage_Buff_2.wav");
                }

                if (maskedId == _characterState.Id && walker is PlayerObject localPlayer)
                {
                    // The echo of a local attack / cast must not turn the hero back to one of the 8 directions:
                    // the request already set the continuous angle to the target.
                    if (!localPlayer.IsAttackOrSkillAnimationPlaying())
                        localPlayer.Direction = clientDirection;
                    localPlayer.PlayAction((ushort)clientActionToPlay, fromServer: true); // <-- Dodaj fromServer: true
                    _logger.LogDebug("🎞️ Animation (LocalPlayer {Id:X4}): Action: {ActionName} ({ClientAction}), ServerActionID: {ServerActionId}, Dir: {Direction}",
                        maskedId, actionNameForLog, clientActionToPlay, serverActionId, clientDirection);
                }
                else
                {
                    walker.Direction = clientDirection;
                    // ReceiveAction: c->Object.Angle[2] = (Angle - 1) * 45 is set at once, not eased.
                    walker.SnapFacingToDirection();

                    walker.PlayAction((ushort)clientActionToPlay, fromServer: true);

                    // Remote bow/crossbow attacks need their own projectile object; the animation
                    // packet contains the target id and is the authoritative visual trigger.
                    if (walker is PlayerObject remoteArcher &&
                        ArrowProjectileEffect.IsBowAttackAction(clientActionToPlay))
                    {
                        ArrowProjectileSpawner.SpawnNormal(remoteArcher, targetId);
                    }

                    _logger.LogDebug("🎞️ Animation ({WalkerType} {Id:X4}): Action: {ActionName} ({ClientAction}), ServerActionID: {ServerActionId}, Dir: {Direction}",
                       walker.GetType().Name, maskedId, actionNameForLog, clientActionToPlay, serverActionId, clientDirection);
                }
            });

            return Task.CompletedTask;
        }


        // Guild assignment packets (0x65, 0x5D) are handled by GuildHandler.

        private void EnqueueDroppedItemProcessing(
            ScopeObject dropObj,
            ushort maskedId,
            string soundPath,
            bool isFreshDrop = true)
        {
            if (dropObj == null)
                return;
            _pendingDrops[maskedId] = dropObj;
            _droppedItemQueue.Enqueue(new DroppedItemWorkItem(dropObj, maskedId, soundPath, isFreshDrop));
            TryStartDroppedItemWorker();
        }

        private void TryStartDroppedItemWorker()
        {
            if (Interlocked.CompareExchange(ref _droppedItemWorkerRunning, 1, 0) != 0)
                return;

            _ = ProcessDroppedItemQueueAsync();
        }

        private async Task ProcessDroppedItemQueueAsync()
        {
            try
            {
                while (_droppedItemQueue.TryDequeue(out var workItem))
                {
                    try
                    {
                        await ProcessDroppedItemAsync(
                            workItem.DropObject,
                            workItem.MaskedId,
                            workItem.SoundPath,
                            workItem.IsFreshDrop);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing dropped item {Id:X4}", workItem.MaskedId);
                    }
                    finally
                    {
                        _pendingDrops.TryRemove(new KeyValuePair<ushort, ScopeObject>(workItem.MaskedId, workItem.DropObject));
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _droppedItemWorkerRunning, 0);
                if (!_droppedItemQueue.IsEmpty)
                    TryStartDroppedItemWorker();
            }
        }

        private async Task ProcessDroppedItemAsync(
            ScopeObject dropObj,
            ushort maskedId,
            string soundPath,
            bool isFreshDrop)
        {
            // Create the pooled object on the main thread, then keep it unpublished until
            // CPU decoding, GPU upload and terrain placement have all completed.
            var tcs = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            MuGame.ScheduleOnMainThread(() =>
            {
                ProcessDroppedItemOnMainThread(dropObj, maskedId, soundPath, isFreshDrop, tcs);
            });

            await tcs.Task;
        }

        private void ProcessDroppedItemOnMainThread(
            ScopeObject dropObj,
            ushort maskedId,
            string soundPath,
            bool isFreshDrop,
            TaskCompletionSource<bool> tcs)
        {
            try
            {
                if (!IsCurrentDrop(maskedId, dropObj) || !TryGetActiveWalkableWorld(out var world) ||
                    !IsSpawnTargetWorldValid(world, dropObj.MapId) ||
                    world.FindDroppedItemById(maskedId)?.Represents(dropObj) == true)
                {
                    tcs.TrySetResult(false);
                    return;
                }

                var obj = DroppedItemObject.Rent(
                    dropObj,
                    _characterState.Id,
                    _networkManager.GetCharacterService(),
                    _loggerFactory.CreateLogger<DroppedItemObject>(),
                    isFreshDrop);
                obj.World = world;
                obj.Hidden = true;
                int loadGeneration = obj.LoadGeneration;

                void RecycleIfOwned()
                {
                    if (obj.LoadGeneration != loadGeneration || !ReferenceEquals(obj.World, world))
                        return;

                    world.RemoveObject(obj);
                    obj.Recycle();
                }

                // Decode and prepare resources before publication. Adding the object only after
                // it is Ready avoids the generic world initializer racing this explicit loader.
                bool enqueued = MuGame.TaskScheduler.QueueTask(async () =>
                {
                    try
                    {
                        await obj.Load().ConfigureAwait(false);
                        await obj.PrepareGpuTexturesForFirstFrameAsync().ConfigureAwait(false);

                        var publishCompletion = new TaskCompletionSource<bool>(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        MuGame.ScheduleOnMainThread(() =>
                        {
                            try
                            {
                                if (obj.LoadGeneration != loadGeneration || !ReferenceEquals(obj.World, world) ||
                                    !IsCurrentDrop(maskedId, dropObj) ||
                                    !TryPublishDrop(world, _scopeManager, dropObj, obj))
                                {
                                    RecycleIfOwned();
                                    publishCompletion.TrySetResult(false);
                                    return;
                                }

                                publishCompletion.TrySetResult(true);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Error publishing dropped item {MaskedId:X4}.", maskedId);
                                RecycleIfOwned();
                                publishCompletion.TrySetResult(false);
                            }
                        }, MainThreadDispatcher.WorkPriority.High, $"ProcessDrop.Publish.{maskedId:X4}");

                        bool published = await publishCompletion.Task.ConfigureAwait(false);
                        if (!published)
                        {
                            tcs.TrySetResult(false);
                            return;
                        }

                        await MuGame.YieldToNextFrameAsync(
                            $"ProcessDrop.Activate.{maskedId:X4}",
                            MainThreadDispatcher.WorkPriority.High);

                        if (MuGame.Instance?.ActiveScene?.World == world &&
                            world.Status == GameControlStatus.Ready &&
                            ReferenceEquals(obj.World, world) &&
                            obj.LoadGeneration == loadGeneration &&
                            IsCurrentDrop(maskedId, dropObj) &&
                            world.FindDroppedItemById(maskedId) == obj)
                        {
                            obj.Hidden = false;
                            if (isFreshDrop)
                            {
                                SoundController.Instance.PlayBufferWithAttenuation(
                                    soundPath,
                                    obj.Position,
                                    world.Walker?.Position ?? obj.Position);
                            }

                            _logger.LogDebug(
                                "Spawned dropped item ({DisplayName}) at {PosX},{PosY},{PosZ}. RawId: {RawId:X4}, MaskedId: {MaskedId:X4}",
                                obj.DisplayName,
                                obj.Position.X,
                                obj.Position.Y,
                                obj.Position.Z,
                                obj.RawId,
                                obj.NetworkId);
                            tcs.TrySetResult(true);
                        }
                        else
                        {
                            RecycleIfOwned();
                            tcs.TrySetResult(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error loading dropped item assets for {MaskedId:X4}", maskedId);
                        MuGame.ScheduleOnMainThread(() =>
                        {
                            RecycleIfOwned();
                            tcs.TrySetResult(false);
                        }, MainThreadDispatcher.WorkPriority.High, $"ProcessDrop.RemoveFailed.{maskedId:X4}");
                    }
                }, Controllers.TaskScheduler.Priority.Low, $"ProcessDrop.Load.{maskedId:X4}");

                if (!enqueued)
                {
                    _logger.LogWarning(
                        "Failed to queue dropped item load task for {Id:X4} – scheduler at capacity.",
                        maskedId);
                    // Recycle on the graphics thread because the object may own GPU resources.
                    MuGame.ScheduleOnMainThread(
                        RecycleIfOwned,
                        MainThreadDispatcher.WorkPriority.High,
                        $"ProcessDrop.RecycleQueueFailure.{maskedId:X4}");
                    tcs.TrySetResult(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing dropped item on main thread for {MaskedId:X4}", maskedId);
                tcs.TrySetResult(false);
            }
        }

        private static byte ConvertGlowToItemLevel(byte glowLevel)
        {
            return glowLevel switch
            {
                0 => 0,
                1 => 3,
                2 => 5,
                3 => 7,
                4 => 9,
                5 => 11,
                6 => 13,
                7 => 15,
                _ => 0
            };
        }
    }
}
