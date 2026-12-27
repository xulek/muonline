#nullable enable
using Client.Main.Objects.Effects.Joints;
using Client.Main.Objects.Player;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MUnique.OpenMU.Network.Packets;
using System;
using System.Threading.Tasks;

namespace Client.Main.Objects.Effects.Cloth
{
    /// <summary>Class hair and default armour panels from UpdateCloakCloth, independent of equipped wings.</summary>
    internal sealed class DarkLordCloth : IDisposable
    {
        private readonly SourceClothSet _hair = new(
            Hair(new Vector3(0f, 0f, 20f), 6, PhysicsClothType.MaskLight, 10, 50),
            Hair(new Vector3(0f, 5f, 18f), 5, PhysicsClothType.DrawBlend, 8, 40));
        private readonly SourceQuadBatch _lights = new(6 * 5);
        private readonly Task _hairLoad;
        private SourceClothSet? _skirt;
        private Task? _skirtLoad;
        private string? _skirtTexture;

        public DarkLordCloth() => _hairLoad = _hair.LoadAsync();

        private static ClothDefinition Hair(Vector3 offset, int columns, PhysicsClothType draw, byte min, byte max) => new()
        {
            Bone = 20,
            Offset = offset,
            NumHor = columns,
            NumVer = 5,
            Width = 30f,
            Height = 70f,
            FrontTexture = "Monster/iui06.jpg",
            Type = PhysicsClothType.Curved | PhysicsClothType.Rubber2 | PhysicsClothType.ShortShoulder |
                   PhysicsClothType.OptHair | draw,
            WindMin = min,
            WindMax = max,
            Spheres = new[]
            {
                new ClothCollisionSphere(new Vector3(-10f, 20f, 20f), 27f, 17),
                new ClothCollisionSphere(new Vector3(10f, 20f, 20f), 27f, 17),
            },
        };

        public void Update(PlayerObject owner)
        {
            // ResetBodyPartToClassDefaultAsync clears the material group before loading the class skin.
            string? texture = owner.Armor is not { MaterialItemGroup: < 0, Hidden: false, Model: not null }
                ? null
                : owner.CharacterClass == CharacterClassNumber.LordEmperor ? "Player/dark3chima3.tga" : "Player/kaa.tga";
            if (texture != _skirtTexture)
            {
                _skirtTexture = texture;
                _skirt = texture == null ? null : new SourceClothSet(new ClothDefinition
                {
                    Bone = 18,
                    Offset = new Vector3(0f, 10f, -5f),
                    NumHor = 5,
                    NumVer = 5,
                    Width = 50f,
                    Height = 90f,
                    FrontTexture = texture,
                    Type = PhysicsClothType.DrawAlpha | PhysicsClothType.Heavy |
                           PhysicsClothType.Sticked | PhysicsClothType.ShortShoulder,
                    Spheres = new[] { new ClothCollisionSphere(new Vector3(0f, -15f, -20f), 30f, 2) },
                });
                _skirtLoad = _skirt?.LoadAsync();
            }

            float time = owner.ClothTimeStep;
            if (_hairLoad.IsCompletedSuccessfully && _hair.HasTextures)
                _hair.Move(owner, time);
            if (_skirtLoad?.IsCompletedSuccessfully == true && _skirt is { HasTextures: true })
                _skirt.Move(owner, time);
        }

        public void Draw(GraphicsDevice device, float alpha)
        {
            if (_hairLoad.IsCompletedSuccessfully && _hair.HasTextures)
            {
                _hair.Draw(device, Vector3.One, alpha);
                _lights.Initialize(device);
                _hair.DrawLights(_lights, alpha);
            }
            if (_skirtLoad?.IsCompletedSuccessfully == true)
                _skirt?.Draw(device, Vector3.One, alpha);
        }

        public void Dispose() => _lights.Dispose();
    }
}
