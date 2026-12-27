using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets;
using MUnique.OpenMU.Network.Packets.ServerToClient;
using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Client.Main.Core.Utilities;
using Client.Main.Core.Utilities.ItemTooltip;
using Client.Main.Core.Client;
using Client.Main.Controllers;
using Client.Main.Controls;
using Client.Main.Models;
using Client.Main.Objects;
using Client.Main.Objects.Effects;
using Client.Main.Objects.Monsters;
using Client.Main.Objects.Player;
using Client.Main.Scenes;
using Client.Main;
using Microsoft.Xna.Framework;

namespace Client.Main.Networking.PacketHandling.Handlers
{
    /// <summary>
    /// Handles packets related to character stats, level, status, and skills.
    /// </summary>
    public class CharacterDataHandler : IGamePacketHandler
    {
        // ──────────────────────────── Fields ────────────────────────────
        private readonly ILogger<CharacterDataHandler> _logger;
        private readonly CharacterState _characterState;
        private readonly NetworkManager _networkManager;
        private readonly TargetProtocolVersion _targetVersion;
        private readonly ElfBuffEffectManager _elfBuffEffectManager;
        private readonly Core.Client.BuffManager _buffManager;

        // ───────────────────────── Constructors ─────────────────────────
        public CharacterDataHandler(
            ILoggerFactory loggerFactory,
            CharacterState characterState,
            NetworkManager networkManager,
            TargetProtocolVersion targetVersion,
            Core.Client.BuffManager buffManager)
        {
            _logger = loggerFactory.CreateLogger<CharacterDataHandler>();
            _characterState = characterState;
            _networkManager = networkManager;
            _targetVersion = targetVersion;
            _elfBuffEffectManager = new ElfBuffEffectManager();
            _buffManager = buffManager;
        }

        // ───────────────────────── Packet Handlers ─────────────────────────

        [PacketHandler(0x07, PacketRouter.NoSubCode)] // MagicEffectStatus
        public Task HandleMagicEffectStatusAsync(Memory<byte> packet)
        {
            try
            {
                var effectPacket = new MagicEffectStatus(packet);
                byte effectId = effectPacket.EffectId;
                ushort playerId = effectPacket.PlayerId;
                bool isActive = effectPacket.IsActive;

                _logger.LogDebug("MagicEffectStatus received: Effect ID: {EffectId}, Player ID: {PlayerId}, Active: {IsActive}",
                    effectId, playerId, isActive);

                // Update character state
                if (isActive)
                {
                    _characterState.ActivateBuff(effectId, playerId);

                    // Special message for Elf Soldier buff (ID 3 - NPC Helper buff) - only for local player
                    if (effectId == 3 && (playerId & 0x7FFF) == (_characterState.Id & 0x7FFF))
                    {
                        int session = _elfBuffEffectManager.Session;
                        MuGame.ScheduleOnMainThread(() =>
                        {
                            if (session != _elfBuffEffectManager.Session)
                                return;

                            var gameScene = MuGame.Instance?.ActiveScene as Scenes.GameScene;
                            if (gameScene != null)
                            {
                                gameScene.ChatLog?.AddMessage("System", "You received a buff from Elf Soldier that enhances attack and defense!", Models.MessageType.Info);
                            }
                        });
                    }

                    // Notify BuffManager for visual effects
                    _buffManager.ProcessMagicEffectStatus(playerId, effectId, true);
                }
                else
                {
                    _characterState.DeactivateBuff(effectId, playerId);
                    _buffManager.ProcessMagicEffectStatus(playerId, effectId, false);
                }

                HandleElfBuffVisual(effectId, playerId, isActive);

                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing MagicEffectStatus packet.");
                return Task.CompletedTask;
            }
        }

        [PacketHandler(0x1B, PacketRouter.NoSubCode)] // MagicEffectCancelled
        public Task HandleMagicEffectCancelledAsync(Memory<byte> packet)
        {
            try
            {
                var effectPacket = new MagicEffectCancelled(packet);
                ushort skillId = effectPacket.SkillId;
                ushort targetId = effectPacket.TargetId;

                _logger.LogDebug("MagicEffectCancelled received: Skill ID: {SkillId}, Target ID: {TargetId}",
                    skillId, targetId);

                // 1B carries a skill id. Preserve the legacy effect-byte fallback for other entries.
                byte effectId = skillId switch
                {
                    77 or 441 => 6,
                    233 => 82,
                    380 => 138,
                    383 => 139,
                    _ => (byte)(skillId & 0xFF)
                };
                _characterState.DeactivateBuff(effectId, targetId);
                _buffManager.ProcessMagicEffectStatus(targetId, effectId, false);
                HandleElfBuffVisual(effectId, targetId, false);

                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing MagicEffectCancelled packet.");
                return Task.CompletedTask;
            }
        }

