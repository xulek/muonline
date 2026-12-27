using Microsoft.Xna.Framework;

namespace Client.Main.Objects.Monsters
{
    // GMEmpireGuardian1::PlaceGate uses map IDs 69–72 (world folders 70–73).
    // Only the visual transform is aligned to the walls. Keep server tiles intact for targeting.
    public abstract class ImperialGuardianGate : MonsterObject
    {
        protected ImperialGuardianGate()
        {
            Blood = false;
        }

        protected override void RecalculateWorldPosition()
        {
            base.RecalculateWorldPosition();
            if (Parent != null || World == null)
                return;

            var (x, y, scale) = (this, World.WorldIndex, (int)Location.X, (int)Location.Y) switch
            {
                (CastleGate2, 70, 234, 28) => (23450, 2820, 1f),
                (CastleGate2, 70, 216, 80) => (21650, 8000, 1f),
                (CastleGate2, 70, 194, 25) => (19450, 2530, 1f),
                (CastleGate2, 70, >= 153 and <= 155, >= 52 and <= 54) => (15510, 5360, 1.15f),
                (CastleGate2, 70, 180, 79) => (18070, 7950, 1f),
                (CastleGate2, 71, >= 74 and <= 76, >= 66 and <= 68) => (7620, 6740, 1.17f),
                (CastleGate2, 71, >= 18 and <= 20, >= 64 and <= 66) => (1950, 6500, 1f),
                (CastleGate2, 71, >= 36 and <= 38, >= 92 and <= 94) => (3770, 9250, 1.1f),
                (CastleGate2, 71, >= 54 and <= 56, >= 153 and <= 155) => (5515, 15350, 1.15f),
                (CastleGate2, 71, >= 106 and <= 108, >= 111 and <= 113) => (10830, 11180, 1.05f),
                (CastleGate2, 72, >= 145 and <= 147, >= 190 and <= 192) => (14700, 19140, 1.28f),
                (CastleGate2, 72, >= 88 and <= 90, >= 194 and <= 196) => (9010, 19580, 1.1f),
                (CastleGate2, 72, >= 221 and <= 223, >= 133 and <= 135) => (22300, 13360, 1.1f),
                (CastleGate2, 72, >= 222 and <= 224, >= 192 and <= 194) => (22305, 19280, 1.1f),
                (CastleGate2, 72, >= 166 and <= 168, >= 216 and <= 218) => (16720, 21750, 1.23f),
                (CastleGate1, 70, 233, 55) => (23350, 5520, 1f),
                (CastleGate1, 70, >= 165 and <= 167, >= 25 and <= 27) => (16710, 2620, 1f),
                (CastleGate1, 71, >= 49 and <= 51, >= 64 and <= 66) => (5075, 6490, 1f),
                (CastleGate1, 71, >= 40 and <= 42, >= 116 and <= 118) => (4200, 11680, 1f),
                (CastleGate1, 72, >= 118 and <= 120, >= 191 and <= 193) => (11985, 19250, 0.9f),
                (CastleGate1, 72, >= 221 and <= 223, >= 159 and <= 161) => (22300, 16000, 1.08f),
                (CastleGate3, 73, >= 49 and <= 51, >= 68 and <= 70) => (5080, 6920, 1f),
                (CastleGate3, 73, >= 51 and <= 53, >= 190 and <= 192) => (5270, 19120, 1f),
                (CastleGate3, 73, >= 196 and <= 198, >= 131 and <= 133) => (19750, 13220, 1f),
                (CastleGate4, 73, >= 80 and <= 82, >= 68 and <= 70) => (8115, 6880, 0.8f),
                (CastleGate4, 73, >= 31 and <= 33, >= 89 and <= 91) => (3250, 9000, 0.9f),
                (CastleGate4, 73, >= 33 and <= 35, >= 175 and <= 177) => (3470, 17600, 0.8f),
                (CastleGate4, 73, >= 68 and <= 70, >= 165 and <= 167) => (6915, 16650, 0.9f),
                (CastleGate4, 73, >= 155 and <= 157, >= 131 and <= 133) => (15710, 13250, 0.9f),
                (CastleGate4, 73, >= 223 and <= 225, >= 158 and <= 160) => (22500, 16000, 0.8f),
                (CastleGate4, 73, >= 213 and <= 215, >= 23 and <= 25) => (21480, 2430, 0.9f),
                _ => (0, 0, 0f)
            };
            if (scale == 0f)
                return;

            Matrix transform = Matrix.CreateScale(scale) * WorldPosition;
            transform.Translation = new Vector3(x, y, Position.Z);
            WorldPosition = transform;
        }
    }
}
