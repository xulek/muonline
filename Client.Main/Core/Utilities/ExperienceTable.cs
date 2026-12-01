namespace Client.Main.Core.Utilities
{
    public static class ExperienceTable
    {
        // Default Season 6 curve in OpenMU's GameConfigurationInitializerBase.
        public static ulong TotalForLevel(int level)
        {
            long l = level;
            if (l <= 1) return 0;

            long experience = 10 * (l + 8) * (l - 1) * (l - 1);
            if (l >= 256)
                experience += 1000 * (l - 247) * (l - 256) * (l - 256);
            return (ulong)experience;
        }

        public static double ProgressPercent(int level, ulong experience, ulong nextLevelExperience)
        {
            ulong currentLevelExperience = TotalForLevel(level);
            if (nextLevelExperience <= currentLevelExperience || experience <= currentLevelExperience)
                return 0.0;
            if (experience >= nextLevelExperience)
                return 100.0;

            return (experience - currentLevelExperience) * 100.0 / (nextLevelExperience - currentLevelExperience);
        }
    }
}