        [PacketHandler(0xF3, 0x03)] // CharacterInformation
        public Task HandleCharacterInformationAsync(Memory<byte> packet)
        {
            try
            {
                ushort mapId = 0;
                byte x = 0, y = 0;
                ulong currentExp = 0, nextExp = 1;
                // CharacterInformation has no level field: keep the level from the character list.
                ushort level = Math.Max((ushort)1, _characterState.Level), levelUpPoints = 0;
                uint initialHp = 0, maxHp = 1;
                uint initialSd = 0, maxSd = 0;
                uint initialMana = 0, maxMana = 1;
                uint initialAbility = 0, maxAbility = 0;
                ushort str = 0, agi = 0, vit = 0, ene = 0, cmd = 0;
                ushort usedFruitPoints = 0, maxFruitPoints = 0;
                ushort usedNegativeFruitPoints = 0, maxNegativeFruitPoints = 0;
                ushort? resets = null;
                ushort attackSpeed = 0, magicSpeed = 0, maxAttackSpeed = 0;
                byte inventoryExpansion = 0;
                CharacterStatus status = CharacterStatus.Normal;
                CharacterHeroState heroState = CharacterHeroState.Normal;
                uint money = 0;
                byte direction = 0; // Default direction

                // Parse according to protocol version
                switch (_targetVersion)
                {
                    case TargetProtocolVersion.Season6:
                        // Older OpenMU sends 92 bytes without the trailing map discriminator.
                        if (packet.Length >= 92)
                        {
                            CharacterInformationExtended info = packet;
                            mapId = info.MapId; x = info.X; y = info.Y;
                            currentExp = info.CurrentExperience;
                            nextExp = info.ExperienceForNextLevel;
                            levelUpPoints = info.LevelUpPoints;
                            str = info.Strength; agi = info.Agility;
                            vit = info.Vitality; ene = info.Energy;
                            cmd = info.Leadership;
                            initialHp = info.CurrentHealth;
                            maxHp = info.MaximumHealth;
                            initialSd = info.CurrentShield;
                            maxSd = info.MaximumShield;
                            initialMana = info.CurrentMana;
                            maxMana = info.MaximumMana;
                            initialAbility = info.CurrentAbility;
                            maxAbility = info.MaximumAbility;
                            attackSpeed = info.AttackSpeed;
                            magicSpeed = info.MagicSpeed;
                            maxAttackSpeed = info.MaximumAttackSpeed;
                            money = info.Money;
                            heroState = info.HeroState;
                            status = info.Status;
                            usedFruitPoints = info.UsedFruitPoints;
                            maxFruitPoints = info.MaxFruitPoints;
                            usedNegativeFruitPoints = info.UsedNegativeFruitPoints;
                            maxNegativeFruitPoints = info.MaxNegativeFruitPoints;
                            inventoryExpansion = info.InventoryExtensions;
                            resets = info.Resets;
                            // Note: CharacterInformationExtended (S6) does not have a direction field. Client might get it from MapChange or default.
                        }
                        else if (packet.Length >= CharacterInformation.Length)
                        {
                            CharacterInformation info = packet;
                            mapId = info.MapId; x = info.X; y = info.Y;
                            currentExp = info.CurrentExperience;
                            nextExp = info.ExperienceForNextLevel;
                            levelUpPoints = info.LevelUpPoints;
                            str = info.Strength; agi = info.Agility;
                            vit = info.Vitality; ene = info.Energy;
                            cmd = info.Leadership;
                            initialHp = info.CurrentHealth;
                            maxHp = info.MaximumHealth;
                            initialSd = info.CurrentShield;
                            maxSd = info.MaximumShield;
                            initialMana = info.CurrentMana;
                            maxMana = info.MaximumMana;
                            initialAbility = info.CurrentAbility;
                            maxAbility = info.MaximumAbility;
                            money = info.Money;
                            heroState = info.HeroState;
                            status = info.Status;
                            usedFruitPoints = info.UsedFruitPoints;
                            maxFruitPoints = info.MaxFruitPoints;
                            usedNegativeFruitPoints = info.UsedNegativeFruitPoints;
                            maxNegativeFruitPoints = info.MaxNegativeFruitPoints;
                            inventoryExpansion = info.InventoryExtensions;
                            direction = info.Direction;
                        }
                        else goto DefaultCase;
                        break;

                    case TargetProtocolVersion.Version097:
                        if (packet.Length >= CharacterInformation097.Length)
                        {
                            var info = new CharacterInformation097(packet);
                            mapId = info.MapId; x = info.X; y = info.Y;
                            currentExp = info.CurrentExperience;
                            nextExp = info.ExperienceForNextLevel;
                            levelUpPoints = info.LevelUpPoints;
                            str = info.Strength; agi = info.Agility;
                            vit = info.Vitality; ene = info.Energy;
                            cmd = info.Leadership;
                            initialHp = info.CurrentHealth;
                            maxHp = info.MaximumHealth;
                            // Shield not present in 0.97
                            initialMana = info.CurrentMana;
                            maxMana = info.MaximumMana;
                            initialAbility = info.CurrentAbility;
                            maxAbility = info.MaximumAbility;
                            money = info.Money;
                            heroState = info.HeroState;
                            status = info.Status;
                            usedFruitPoints = info.UsedFruitPoints;
                            maxFruitPoints = info.MaxFruitPoints;
                            inventoryExpansion = 0;
                            direction = info.Direction;
                        }
                        else goto DefaultCase;
                        break;

                    case TargetProtocolVersion.Version075:
                        if (packet.Length >= CharacterInformation075.Length)
                        {
                            var info = new CharacterInformation075(packet);
                            mapId = info.MapId; x = info.X; y = info.Y;
                            currentExp = info.CurrentExperience;
                            nextExp = info.ExperienceForNextLevel;
                            levelUpPoints = info.LevelUpPoints;
                            str = info.Strength; agi = info.Agility;
                            vit = info.Vitality; ene = info.Energy;
                            cmd = 0; // Leadership not in 0.75
                            initialHp = info.CurrentHealth;
                            maxHp = info.MaximumHealth;
                            initialMana = info.CurrentMana;
                            maxMana = info.MaximumMana;
                            initialAbility = 0;
                            maxAbility = 0;
                            money = info.Money;
                            heroState = info.HeroState;
                            status = info.Status;
                            inventoryExpansion = 0;
                            // direction = info.Direction;
                        }
                        else goto DefaultCase;
                        break;

                    default:
                    DefaultCase:
                        _logger.LogWarning(
                            "⚠️ Unexpected length ({Length}) or unsupported version ({Version}) for CharacterInformation.",
                            packet.Length, _targetVersion);
                        return Task.CompletedTask;
                }

                _logger.LogInformation("✅ Entered game world (CharacterInformation).");

                // Update CharacterState
                _logger.LogInformation("Character name: {Name}", _characterState.Name ?? "NOT SET");

                _characterState.UpdatePosition(x, y);
                _characterState.UpdateMap(mapId);
                _characterState.UpdateDirection(direction); // Update direction based on packet data or default
                _characterState.UpdateLevelAndExperience(level, currentExp, nextExp, levelUpPoints);
                _characterState.UpdateStats(str, agi, vit, ene, cmd);
                _characterState.UpdateMaximumHealthShield(maxHp, maxSd);
                _characterState.UpdateMaximumManaAbility(maxMana, maxAbility);
                _characterState.UpdateCurrentHealthShield(initialHp, initialSd);
                _characterState.UpdateCurrentManaAbility(initialMana, initialAbility);
                _characterState.UpdateInventoryZen(money);
                _characterState.UpdateStatus(status, heroState);
                _characterState.UpdateFruitPoints(
                    usedFruitPoints,
                    maxFruitPoints,
                    usedNegativeFruitPoints,
                    maxNegativeFruitPoints);
                _characterState.InventoryExpansionState = inventoryExpansion;
                _characterState.Resets = resets;
                _characterState.UpdateAttackSpeeds(attackSpeed, magicSpeed, maxAttackSpeed);

                _logger.LogInformation(
                    "🗺️ Map: {MapName} ({MapId}) at ({X},{Y}).",
                    MapDatabase.GetMapName(_characterState.MapId),
                    _characterState.MapId,
                    _characterState.PositionX,
                    _characterState.PositionY);

                // Notify NetworkManager that character info is ready
                _networkManager.ProcessCharacterInformation();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing CharacterInformation packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x04)] // RespawnAfterDeath
        public Task HandleRespawnAfterDeathAsync(Memory<byte> packet)
        {
            if (!_networkManager.CanProcessRespawn)
                return Task.CompletedTask;

            try
            {
                byte x, y, mapId, direction;
                uint currentHp, currentMana, currentAbility = 0, money;
                uint currentShield = _characterState.MaximumShield;
                ulong experience;
                bool reportsClassExperience = false;

                if (_targetVersion == TargetProtocolVersion.Season6 && packet.Length == RespawnAfterDeathExtended.Length)
                {
                    var respawn = new RespawnAfterDeathExtended(packet);
                    (x, y, mapId, direction) = (respawn.PositionX, respawn.PositionY, respawn.MapNumber, respawn.Direction);
                    (currentHp, currentMana, currentShield, currentAbility) =
                        (respawn.CurrentHealth, respawn.CurrentMana, respawn.CurrentShield, respawn.CurrentAbility);
                    (experience, money) = (respawn.Experience, respawn.Money);
                    reportsClassExperience = true;
                }
                else if (_targetVersion == TargetProtocolVersion.Season6 && packet.Length == RespawnAfterDeath.Length)
                {
                    var respawn = new RespawnAfterDeath(packet);
                    (x, y, mapId, direction) = (respawn.PositionX, respawn.PositionY, respawn.MapNumber, respawn.Direction);
                    (currentHp, currentMana, currentShield, currentAbility) =
                        (respawn.CurrentHealth, respawn.CurrentMana, respawn.CurrentShield, respawn.CurrentAbility);
                    (experience, money) = (respawn.Experience, respawn.Money);
                    reportsClassExperience = true;
                }
                else if ((_targetVersion == TargetProtocolVersion.Season6 || _targetVersion == TargetProtocolVersion.Version097)
                         && packet.Length == RespawnAfterDeath095.Length)
                {
                    var respawn = new RespawnAfterDeath095(packet);
                    (x, y, mapId, direction) = (respawn.PositionX, respawn.PositionY, respawn.MapNumber, respawn.Direction);
                    (currentHp, currentMana, currentAbility) = (respawn.CurrentHealth, respawn.CurrentMana, respawn.CurrentAbility);
                    (experience, money) = (respawn.Experience, respawn.Money);
                }
                else if (_targetVersion == TargetProtocolVersion.Version075
                         && packet.Length == RespawnAfterDeath075.Length)
                {
                    var respawn = new RespawnAfterDeath075(packet);
                    (x, y, mapId, direction) = (respawn.PositionX, respawn.PositionY, respawn.MapNumber, respawn.Direction);
                    (currentHp, currentMana) = (respawn.CurrentHealth, respawn.CurrentMana);
                    (experience, money) = (respawn.Experience, respawn.Money);
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) or unsupported version ({Version}) for RespawnAfterDeath.",
                        packet.Length, _targetVersion);
                    return Task.CompletedTask;
                }

                _logger.LogInformation(
                    "🔄 Respawn: Pos=({X},{Y}), Map={Map}, HP={HP}, MP={MP}, SD={SD}, AG={AG}",
                    x, y, mapId, currentHp, currentMana, currentShield, currentAbility);
                _characterState.UpdateCurrentHealthShield(currentHp, currentShield);
                _characterState.UpdateCurrentManaAbility(currentMana, currentAbility);
                // OpenMU puts master experience in the Season 6 field for evolved classes.
                if (reportsClassExperience && ItemTooltipHero.IsThirdClass((int)_characterState.Class))
                    _characterState.MasterExperience = experience;
                else
                    _characterState.Experience = experience;
                _characterState.UpdateInventoryZen(money);

                // Trigger UI update
                _networkManager.ProcessCharacterRespawn(mapId, x, y, direction);

                // As InitGame() in the original WSclient.cpp: entering a map ends any NPC conversation.
                // OpenMU keeps the NPC dialog state across warps, which would block talking to the next NPC.
                _ = _networkManager.GetCharacterService()?.SendCloseNpcRequestAsync();

