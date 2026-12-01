namespace Client.Main.Objects.Monsters
{
    // Kalima 2-7 tiers (and Rogue Centurion in every tier) share the Kalima 1 models, effects and sounds.
    // Ids per OpenMU Kalima1-7 map definitions; Rogue Centurion uses the Centurion model (Monster68).
    [NpcInfo(174, "Death Angel")]
    internal class DeathAngel2 : DeathAngel { }

    [NpcInfo(182, "Death Angel")]
    internal class DeathAngel3 : DeathAngel { }

    [NpcInfo(190, "Death Angel")]
    internal class DeathAngel4 : DeathAngel { }

    [NpcInfo(260, "Death Angel")]
    internal class DeathAngel5 : DeathAngel { }

    [NpcInfo(268, "Death Angel")]
    internal class DeathAngel6 : DeathAngel { }

    [NpcInfo(334, "Death Angel")]
    internal class DeathAngel7 : DeathAngel { }

    [NpcInfo(176, "Blood Soldier")]
    internal class BloodSoldier2 : BloodSoldier { }

    [NpcInfo(184, "Blood Soldier")]
    internal class BloodSoldier3 : BloodSoldier { }

    [NpcInfo(192, "Blood Soldier")]
    internal class BloodSoldier4 : BloodSoldier { }

    [NpcInfo(262, "Blood Soldier")]
    internal class BloodSoldier5 : BloodSoldier { }

    [NpcInfo(270, "Blood Soldier")]
    internal class BloodSoldier6 : BloodSoldier { }

    [NpcInfo(333, "Blood Soldier")]
    internal class BloodSoldier7 : BloodSoldier { }

    [NpcInfo(177, "Aegis")]
    internal class Aegis2 : Aegis { }

    [NpcInfo(185, "Aegis")]
    internal class Aegis3 : Aegis { }

    [NpcInfo(193, "Aegis")]
    internal class Aegis4 : Aegis { }

    [NpcInfo(263, "Aegis")]
    internal class Aegis5 : Aegis { }

    [NpcInfo(271, "Aegis")]
    internal class Aegis6 : Aegis { }

    [NpcInfo(331, "Aegis")]
    internal class Aegis7 : Aegis { }

    internal abstract class RogueCenturion : LordCenturion
    {
        protected RogueCenturion() => Scale = 1f;
    }

    [NpcInfo(148, "Rogue Centurion")]
    internal class RogueCenturion1 : RogueCenturion { }

    [NpcInfo(178, "Rogue Centurion")]
    internal class RogueCenturion2 : RogueCenturion { }

    [NpcInfo(186, "Rogue Centurion")]
    internal class RogueCenturion3 : RogueCenturion { }

    [NpcInfo(194, "Rogue Centurion")]
    internal class RogueCenturion4 : RogueCenturion { }

    [NpcInfo(264, "Rogue Centurion")]
    internal class RogueCenturion5 : RogueCenturion { }

    [NpcInfo(272, "Rogue Centurion")]
    internal class RogueCenturion6 : RogueCenturion { }

    [NpcInfo(332, "Rogue Centurion")]
    internal class RogueCenturion7 : RogueCenturion { }

    [NpcInfo(179, "Necron")]
    internal class Necron2 : Necron { }

    [NpcInfo(187, "Necron")]
    internal class Necron3 : Necron { }

    [NpcInfo(195, "Necron")]
    internal class Necron4 : Necron { }

    [NpcInfo(265, "Necron")]
    internal class Necron5 : Necron { }

    [NpcInfo(273, "Necron")]
    internal class Necron6 : Necron { }

    [NpcInfo(335, "Necron")]
    internal class Necron7 : Necron { }

    [NpcInfo(180, "Schriker")]
    internal class Schriker2 : Schriker { }

    [NpcInfo(188, "Schriker")]
    internal class Schriker3 : Schriker { }

    [NpcInfo(196, "Schriker")]
    internal class Schriker4 : Schriker { }

    [NpcInfo(266, "Schriker")]
    internal class Schriker5 : Schriker { }

    [NpcInfo(274, "Schriker")]
    internal class Schriker6 : Schriker { }

    [NpcInfo(337, "Schriker")]
    internal class Schriker7 : Schriker { }
}
