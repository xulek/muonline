namespace Client.Main.Objects.Monsters
{
    // Devil Square 7, Balgass Barracks/Refuge and Crywolf variants reuse the models, sounds and
    // animations of their base monsters (ids per OpenMU DevilSquare7, BarracksOfBalgass,
    // BalgassRefuge and CrywolfFortress map definitions).
    [NpcInfo(434, "Gigantis")] internal class GigantisDS7 : Gigantis { }
    [NpcInfo(436, "Balram (Trainee)")] internal class BalramTrainee : Balram { public BalramTrainee() => Scale = 1.25f; }
    [NpcInfo(437, "Soram (Trainee)")] internal class SoramTrainee : Soram { public SoramTrainee() => Scale = 1.3f; }
    [NpcInfo(438, "Persona")] internal class PersonaDS7 : Persona { }
    [NpcInfo(439, "Dreadfear")] internal class DreadfearDS7 : Dreadfear { }
    [NpcInfo(440, "Dark Elf")]
    internal class DarkElfDS7 : DarkElf
    {
        protected override string ModelPath => "Monster/Monster93.bmd";
        public DarkElfDS7() => Scale = 1.5f;
    }

    [NpcInfo(409, "Balram (Trainee Soldier)")] internal class BalramTraineeSoldier : Balram { public BalramTraineeSoldier() => Scale = 1.25f; }
    [NpcInfo(410, "Death Spirit (Trainee Soldier)")] internal class DeathSpiritTraineeSoldier : DeathSpirit { public DeathSpiritTraineeSoldier() => Scale = 1.25f; }
    [NpcInfo(411, "Soram (Trainee Soldier)")] internal class SoramTraineeSoldier : Soram { public SoramTraineeSoldier() => Scale = 1.3f; }
    [NpcInfo(412, "Dark Elf (Trainee Soldier)")] internal class DarkElfTraineeSoldier : DarkElf { public DarkElfTraineeSoldier() => Scale = 1.7f; }

    [NpcInfo(314, "Scout (Hero)")]
    internal class ScoutHero : LanceScout
    {
        protected override string ModelPath => "Monster/Monster99.bmd";
        public ScoutHero() => Scale = 1.6f;
    }

    [NpcInfo(315, "Werewolf (Hero)")] internal class WerewolfHero : Werewolf { public WerewolfHero() => Scale = 1.65f; }
    [NpcInfo(316, "Balram")] internal class BalramCrywolf : Balram { public BalramCrywolf() => Scale = 1.25f; }
    [NpcInfo(317, "Soram")] internal class SoramCrywolf : Soram { public SoramCrywolf() => Scale = 1.3f; }
}