                // Heuristic: Some servers don't send CharacterInformation after selection
                if (_networkManager.CurrentState == ClientConnectionState.SelectingCharacter)
                {
                    _logger.LogInformation("Heuristic EnteredGame: SelectingCharacter + RespawnAfterDeath received. Marking InGame.");
                    _networkManager.ProcessCharacterInformation();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing RespawnAfterDeath packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x1C, 0x0F)] // MapChanged (teleport/respawn)
        public Task HandleMapChangedAsync(Memory<byte> packet)
        {
            if (!_networkManager.CanProcessRespawn)
                return Task.CompletedTask;

            byte x = 0, y = 0, direction = 0;
            ushort mapNumber = 0;

            // Parse packet versions
            if (_targetVersion == TargetProtocolVersion.Version075)
            {
                var m75 = new MapChanged075(packet);
                x = m75.PositionX;
                y = m75.PositionY;
                mapNumber = m75.MapNumber;
                direction = m75.Rotation;
            }
            else // Season 6 and 0.97 use the same structure for MapChanged
            {
                var m = new MapChanged(packet);
                x = m.PositionX;
                y = m.PositionY;
                mapNumber = (ushort)m.MapNumber; // Ensure it's treated as ushort for mapId logic
                direction = m.Rotation;
            }

            // Adjust and log
            ushort mapId = (ushort)(mapNumber); // Server's MapNumber is already the correct WorldIndex for client worlds.
            _logger.LogInformation("🔄 MapChanged: Map={Map}, Pos=({X},{Y}), Dir={Dir}", mapId, x, y, direction);

            // End teleport state if active (show hero, allow movement)
            bool wasTeleporting = _characterState.IsTeleporting;
            _characterState.EndTeleport();
            _characterState.ClearPendingPickedItem();
            _characterState.ClearPendingPickupRawId();

            // Arrival and visibility belong to the same transition as the destination.
            _networkManager.ProcessCharacterRespawn(mapId, x, y, direction, wasTeleporting);

            // Heuristic: Some servers go directly to MapChanged without sending CharacterInformation
            if (_networkManager.CurrentState == ClientConnectionState.SelectingCharacter)
            {
                _logger.LogInformation("Heuristic EnteredGame: SelectingCharacter + MapChanged received. Marking InGame.");
                _networkManager.ProcessCharacterInformation();
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x05)] // CharacterLevelUpdate
        public Task HandleCharacterLevelUpdateAsync(Memory<byte> packet)
        {
            ushort oldLevel = _characterState.Level;
            try
            {
                uint maxHp = 0, maxSd = 0, maxMana = 0, maxAbility = 0;
                ushort newLevel = _characterState.Level, newPoints = _characterState.LevelUpPoints;

                if (packet.Length >= CharacterLevelUpdateExtended.Length
                    && _targetVersion == TargetProtocolVersion.Season6)
                {
                    var upd = new CharacterLevelUpdateExtended(packet);
                    newLevel = upd.Level;
                    newPoints = upd.LevelUpPoints;
                    maxHp = upd.MaximumHealth;
                    maxSd = upd.MaximumShield;
                    maxMana = upd.MaximumMana;
                    maxAbility = upd.MaximumAbility;
                    _logger.LogInformation("⬆️ LevelUpdate (Extended): Lvl={Lvl}, Pts={Pts}", newLevel, newPoints);
                }
                else if (packet.Length >= CharacterLevelUpdate.Length)
                {
                    var upd = new CharacterLevelUpdate(packet);
                    newLevel = upd.Level;
                    newPoints = upd.LevelUpPoints;
                    maxHp = upd.MaximumHealth;
                    maxSd = upd.MaximumShield;
                    maxMana = upd.MaximumMana;
                    maxAbility = upd.MaximumAbility;
                    _logger.LogInformation("⬆️ LevelUpdate (Standard): Lvl={Lvl}, Pts={Pts}", newLevel, newPoints);
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for CharacterLevelUpdate packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                ulong nextExp = ExperienceTable.TotalForLevel(newLevel + 1);
                _characterState.UpdateLevelAndExperience(newLevel, _characterState.Experience, nextExp, newPoints);
                _characterState.UpdateMaximumHealthShield(maxHp, maxSd);
                _characterState.UpdateMaximumManaAbility(maxMana, maxAbility);

                // Announce level-up
                if (newLevel > oldLevel)
                {
                    _logger.LogInformation("🎉 LEVEL UP! You are now level {Level} with {Points} points.", newLevel, newPoints);
                    Console.WriteLine($"*** LEVEL UP! You are now level {newLevel}! ***");
                    SoundController.Instance.PlayBuffer("Sound/pLevelUp.wav");
                    MuGame.ScheduleOnMainThread(async () =>
                    {
                        if (MuGame.Instance?.ActiveScene is not GameScene gameScene || gameScene.World == null || gameScene.Hero == null)
                        {
                            _logger.LogWarning("Cannot spawn LevelUpEffect: GameScene, World, or Hero is null.");
                            return;
                        }

                        var heroPosition = gameScene.Hero.Position;
                        bool isMasterClass = gameScene.Hero.CharacterClass is
                            CharacterClassNumber.GrandMaster or
                            CharacterClassNumber.BladeMaster or
                            CharacterClassNumber.HighElf or
                            CharacterClassNumber.LordEmperor or
                            CharacterClassNumber.DuelMaster or
                            CharacterClassNumber.DimensionMaster or
                            CharacterClassNumber.FistMaster;
                        var levelUpEffect = new LevelUpEffect(
                            heroPosition,
                            masterLevel: isMasterClass,
                            angle: gameScene.Hero.Angle);
                        gameScene.World.Objects.Add(levelUpEffect);
                        await levelUpEffect.Load(); // Asynchronously load the effect and its children

                        gameScene.ChatLog?.AddMessage("System", $"You have reached Level {newLevel}! You have {newPoints} stat points remaining.", Models.MessageType.System);
                    });
                }
                else
                {
                    _logger.LogInformation("📊 Level/points updated: Lvl={Lvl}, Pts={Pts}", newLevel, newPoints);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing CharacterLevelUpdate packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x26, 0xFF)] // CurrentHealthShield / CurrentStatsExtended
        public Task HandleCurrentHealthShieldAsync(Memory<byte> packet)
        {
            try
            {
                uint currentHp = 0, currentSd = 0, currentMana = 0, currentAbility = 0;
                bool updatedManaAbility = false;

                if (packet.Length >= CurrentStatsExtended.Length
                    && _targetVersion == TargetProtocolVersion.Season6)
                {
                    var stats = new CurrentStatsExtended(packet);
                    currentHp = stats.Health;
                    currentSd = stats.Shield;
                    currentMana = stats.Mana;
                    currentAbility = stats.Ability;
                    _characterState.UpdateAttackSpeeds(stats.AttackSpeed, stats.MagicSpeed);
                    updatedManaAbility = true;
                    _logger.LogDebug("Parsing CurrentStats (Extended).");
                }
                else if (packet.Length >= CurrentHealthAndShield.Length)
                {
                    var stats = new CurrentHealthAndShield(packet);
                    currentHp = stats.Health;
                    currentSd = stats.Shield;
                    _logger.LogDebug("Parsing CurrentHealthAndShield (Standard).");
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for CurrentHealthShield packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.UpdateCurrentHealthShield(currentHp, currentSd);
                if (updatedManaAbility)
                    _characterState.UpdateCurrentManaAbility(currentMana, currentAbility);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing CurrentHealthShield packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x26, 0xFE)] // MaximumHealthShield / MaximumStatsExtended
        public Task HandleMaximumHealthShieldAsync(Memory<byte> packet)
        {
            try
            {
                uint maxHp = 0, maxSd = 0, maxMana = 0, maxAbility = 0;
                bool updatedManaAbility = false;

                if (packet.Length >= MaximumStatsExtended.Length
                    && _targetVersion == TargetProtocolVersion.Season6)
                {
                    var stats = new MaximumStatsExtended(packet);
                    maxHp = stats.Health;
                    maxSd = stats.Shield;
                    maxMana = stats.Mana;
                    maxAbility = stats.Ability;
                    updatedManaAbility = true;
                    _logger.LogDebug("Parsing MaximumStats (Extended).");
                }
                else if (packet.Length >= MaximumHealthAndShield.Length)
                {
                    var stats = new MaximumHealthAndShield(packet);
                    maxHp = stats.Health;
                    maxSd = stats.Shield;
                    _logger.LogDebug("Parsing MaximumHealthAndShield (Standard).");
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for MaximumHealthShield packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.UpdateMaximumHealthShield(maxHp, maxSd);
                if (updatedManaAbility)
                    _characterState.UpdateMaximumManaAbility(maxMana, maxAbility);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing MaximumHealthShield packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x27, 0xFF)] // CurrentManaAbility / CurrentStatsExtended
        public Task HandleCurrentManaAbilityAsync(Memory<byte> packet)
        {
            try
            {
                uint currentHp = 0, currentSd = 0, currentMana = 0, currentAbility = 0;
                bool updatedHealthShield = false;

                if (packet.Length >= CurrentStatsExtended.Length
                    && _targetVersion == TargetProtocolVersion.Season6)
                {
                    var stats = new CurrentStatsExtended(packet);
                    currentHp = stats.Health;
                    currentSd = stats.Shield;
                    currentMana = stats.Mana;
                    currentAbility = stats.Ability;
                    _characterState.UpdateAttackSpeeds(stats.AttackSpeed, stats.MagicSpeed);
                    updatedHealthShield = true;
                    _logger.LogDebug("Parsing CurrentStats (Extended).");
                }
                else if (packet.Length >= CurrentManaAndAbility.Length)
                {
                    var stats = new CurrentManaAndAbility(packet);
                    currentMana = stats.Mana;
                    currentAbility = stats.Ability;
                    _logger.LogDebug("Parsing CurrentManaAndAbility (Standard).");
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for CurrentManaAbility packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.UpdateCurrentManaAbility(currentMana, currentAbility);
                if (updatedHealthShield)
                    _characterState.UpdateCurrentHealthShield(currentHp, currentSd);

                // If we're selecting a character and already receive in-game stats,
                // consider the character entered into game even if CharacterInformation wasn't sent.
                if (_networkManager.CurrentState == ClientConnectionState.SelectingCharacter)
                {
                    _logger.LogInformation("Heuristic EnteredGame: SelectingCharacter + stats received. Marking InGame.");
                    _networkManager.ProcessCharacterInformation();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing CurrentManaAbility packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x27, 0xFE)] // MaximumManaAbility / MaximumStatsExtended
        public Task HandleMaximumManaAbilityAsync(Memory<byte> packet)
        {
            try
            {
                uint maxHp = 0, maxSd = 0, maxMana = 0, maxAbility = 0;
                bool updatedHealthShield = false;

                if (packet.Length >= MaximumStatsExtended.Length
                    && _targetVersion == TargetProtocolVersion.Season6)
                {
                    var stats = new MaximumStatsExtended(packet);
                    maxHp = stats.Health;
                    maxSd = stats.Shield;
                    maxMana = stats.Mana;
                    maxAbility = stats.Ability;
                    updatedHealthShield = true;
                    _logger.LogDebug("Parsing MaximumStats (Extended).");
                }
                else if (packet.Length >= MaximumManaAndAbility.Length)
                {
                    var stats = new MaximumManaAndAbility(packet);
                    maxMana = stats.Mana;
                    maxAbility = stats.Ability;
                    _logger.LogDebug("Parsing MaximumManaAndAbility (Standard).");
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for MaximumManaAbility packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.UpdateMaximumManaAbility(maxMana, maxAbility);
                if (updatedHealthShield)
                    _characterState.UpdateMaximumHealthShield(maxHp, maxSd);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing MaximumManaAbility packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x16, PacketRouter.NoSubCode)] // ExperienceGained
        private Task HandleExperienceGainedAsync(Memory<byte> packet)
        {
            try
            {
                uint addedExperience = 0;
                ushort killedObjectId = 0;

                if (_targetVersion == TargetProtocolVersion.Season6
                    && packet.Length >= ExperienceGainedExtended.Length)
                {
                    var exp = new ExperienceGainedExtended(packet);
                    addedExperience = exp.AddedExperience;
                    killedObjectId = (ushort)(exp.KilledObjectId & 0x7FFF);
                    _logger.LogInformation(
                        "✨ ExperienceGained (Extended): {Exp} for killing {KilledId:X4}",
                        addedExperience, killedObjectId);
                }
                else if (packet.Length >= ExperienceGained.Length)
                {
                    var exp = new ExperienceGained(packet);
                    addedExperience = exp.AddedExperience;
                    killedObjectId = (ushort)(exp.KilledObjectId & 0x7FFF);
                    _logger.LogInformation(
                        "✨ ExperienceGained (Standard): {Exp} for killing {KilledId:X4}",
                        addedExperience, killedObjectId);
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for ExperienceGained packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.AddExperience(addedExperience);

                MuGame.ScheduleOnMainThread(() =>
                {
                    var gameScene = MuGame.Instance?.ActiveScene as Client.Main.Scenes.GameScene;
                    if (gameScene != null)
                    {
                        gameScene.ChatLog?.AddMessage("System", $"Gained {addedExperience} experience.", Client.Main.Models.MessageType.System);

                        if (addedExperience > 0 &&
                            killedObjectId != 0 &&
                            gameScene.World is WorldControl world &&
                            world.Status == GameControlStatus.Ready &&
                            world.TryGetWalkerById(killedObjectId, out var walker) &&
                            walker is MonsterObject monster &&
                            gameScene.Hero != null)
                        {
                            var hero = gameScene.Hero;
                            Vector3 origin = monster.WorldPosition.Translation + new Vector3(0f, 0f, 25f);

                            Func<Vector3> targetProvider = () =>
                            {
                                if (hero == null || hero.Status == GameControlStatus.Disposed)
                                    return origin;

                                var anchor = hero.WorldPosition.Translation;
                                anchor.Z += 110f;
                                return anchor;
                            };

                            int orbCount = Math.Clamp((int)Math.Round(Math.Log10(addedExperience + 1) + 3), 4, 8);
                            ExperienceOrbEffect.SpawnBurst(world, origin, targetProvider, orbCount);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing ExperienceGained packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x08)] // HeroStateChanged
        private Task HandleHeroStateChangedAsync(Memory<byte> packet)
        {
            try
            {
                var change = new HeroStateChanged(packet);
                ushort raw = change.PlayerId;
                ushort maskedId = (ushort)(raw & 0x7FFF);

                if (maskedId == _characterState.Id)
                {
                    var oldState = _characterState.HeroState;
                    _characterState.UpdateStatus(_characterState.Status, change.NewState);

                    string desc = change.NewState switch
                    {
                        CharacterHeroState.Hero => "a Hero",
                        CharacterHeroState.PlayerKiller1stStage => "a Player Killer (Stage 1)",
                        CharacterHeroState.PlayerKiller2ndStage => "a Player Killer (Stage 2)",
                        CharacterHeroState.PlayerKillWarning => "warned for Player Killing",
                        _ => "Normal"
                    };
                    _logger.LogInformation("⚖️ Your status changed to: {Desc}", desc);
                }
                else
                {
                    _logger.LogInformation(
                        "⚖️ HeroState of {Id:X4} changed to {NewState}.",
                        maskedId, change.NewState);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing HeroStateChanged packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x06)] // CharacterStatIncreaseResponse
        public Task HandleCharacterStatIncreaseResponseAsync(Memory<byte> packet)
        {
            ushort oldPoints = _characterState.LevelUpPoints;
            try
            {
                uint maxHp = 0, maxSd = 0, maxMana = 0, maxAbility = 0;
                bool success = false;
                CharacterStatAttribute attr = default;
                ushort addedAmount = 1;

                if (_targetVersion == TargetProtocolVersion.Season6
                    && packet.Length >= CharacterStatIncreaseResponseExtended.Length)
                {
                    var resp = new CharacterStatIncreaseResponseExtended(packet);
                    success = true;
                    attr = resp.Attribute;
                    addedAmount = resp.AddedAmount;
                    maxHp = resp.UpdatedMaximumHealth;
                    maxSd = resp.UpdatedMaximumShield;
                    maxMana = resp.UpdatedMaximumMana;
                    maxAbility = resp.UpdatedMaximumAbility;
                    _logger.LogInformation("➕ StatIncreaseResponse (Extended): Attr={Attr}", attr);
                }
                else if (packet.Length >= CharacterStatIncreaseResponse.Length)
                {
                    var resp = new CharacterStatIncreaseResponse(packet);
                    success = resp.Success;
                    attr = resp.Attribute;
                    switch (attr)
                    {
                        case CharacterStatAttribute.Vitality:
                            maxHp = resp.UpdatedDependentMaximumStat;
                            break;
                        case CharacterStatAttribute.Energy:
                            maxMana = resp.UpdatedDependentMaximumStat;
                            break;
                    }
                    maxSd = resp.UpdatedMaximumShield;
                    maxAbility = resp.UpdatedMaximumAbility;
                    _logger.LogInformation("➕ StatIncreaseResponse (Standard): Attr={Attr}, Success={Succ}", attr, success);
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for CharacterStatIncreaseResponse packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                if (success)
                {
                    if (maxHp > 0 || maxSd > 0)
                    {
                        _characterState.UpdateMaximumHealthShield(
                            maxHp > 0 ? maxHp : _characterState.MaximumHealth,
                            maxSd > 0 ? maxSd : _characterState.MaximumShield);
                    }

                    if (maxMana > 0 || maxAbility > 0)
                    {
                        _characterState.UpdateMaximumManaAbility(
                            maxMana > 0 ? maxMana : _characterState.MaximumMana,
                            maxAbility > 0 ? maxAbility : _characterState.MaximumAbility);
                    }

                    _characterState.IncrementStat(attr, addedAmount);

                    ushort newPoints = (ushort)Math.Max(0, oldPoints - addedAmount);
                    _characterState.LevelUpPoints = newPoints;
                    _logger.LogInformation(
                        "➕ Stat point added to {Attr}. Points left: {Pts}", attr, newPoints);
                }
                else
                {
                    _logger.LogWarning("⚠️ Failed to increase stat {Attr}.", attr);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing CharacterStatIncreaseResponse packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x11)] // SkillListUpdate / Add / Remove
        public Task HandleSkillListUpdateAsync(Memory<byte> packet)
        {
            try
            {
                byte flag = packet.Span[4];
                if (flag == 0xFE)
                    ParseSkillAdded(packet);
                else if (flag == 0xFF)
                    ParseSkillRemoved(packet);
                else
                    ParseFullSkillList(packet, flag);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing SkillListUpdate/Add/Remove packet.");
            }
            return Task.CompletedTask;
        }

        private void ParseSkillAdded(Memory<byte> packet)
        {
            ushort skillId = 0;
            byte level = 0;

            switch (_targetVersion)
            {
                case TargetProtocolVersion.Season6:
                    var s6 = new SkillAdded(packet);
                    skillId = s6.SkillNumber;
                    level = s6.SkillLevel;
                    _logger.LogInformation("✨ Added Skill (S6): ID={Id}, Lvl={Lvl}", skillId, level);
                    break;
                case TargetProtocolVersion.Version097:
                    var s97 = new SkillAdded095(packet);
                    skillId = (ushort)(s97.SkillNumberAndLevel >> 8);
                    level = (byte)(s97.SkillNumberAndLevel & 0xFF);
                    _logger.LogInformation("✨ Added Skill (0.97): ID={Id}, Lvl={Lvl}", skillId, level);
                    break;
                case TargetProtocolVersion.Version075:
                    var s75 = new SkillAdded075(packet);
                    skillId = (ushort)(s75.SkillNumberAndLevel >> 8);
                    level = (byte)(s75.SkillNumberAndLevel & 0xFF);
                    _logger.LogInformation("✨ Added Skill (0.75): ID={Id}, Lvl={Lvl}", skillId, level);
                    break;
            }

            if (skillId > 0)
            {
                _characterState.AddOrUpdateSkill(new SkillEntryState { SkillId = skillId, SkillLevel = level });
            }
        }

        private void ParseSkillRemoved(Memory<byte> packet)
        {
            ushort skillId = 0;
            switch (_targetVersion)
            {
                case TargetProtocolVersion.Season6:
                    skillId = new SkillRemoved(packet).SkillNumber;
                    _logger.LogInformation("🗑️ Removed Skill (S6): ID={Id}", skillId);
                    break;
                case TargetProtocolVersion.Version097:
                    var r97 = new SkillRemoved095(packet);
                    skillId = (ushort)(r97.SkillNumberAndLevel >> 8);
                    _logger.LogInformation("🗑️ Removed Skill (0.97): ID={Id}", skillId);
                    break;
                case TargetProtocolVersion.Version075:
                    var r75 = new SkillRemoved075(packet);
                    skillId = (ushort)(r75.SkillNumberAndLevel >> 8);
                    _logger.LogInformation("🗑️ Removed Skill (0.75): ID={Id}", skillId);
                    break;
            }

            if (skillId > 0)
            {
                _characterState.RemoveSkill(skillId);
            }
        }

        private void ParseFullSkillList(Memory<byte> packet, byte count)
        {
            _logger.LogInformation("✨ SkillListUpdate ({Version}): {Count} skills.", _targetVersion, count);
            _characterState.ClearSkillList();

            switch (_targetVersion)
            {
                case TargetProtocolVersion.Season6:
                    var listS6 = new SkillListUpdate(packet);
                    for (int i = 0; i < count; i++)
                    {
                        var e = listS6[i];
                        _characterState.AddOrUpdateSkill(new SkillEntryState { SkillId = e.SkillNumber, SkillLevel = e.SkillLevel });
                        _logger.LogDebug("  -> Skill {Idx}: ID={Id}, Lvl={Lvl}", e.SkillIndex, e.SkillNumber, e.SkillLevel);
                    }
                    break;

                case TargetProtocolVersion.Version097:
                case TargetProtocolVersion.Version075:
                    var listOld = new SkillListUpdate075(packet);
                    for (int i = 0; i < count; i++)
                    {
                        var e = listOld[i];
                        ushort sid = (ushort)(e.SkillNumberAndLevel >> 8);
                        byte lvl = (byte)(e.SkillNumberAndLevel & 0xFF);
                        _characterState.AddOrUpdateSkill(new SkillEntryState { SkillId = sid, SkillLevel = lvl });
                        _logger.LogDebug("  -> Skill {Idx}: ID={Id}, Lvl={Lvl}", e.SkillIndex, sid, lvl);
                    }
                    break;
            }
        }

        [PacketHandler(0xF3, 0x32)] // BaseStatsExtended
        public Task HandleBaseStatsExtendedAsync(Memory<byte> packet)
        {
            try
            {
                if (_targetVersion == TargetProtocolVersion.Season6 && packet.Length >= BaseStatsExtended.Length)
                {
                    var stats = new BaseStatsExtended(packet);
                    _characterState.UpdateStats(
                        (ushort)stats.Strength,
                        (ushort)stats.Agility,
                        (ushort)stats.Vitality,
                        (ushort)stats.Energy,
                        (ushort)stats.Command);
                    _logger.LogInformation("📊 BaseStatsExtended received.");
                }
                else
                {
                    _logger.LogWarning("BaseStatsExtended packet too short or unsupported: {Length}", packet.Length);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing BaseStatsExtended packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x50)] // MasterStatsUpdate
        public Task HandleMasterStatsUpdateAsync(Memory<byte> packet)
        {
            ushort oldMasterLevel = _characterState.MasterLevel;
            try
            {
                uint maxHp = 0, maxSd = 0, maxMana = 0, maxAbility = 0;
                ushort mlvl = 0; ulong mexp = 0, nextMexp = 1; ushort mpts = 0;

                if (packet.Length >= MasterStatsUpdateExtended.Length
                    && _targetVersion == TargetProtocolVersion.Season6)
                {
                    var upd = new MasterStatsUpdateExtended(packet);
                    mlvl = upd.MasterLevel;
                    mexp = upd.MasterExperience;
                    nextMexp = upd.MasterExperienceOfNextLevel;
                    mpts = upd.MasterLevelUpPoints;
                    maxHp = upd.MaximumHealth;
                    maxSd = upd.MaximumShield;
                    maxMana = upd.MaximumMana;
                    maxAbility = upd.MaximumAbility;
                    _logger.LogInformation("Ⓜ️ MasterStatsUpdate (Extended): MLvl={Lvl}, MPts={Pts}", mlvl, mpts);
                }
                else if (packet.Length >= MasterStatsUpdate.Length)
                {
                    var upd = new MasterStatsUpdate(packet);
                    mlvl = upd.MasterLevel;
                    mexp = upd.MasterExperience;
                    nextMexp = upd.MasterExperienceOfNextLevel;
                    mpts = upd.MasterLevelUpPoints;
                    maxHp = upd.MaximumHealth;
                    maxSd = upd.MaximumShield;
                    maxMana = upd.MaximumMana;
                    maxAbility = upd.MaximumAbility;
                    _logger.LogInformation("Ⓜ️ MasterStatsUpdate (Standard): MLvl={Lvl}, MPts={Pts}", mlvl, mpts);
                }
                else
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for MasterStatsUpdate packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                _characterState.UpdateMasterLevelAndExperience(mlvl, mexp, nextMexp, mpts);
                _characterState.UpdateMaximumHealthShield(maxHp, maxSd);
                _characterState.UpdateMaximumManaAbility(maxMana, maxAbility);

                if (mlvl > oldMasterLevel)
                {
                    _logger.LogInformation("Ⓜ️ MASTER LEVEL UP! Level {Lvl}, Points {Pts}", mlvl, mpts);
                    Console.WriteLine($"*** MASTER LEVEL UP! You are now master level {mlvl}! ***");
                    // SourceMain5.2 plays the level-up sound on the display-effect packet (0x48).
                    MuGame.ScheduleOnMainThread(async () =>
                    {
                        var gameScene = MuGame.Instance?.ActiveScene as Client.Main.Scenes.GameScene;
                        if (gameScene?.World != null && gameScene.Hero != null)
                        {
                            var levelUpEffect = new LevelUpEffect(
                                gameScene.Hero.Position,
                                masterLevel: true,
                                angle: gameScene.Hero.Angle);
                            gameScene.World.Objects.Add(levelUpEffect);
                            await levelUpEffect.Load();
                            gameScene.ChatLog?.AddMessage("System", $"You have reached Master Level {mlvl}! You have {mpts} master points remaining.", Client.Main.Models.MessageType.System);
                        }
                    });
                }
                else
                {
                    _logger.LogInformation("Ⓜ️ Master stats updated: MLvl={Lvl}, MPts={Pts}", mlvl, mpts);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing MasterStatsUpdate packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x52)] // MasterSkillLevelUpdate
        public Task HandleMasterSkillLevelUpdateAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < MasterSkillLevelUpdate.Length)
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for MasterSkillLevelUpdate packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                var upd = new MasterSkillLevelUpdate(packet);
                _logger.LogInformation(
                    "Ⓜ️ MasterSkillLevelUpdate: Success={Succ}, Skill={Skill}, Lvl={Lvl}, Val={Val}, Next={Next}, Pts={Pts}",
                    upd.Success, upd.MasterSkillNumber, upd.Level,
                    upd.DisplayValue, upd.DisplayValueOfNextLevel, upd.MasterLevelUpPoints);

                if (upd.Success)
                {
                    _characterState.MasterLevelUpPoints = upd.MasterLevelUpPoints;
                    _characterState.AddOrUpdateSkill(new SkillEntryState
                    {
                        SkillId = upd.MasterSkillNumber,
                        SkillLevel = upd.Level,
                        DisplayValue = upd.DisplayValue,
                        NextDisplayValue = upd.DisplayValueOfNextLevel
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing MasterSkillLevelUpdate packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF3, 0x53)] // MasterSkillList
        public Task HandleMasterSkillListAsync(Memory<byte> packet)
        {
            const int headerLength = 12;
            const int entryLength = 12;
            try
            {
                var span = packet.Span;
                if (span.Length < headerLength)
                {
                    _logger.LogWarning("⚠️ MasterSkillList packet too short: {Length}", span.Length);
                    return Task.CompletedTask;
                }

                uint count = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8, 4));
                int available = (span.Length - headerLength) / entryLength;
                if (count > available)
                {
                    _logger.LogWarning("⚠️ MasterSkillList announces {Count} skills but carries {Available}.", count, available);
                    count = (uint)available;
                }

                byte characterClass = (byte)_characterState.Class;
                int applied = 0;
                for (int i = 0; i < count; i++)
                {
                    var entry = span.Slice(headerLength + i * entryLength, entryLength);
                    byte index = entry[0];
                    if (!MasterSkillIndexMap.TryGetSkillNumber(characterClass, index, out ushort skillNumber))
                    {
                        _logger.LogDebug("MasterSkillList: unknown tree index {Index} for class {Class}.", index, _characterState.Class);
                        continue;
                    }

                    _characterState.AddOrUpdateSkill(new SkillEntryState
                    {
                        SkillId = skillNumber,
                        SkillLevel = entry[1],
                        DisplayValue = BinaryPrimitives.ReadSingleLittleEndian(entry.Slice(4, 4)),
                        NextDisplayValue = BinaryPrimitives.ReadSingleLittleEndian(entry.Slice(8, 4))
                    });
                    applied++;
                }

                _logger.LogInformation("Ⓜ️ MasterSkillList: {Applied}/{Count} master skills applied.", applied, count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error parsing MasterSkillList packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xBA, PacketRouter.NoSubCode)] // SkillStageUpdate (e.g. Nova charge stage)
        public Task HandleSkillStageUpdateAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < SkillStageUpdate.Length)
                {
                    _logger.LogWarning(
                        "⚠️ Unexpected length ({Length}) for SkillStageUpdate packet.",
                        packet.Length);
                    return Task.CompletedTask;
                }

                var update = new SkillStageUpdate(packet);
                ushort playerId = update.ObjectId;
                byte skillNumber = update.SkillNumber;
                byte stage = update.Stage;

                _logger.LogDebug("SkillStageUpdate: Player={PlayerId}, Skill={SkillNumber}, Stage={Stage}",
                    playerId, skillNumber, stage);

                // Nova uses 40 (release) and 58 (start). Servers commonly send 40 here.
                if (skillNumber != 40 && skillNumber != 58)
                    return Task.CompletedTask;

                MuGame.ScheduleOnMainThread(() =>
                {
                    var activeScene = MuGame.Instance?.ActiveScene as GameScene;
                    if (activeScene?.World is not WalkableWorldControl world)
                        return;

                    Objects.Effects.NovaChargeEffect.UpdateStage(world, playerId, stage);
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error handling SkillStageUpdate packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x4A, PacketRouter.NoSubCode)] // RageAttack
        public Task HandleRageAttackAsync(Memory<byte> packet)
        {
            if (_targetVersion != TargetProtocolVersion.Season6 || packet.Length != RageAttack.Length)
                return Task.CompletedTask;

            RageAttack attack = packet;
            // Only the caster receives 4B. Its list replaces the caster's single-target
            // echo, while spectators still see the explicit target from 4A.
            if (attack.SkillId is 263 or 559 && attack.SourceId == _characterState.Id)
                return Task.CompletedTask;

            return HandleSkillAnimationAsync(packet);
        }

        [PacketHandler(0x4B, PacketRouter.NoSubCode)]
        public Task HandleRageAttackRangeAsync(Memory<byte> packet)
        {
            if (_targetVersion != TargetProtocolVersion.Season6 || packet.Length != RageAttackRangeResponse.Length)
                return Task.CompletedTask;

            RageAttackRangeResponse response = packet;
            if (response.SkillId is not (263 or 559))
                return Task.CompletedTask;

            // Snapshot before dispatch because the packet buffer is reused. Each response
            // is self-contained, including an empty result when the target left range.
            ushort playerId = _characterState.Id;
            ushort[] targets = GetDarkSideTargets(response, playerId);
            return targets.Length == 0 ? Task.CompletedTask
                : ProcessSkillAnimationAsync(playerId, response.SkillId, targets[0], targets);
        }

        internal static ushort[] GetDarkSideTargets(RageAttackRangeResponse response, ushort playerId)
        {
            const ushort undefinedTarget = 10000; // OpenMU ShowRageAttackRangePlugIn
            Span<ushort> targets = stackalloc ushort[5];
            int count = 0;
            for (int i = 0; i < targets.Length; i++)
            {
                ushort id = (ushort)(response[i].TargetId & 0x7FFF);
                if (id is 0 or undefinedTarget or 0x7FFF || id == playerId || targets[..count].Contains(id))
                    continue;

                targets[count++] = id;
            }
            return targets[..count].ToArray();
        }

        [PacketHandler(0x19, PacketRouter.NoSubCode)] // SkillAnimation (Targeted)
        public Task HandleSkillAnimationAsync(Memory<byte> packet)
        {
            if (packet.Length < SkillAnimation.Length)
                return Task.CompletedTask;

            SkillAnimation skillAnim = packet;
            return ProcessSkillAnimationAsync(skillAnim.PlayerId, skillAnim.SkillId, skillAnim.TargetId);
        }

        private Task ProcessSkillAnimationAsync(ushort playerId, ushort skillId, ushort targetId, ushort[] darkSideTargets = null)
        {
            try
            {
                _logger.LogDebug("SkillAnimation: Player={PlayerId}, Skill={SkillId}, Target={TargetId}",
                    playerId, skillId, targetId);

                // ReceiveMagic carries success in the target's high bit. A successful
                // Cancel Invisibility removes the cloak even without a separate 0x07.
                if (skillId == 71 && (targetId & 0x8000) != 0)
                {
                    ushort unmaskedTargetId = (ushort)(targetId & 0x7FFF);
                    _characterState.DeactivateBuff((byte)BuffEffectId.Invisible, unmaskedTargetId);
                    _buffManager.ProcessMagicEffectStatus(unmaskedTargetId, (byte)BuffEffectId.Invisible, false);
                }
                else if (skillId == 72 && (targetId & 0x8000) != 0)
                {
                    RemoveBuffEffect.ClearTargetBuffs(_characterState, _buffManager, targetId);
                }

                ushort castMap = _characterState.MapId;
                MuGame.ScheduleOnMainThread(() =>
                {
                    var activeScene = MuGame.Instance?.ActiveScene as GameScene;
                    if (activeScene?.Hero == null) return;

                    if (darkSideTargets != null && (playerId != _characterState.Id || castMap != _characterState.MapId))
                        return;

                    // ReceiveMagic plays this impact when Dragon Lower reaches its target.
                    if (skillId == 264 && activeScene.World is WalkableWorldControl impactWorld &&
                        impactWorld.TryGetWalkerById((ushort)(playerId & 0x7FFF), out _) &&
                        impactWorld.TryGetWalkerById((ushort)(targetId & 0x7FFF), out _))
                    {
                        SoundController.Instance.PlayBuffer("Sound/Ragefighter/Rage_Dragonlower_Att.wav");
                    }

                    // Check if this is our player
                    if (playerId == _characterState.Id)
                    {
                        activeScene.NotifyLocalSkillAnimation(skillId);

                        // Dragon Lower: the cast (action + sound) comes from the area packet;
                        // each per-target packet only plays the hit (ReceiveMagic has no SetAction).
                        bool isDragonLowerHit = IsDragonLowerHit(skillId, targetId);
                        // The cast animation already started at request time (PlayerObject.BeginLocalCast).
                        bool localCast = !isDragonLowerHit && activeScene.Hero.ConsumeLocalCast(skillId);
                        int animationId = isDragonLowerHit || localCast
                            ? -1
                            : ArrowProjectileSpawner.IsArrowSkill(skillId)
                                ? (int)activeScene.Hero.GetArrowSkillAnimation(skillId)
                                : activeScene.Hero.GetPacketSkillAnimation(skillId);
                        if (!localCast)
                            animationId = activeScene.Hero.ApplySlashSwordCount(skillId, animationId);
                        string soundPath = isDragonLowerHit
                            ? null
                            : Client.Data.BMD.SkillDefinitions.GetSkillSound(skillId == 559 ? 263 : skillId);

                        // Play skill sound if available
                        if (!string.IsNullOrEmpty(soundPath))
                        {
                            SoundController.Instance.PlayBuffer(soundPath);
                        }

                        // Trigger vehicle skill animation if riding
                        if (!isDragonLowerHit && !localCast)
                            activeScene.Hero.TriggerVehicleSkillAnimation();

                        if (animationId > 0)
                        {
                            activeScene.Hero.PlayAction((ushort)animationId);
                            _logger.LogInformation(
                                "Playing targeted skill animation {AnimationId} for skill {SkillId} ({SkillName}) on target {TargetId}",
                                animationId,
                                skillId,
                                Core.Utilities.SkillDatabase.GetSkillName(skillId),
                                targetId);
                        }
                        else
                        {
                            _logger.LogInformation(
                                "Playing targeted skill {SkillId} ({SkillName}) on target {TargetId}",
                                skillId,
                                Core.Utilities.SkillDatabase.GetSkillName(skillId),
                                targetId);
                        }

                        // Spawn skill visual effect via registry, unless the local cast already created it.
                        if (darkSideTargets != null && activeScene.World is WalkableWorldControl rageWorld)
                        {
                            bool secondary = false;
                            foreach (ushort id in darkSideTargets)
                            {
                                if (!rageWorld.TryGetWalkerById(id, out var walker) || walker.Status == GameControlStatus.Disposed)
                                    continue;

                                var strike = new Objects.Effects.Skills.SkillEffectContext
                                {
                                    Caster = activeScene.Hero,
                                    TargetId = id,
                                    IsSecondaryTarget = secondary,
                                    SkillId = skillId,
                                    TargetPosition = walker.WorldPosition.Translation,
                                    World = rageWorld
                                };
                                secondary |= Objects.Effects.Skills.SkillVisualEffectRegistry.SpawnInWorld(263, strike, rageWorld);
                            }
                        }
                        else if (!isDragonLowerHit && activeScene.Hero.ConsumeLocalSkillVisual(skillId))
                        {
                        }
                        else if (activeScene.World is WalkableWorldControl world)
                        {
                            Vector3? targetPosition = null;
                            if (targetId != 0 && world.TryGetWalkerById(targetId, out var target))
                                targetPosition = target.WorldPosition.Translation;
                            else if (targetId == 0 && Core.Utilities.SkillDatabase.IsAreaSkill(skillId))
                            {
                                // Fallback to client-side remembered cast point (mirrors original client SkillX/SkillY usage).
                                double nowMs = MuGame.Instance?.GameTime?.TotalGameTime.TotalMilliseconds ?? Environment.TickCount64;
                                double elapsedMs = nowMs - _characterState.LastAreaSkillSentAtMs;
                                if (_characterState.LastAreaSkillId == skillId && elapsedMs >= 0 && elapsedMs <= 1500)
                                {
                                    float worldX = (_characterState.LastAreaSkillTargetX + 0.5f) * Constants.TERRAIN_SCALE;
                                    float worldY = (_characterState.LastAreaSkillTargetY + 0.5f) * Constants.TERRAIN_SCALE;
                                    float worldZ = world.Terrain.RequestTerrainHeight(worldX, worldY);
                                    targetPosition = new Vector3(worldX, worldY, worldZ);
                                }
                            }

                            var effectContext = new Objects.Effects.Skills.SkillEffectContext
                            {
                                Caster = activeScene.Hero,
                                TargetId = targetId,
                                SkillId = skillId,
                                TargetPosition = targetPosition,
                                World = world
                            };

                            Objects.Effects.Skills.SkillVisualEffectRegistry.SpawnInWorld(skillId, effectContext, world);
                        }
                    }
                    else
                    {
                        if (skillId is 59 or 77 &&
                            activeScene.World is WalkableWorldControl skillWorld &&
                            skillWorld.TryGetWalkerById((ushort)(playerId & 0x7FFF), out var skillCaster) &&
                            skillCaster is Objects.Player.PlayerObject)
                        {
                            string skillSound = Client.Data.BMD.SkillDefinitions.GetSkillSound(skillId);
                            if (!string.IsNullOrEmpty(skillSound))
                                SoundController.Instance.PlayBuffer(skillSound);
                        }

                        // ReceiveMagic resolves both the caster and target before these
                        // targeted spells reach their original sound/effect handling.
                        if (skillId is 1 or 3 or 4 or 7 &&
                            activeScene.World is WalkableWorldControl spellWorld &&
                            spellWorld.TryGetWalkerById((ushort)(playerId & 0x7FFF), out var caster) &&
                            caster is Objects.Player.PlayerObject &&
                            spellWorld.TryGetWalkerById((ushort)(targetId & 0x7FFF), out _))
                        {
                            string soundPath = Client.Data.BMD.SkillDefinitions.GetSkillSound(skillId);
                            if (!string.IsNullOrEmpty(soundPath))
                                SoundController.Instance.PlayBuffer(soundPath);
                        }

                        if (activeScene.World is WalkableWorldControl remoteWorld)
                        {
                            SpawnRemoteSkillVisual(remoteWorld, playerId, targetId, skillId, targetPosition: null);
                        }

                        _logger.LogDebug("Other player {PlayerId} used targeted skill {SkillId} on {TargetId}",
                            playerId, skillId, targetId);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error handling SkillAnimation packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0x1E, PacketRouter.NoSubCode)] // AreaSkillAnimation
        public Task HandleAreaSkillAnimationAsync(Memory<byte> packet)
        {
            try
            {
                var areaSkill = new AreaSkillAnimation(packet);
                ushort playerId = areaSkill.PlayerId;
                ushort skillId = areaSkill.SkillId;
                byte targetX = areaSkill.PointX;
                byte targetY = areaSkill.PointY;
                byte rotation = areaSkill.Rotation;

                _logger.LogDebug("AreaSkillAnimation: Player={PlayerId}, Skill={SkillId}, Target=({X},{Y})",
                    playerId, skillId, targetX, targetY);

                MuGame.ScheduleOnMainThread(() =>
                {
                    var activeScene = MuGame.Instance?.ActiveScene as GameScene;
                    if (activeScene?.Hero == null) return;

                    // Check if this is our player
                    if (playerId == _characterState.Id)
                    {
                        activeScene.NotifyLocalSkillAnimation(skillId);

                        // Get animation from SkillDatabase; a local cast already started it at request time.
                        bool localCast = activeScene.Hero.ConsumeLocalCast(skillId);
                        int animationId = localCast
                            ? -1
                            : ArrowProjectileSpawner.IsArrowSkill(skillId)
                                ? (int)activeScene.Hero.GetArrowSkillAnimation(skillId)
                                : activeScene.Hero.GetPacketSkillAnimation(skillId);
                        if (!localCast)
                            animationId = activeScene.Hero.ApplySlashSwordCount(skillId, animationId);
                        string soundPath = Client.Data.BMD.SkillDefinitions.GetSkillSound(skillId);

                        // Play skill sound if available
                        if (!string.IsNullOrEmpty(soundPath))
                        {
                            SoundController.Instance.PlayBuffer(soundPath);
                        }

                        // Trigger vehicle skill animation if riding
                        if (!localCast)
                            activeScene.Hero.TriggerVehicleSkillAnimation();

                        if (animationId > 0)
                        {
                            activeScene.Hero.PlayAction((ushort)animationId);
                            _logger.LogInformation("Playing skill animation {AnimationId} for skill {SkillId} ({SkillName})",
                                animationId, skillId, Core.Utilities.SkillDatabase.GetSkillName(skillId));
                        }
                        else
                        {
                            // No specific animation - skill uses generic magic/attack animation
                            _logger.LogDebug("Skill {SkillId} ({SkillName}) uses generic animation",
                                skillId, Core.Utilities.SkillDatabase.GetSkillName(skillId));
                        }

                        // Spawn skill visual effect via registry (area skills included), unless the local cast already created it.
                        if (activeScene.Hero.ConsumeLocalSkillVisual(skillId))
                        {
                        }
                        else if (activeScene.World is WalkableWorldControl world)
                        {
                            float worldX = (targetX + 0.5f) * Constants.TERRAIN_SCALE;
                            float worldY = (targetY + 0.5f) * Constants.TERRAIN_SCALE;
                            float worldZ = world.Terrain.RequestTerrainHeight(worldX, worldY);
                            var targetPosition = new Vector3(worldX, worldY, worldZ);

                            var effectContext = new Objects.Effects.Skills.SkillEffectContext
                            {
                                Caster = activeScene.Hero,
                                TargetId = skillId is 214 or 458
                                    ? _characterState.GetRecentAreaSkillTarget(skillId,
                                        MuGame.Instance?.GameTime?.TotalGameTime.TotalMilliseconds ?? Environment.TickCount64)
                                    : (ushort)0,
                                SkillId = skillId,
                                TargetPosition = targetPosition,
                                World = world
                            };

                            Objects.Effects.Skills.SkillVisualEffectRegistry.SpawnInWorld(skillId, effectContext, world);
                        }
                    }
                    else
                    {
                        if (activeScene.World is WalkableWorldControl remoteWorld)
                        {
                            float worldX = (targetX + 0.5f) * Constants.TERRAIN_SCALE;
                            float worldY = (targetY + 0.5f) * Constants.TERRAIN_SCALE;
                            float worldZ = remoteWorld.Terrain.RequestTerrainHeight(worldX, worldY);
                            SpawnRemoteSkillVisual(
                                remoteWorld,
                                playerId,
                                0,
                                skillId,
                                new Vector3(worldX, worldY, worldZ),
                                rotation);
                        }

                        _logger.LogDebug("Other player {PlayerId} used skill {SkillId}", playerId, skillId);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error handling AreaSkillAnimation packet.");
            }

            return Task.CompletedTask;
        }


        /// <summary>
        /// ReceiveChainMagic (WSclient.cpp:5265): mount-dependent Chain Lightning action, then one
        /// MODEL_CHAIN_LIGHTNING per target (SubType = index, owner = previous object) while the previous object
        /// differs from the target and the target is alive.
        /// </summary>
        [PacketHandler(0xBF, 0x0A)] // ChainLightningHitInfo
        public Task HandleChainLightningHitInfoAsync(Memory<byte> packet)
        {
            try
            {
                var span = packet.Span;
                if (span.Length < 10)
                    return Task.CompletedTask;

                ushort playerId = (ushort)(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[6..]) & 0x7FFF);
                int count = Math.Min((int)span[8], (span.Length - 10) / 2);
                if (count <= 0)
                    return Task.CompletedTask;

                var targetIds = new ushort[count];
                for (int i = 0; i < count; i++)
                    targetIds[i] = (ushort)(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[(10 + i * 2)..]) & 0x7FFF);

                MuGame.ScheduleOnMainThread(() =>
                {
                    if (MuGame.Instance?.ActiveScene is not GameScene scene || scene.World is not WalkableWorldControl world)
                        return;
                    if (!world.TryGetWalkerById(playerId, out WalkerObject caster) || caster == null)
                        return;

                    if (caster is PlayerObject player)
                    {
                        var action = player.GetSkillAction(215, false);
                        if (player.CurrentAction != action)
                            player.PlayAction((ushort)action, fromServer: playerId != _characterState.Id);
                    }

                    var hops = new Objects.Effects.Summoner.ChainLightningEffect.Hop[count];
                    int hopCount = 0;
                    WalkerObject previous = caster;
                    for (int i = 0; i < count; i++)
                    {
                        world.TryGetWalkerById(targetIds[i], out WalkerObject target);
                        if (target != null && target != previous && target.Status != GameControlStatus.Disposed)
                            hops[hopCount++] = new Objects.Effects.Summoner.ChainLightningEffect.Hop { Owner = previous, Target = target, SubType = i };
                        previous = target;
                    }

                    if (hopCount == 0)
                        return;

                    var effect = new Objects.Effects.Summoner.ChainLightningEffect(caster, hops, hopCount);
                    world.Objects.Add(effect);
                    if (effect.Status == GameControlStatus.NonInitialized)
                    {
                        MuGame.TaskScheduler?.QueueTask(
                            async () => await effect.Load(),
                            Controllers.TaskScheduler.Priority.High,
                            "SkillEffect.Load.ChainLightningEffect");
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Error handling ChainLightningHitInfo packet.");
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Mirrors ReceiveMagic/ReceiveMagicPosition for other players: the original client runs the
        /// same SetAction + AttackStage path for every visible caster, so observers see the cast
        /// animation and the skill effects, not only the local hero.
        /// </summary>
        private void SpawnRemoteSkillVisual(
            WalkableWorldControl world,
            ushort rawPlayerId,
            ushort rawTargetId,
            ushort skillId,
            Vector3? targetPosition,
            byte? rotation = null)
        {
            ushort playerId = (ushort)(rawPlayerId & 0x7FFF);
            ushort targetId = (ushort)(rawTargetId & 0x7FFF);
            if (!world.TryGetWalkerById(playerId, out WalkerObject caster))
                return;

            WalkerObject target = null;
            if (targetId != 0 && targetId != playerId)
                world.TryGetWalkerById(targetId, out target);

            if (caster is MonsterObject monster)
            {
                double now = MuGame.Instance.GameTime.TotalGameTime.TotalSeconds;
                if (monster is Nightmare nightmare && skillId == 6 && world.MapId == 39 && !rotation.HasValue)
                    nightmare.PlayTeleport(arriving: false);
                else if (monster is Nightmare && skillId == 14 && targetId == 0 && world.MapId == 39 && !rotation.HasValue)
                    // OpenMU's Nightmare runner announces the special attack as Inferno without a target.
                    monster.ApplyMonsterSkill(MonsterActionType.Attack4, skillId, 0, now, null);
                else if (rotation.HasValue && targetPosition.HasValue)
                    monster.ApplyAreaAttack(skillId, targetPosition.Value, now, rotation.Value / 255f * 360f);
                else
                    monster.ApplyTargetedAttack(skillId, targetId, now, target);

                // Monster-only skill visuals; other monster skills keep their per-monster attack effects.
                if (skillId == Objects.Effects.Skills.DoppelgangerSelfExplosionSkillEffect.SkillId)
                    Objects.Effects.Skills.SkillVisualEffectRegistry.SpawnInWorld(skillId,
                        new Objects.Effects.Skills.SkillEffectContext { Caster = monster, TargetId = targetId, SkillId = skillId, World = world }, world);
                return;
            }

            if (caster is not PlayerObject remotePlayer)
                return;

            if (rotation.HasValue)
            {
                // ReceiveMagicContinue: so->Angle[2] = Angle / 255 * 360, set before the action and the effect.
                remotePlayer.SetFacingYawDegrees(rotation.Value / 255f * 360f);
                if (target != null)
                    targetPosition ??= target.WorldPosition.Translation;
            }
            else if (target != null)
            {
                // ReceiveMagic: so->Angle[2] = CreateAngle2D(so->Position, to->Position) for a visible target,
                // except Teleport.
                if (skillId is not (6 or 15) && !target.Hidden)
                    remotePlayer.FaceTowardsObject(target, immediate: true);
                targetPosition ??= target.WorldPosition.Translation;
            }

            bool isDragonLowerHit = IsDragonLowerHit(skillId, rawTargetId);
            int animationId = isDragonLowerHit
                ? -1
                : ArrowProjectileSpawner.IsArrowSkill(skillId)
                    ? (int)remotePlayer.GetArrowSkillAnimation(skillId)
                    : remotePlayer.GetPacketSkillAnimation(skillId);
            animationId = remotePlayer.ApplySlashSwordCount(skillId, animationId);
            if (animationId > 0)
                remotePlayer.PlayAction((ushort)animationId, fromServer: true);

            // ReceiveMagic plays the cast sound for every caster. Skills 1/3/4/7/59/77 are
            // already voiced by the caller once their caster/target checks pass.
            if (!isDragonLowerHit && skillId is not (1 or 3 or 4 or 7 or 59 or 77))
            {
                string soundPath = Client.Data.BMD.SkillDefinitions.GetSkillSound(skillId);
                if (!string.IsNullOrEmpty(soundPath))
                    SoundController.Instance.PlayBuffer(soundPath);
            }

            var context = new Objects.Effects.Skills.SkillEffectContext
            {
                Caster = remotePlayer,
                TargetId = targetId,
                SkillId = skillId,
                TargetPosition = targetPosition,
                World = world
            };

            if (!Objects.Effects.Skills.SkillVisualEffectRegistry.TrySpawn(skillId, context, out var effect) || effect == null)
                return;

            if (effect.World == null)
                world.Objects.Add(effect);

            if (effect.Status == GameControlStatus.NonInitialized)
            {
                MuGame.TaskScheduler?.QueueTask(
                    async () => await effect.Load(),
                    Controllers.TaskScheduler.Priority.High,
                    $"RemoteSkillEffect.Load.{effect.GetType().Name}");
            }
        }

        private static bool IsDragonLowerHit(ushort skillId, ushort rawTargetId) =>
            skillId == 264 && (rawTargetId & 0x7FFF) != 0;

        internal void ResetElfBuffs() => _elfBuffEffectManager.Reset();

        private void HandleElfBuffVisual(byte effectId, ushort playerId, bool isActive) =>
            _elfBuffEffectManager.HandleBuff(effectId, playerId, isActive);
    }
}
