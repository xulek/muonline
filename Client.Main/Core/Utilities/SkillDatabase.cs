#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Client.Data.BMD;
using Client.Main.Data;
using Microsoft.Extensions.Logging;

namespace Client.Main.Core.Utilities
{
    /// <summary>
    /// Static database for skill definitions loaded from skill_eng.bmd.
    /// </summary>
    public static class SkillDatabase
    {
        private static readonly ILogger? _logger = MuGame.AppLoggerFactory?.CreateLogger("SkillDatabase");

        /// <summary>Lookup cache: SkillId → skill definition.</summary>
        private static Dictionary<int, SkillBMD> _skillDefinitions = [];
        private static readonly Lazy<Dictionary<ushort, ushort>> MasterSkillReplacements = new(() =>
            ServerMasterSkills.All.Where(e => e.Replaced != 0 && e.Replaced != e.Number)
                .ToDictionary(e => e.Number, e => e.Replaced));

        internal static bool TryGetMasterSkillReplacement(ushort skillId, out ushort replacement) =>
            MasterSkillReplacements.Value.TryGetValue(skillId, out replacement);

        public static async Task Initialize()
        {
            _skillDefinitions = await InitializeSkillData();
        }

        /// <summary>
        /// Loads skill_eng.bmd from an embedded resource and builds the definition table.
        /// </summary>
        private static async Task<Dictionary<int, SkillBMD>> InitializeSkillData()
        {
            var reader = new SkillBMDReader();
            using var stream = EmbeddedS6Data.Open("skill_eng.bmd");
            var skills = await reader.Load(stream);
            _logger?.LogInformation($"Loaded {skills.Count} skills from skill_eng.bmd");
            return skills;
        }

        #region Public API ------------------------------------------------------

        /// <summary>
        /// Gets skill definition by skill ID.
        /// </summary>
        public static SkillBMD? GetSkillDefinition(int skillId)
        {
            _skillDefinitions.TryGetValue(skillId, out var def);
            return def;
        }

        /// <summary>
        /// Gets skill name by skill ID.
        /// </summary>
        public static string GetSkillName(int skillId) =>
            skillId switch
            {
                120 => "Follow",
                121 => "Auto-attack",
                122 => "Attack with Character",
                123 => "Attack Target",
                _ => GetSkillDefinition(skillId)?.Name ?? $"Unknown Skill {skillId}"
            };

        /// <summary>
        /// Gets skill type (AREA/TARGET/SELF) by skill ID.
        /// </summary>
        public static SkillType GetSkillType(int skillId) =>
            SkillDefinitions.GetSkillType(skillId);

        /// <summary>
        /// Gets animation ID for skill by skill ID.
        /// Returns -1 if no specific animation.
        /// </summary>
        public static int GetSkillAnimation(int skillId)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                int animation = SkillDefinitions.GetSkillAnimation(skillId);
                if (animation >= 0 || (uint)skillId > ushort.MaxValue ||
                    !TryGetMasterSkillReplacement((ushort)skillId, out ushort replaced))
                    return animation;
                skillId = replaced;
            }
            return -1;
        }

        /// <summary>
        /// Checks if skill is area type.
        /// </summary>
        public static bool IsAreaSkill(int skillId) =>
            SkillDefinitions.IsAreaSkill(skillId);

        /// <summary>
        /// Checks if skill is target type.
        /// </summary>
        public static bool IsTargetSkill(int skillId) =>
            SkillDefinitions.IsTargetSkill(skillId);

        /// <summary>
        /// Checks if skill is self-cast type.
        /// </summary>
        public static bool IsSelfSkill(int skillId) =>
            SkillDefinitions.IsSelfSkill(skillId);

        /// <summary>
        /// Gets all loaded skills.
        /// </summary>
        public static IReadOnlyDictionary<int, SkillBMD> GetAllSkills() => _skillDefinitions;

        /// <summary>
        /// Gets skill mana cost.
        /// </summary>
        public static ushort GetSkillManaCost(int skillId) =>
            GetSkillDefinition(skillId)?.ManaCost ?? 0;

        /// <summary>
        /// Gets skill AG cost.
        /// </summary>
        public static ushort GetSkillAGCost(int skillId) =>
            GetSkillDefinition(skillId)?.AbilityGaugeCost ?? 0;

        /// <summary>
        /// Gets skill range/distance.
        /// </summary>
        public static uint GetSkillRange(int skillId) =>
            GetSkillDefinition(skillId)?.Distance ?? 0;

        /// <summary>
        /// Gets skill cooldown delay in milliseconds.
        /// </summary>
        public static int GetSkillCooldown(int skillId) =>
            GetSkillDefinition(skillId)?.Delay ?? 0;

        /// <summary>
        /// Gets required level for skill.
        /// </summary>
        public static ushort GetRequiredLevel(int skillId) =>
            GetSkillDefinition(skillId)?.RequiredLevel ?? 0;

        #endregion
    }
}
