using System;
using System.Buffers;
using Client.Main.Controllers;
using Client.Main.Graphics;
using Client.Main.Models;
using Client.Main.Objects.Player;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Client.Main.Objects
{
    public abstract partial class ModelObject
    {
        // Draw the equipped meshes with a separate pose. Never rewind the live animation or
        // overwrite its CPU/GPU skinning buffers, which may be shared with another player.
        internal static void DrawFighterGhost(PlayerObject player, PlayerAction action, float frame, Matrix world, float opacity)
        {
            if (!player.Visible || player.IsCloaked || player.TotalAlpha <= 0f || player.Model?.Bones is not { Length: > 0 } bones ||
                player.Model.Actions is not { } actions || (uint)action >= actions.Length || actions[(int)action] is not { } clip)
                return;

            int keys = Math.Max(1, clip.LockPositions ? clip.NumAnimationKeys - 1 : clip.NumAnimationKeys);
            frame = MathHelper.Clamp(frame, 0f, keys - 1);
            int key = (int)frame;
            var pose = ArrayPool<Matrix>.Shared.Rent(bones.Length);
            try
            {
                // Dummy bones are skipped by the sampler. They must not inherit pooled data.
                pose.AsSpan(0, bones.Length).Fill(Matrix.Identity);
                player.ComputeBoneMatrixTo((int)action, key, Math.Min(keys - 1, key + 1), frame - key, pose);
                DrawFighterBody(player, pose.AsSpan(0, bones.Length), world, opacity, false);
            }
            finally
            {
                ArrayPool<Matrix>.Shared.Return(pose);
            }
        }

        // MonkSystem::RageFighterEffect: white underneath, textured body over it.
        // Composite the complementary white weight over the already rendered body.
        internal static void DrawFighterBuffFlash(PlayerObject player)
        {
            float frame = (float)player.AnimationFramePosition;
            float textureWeight = frame < 4f ? 1f - frame * 0.1f :
                                  frame > 8f ? (frame - 6f) * 0.1f + 0.4f : 0f;
            if (textureWeight < 1f && player.GetBoneTransforms() is { Length: > 0 } pose)
                DrawFighterBody(player, pose, player.WorldPosition, 1f - textureWeight, true);
        }

        private static void DrawFighterBody(PlayerObject player, ReadOnlySpan<Matrix> pose, Matrix world, float opacity, bool white)
        {
            if (GraphicsManager.Instance?.AlphaTestEffect3D is not { IsDisposed: false } effect)
                return;
            var device = effect.GraphicsDevice;
            var blend = device.BlendState;
            var depth = device.DepthStencilState;
            var raster = device.RasterizerState;
            var sampler = device.SamplerStates[0];
            var texture = device.Textures[0];
            var oldTexture = effect.Texture;
            var oldWorld = effect.World;
            var oldView = effect.View;
            var oldProjection = effect.Projection;
            var oldAlpha = effect.Alpha;
            var oldColor = effect.DiffuseColor;
            var oldReference = effect.ReferenceAlpha;
            var oldComparison = effect.AlphaFunction;
            var oldVertexColor = effect.VertexColorEnabled;
            var oldFog = effect.FogEnabled;
            var oldStart = effect.FogStart;
            var oldEnd = effect.FogEnd;
            var oldFogColor = effect.FogColor;
            try
            {
                device.BlendState = BlendState.NonPremultiplied;
                device.DepthStencilState = DepthStencilState.DepthRead;
                device.RasterizerState = _cullClockwise;
                device.SamplerStates[0] = SamplerState.LinearWrap;
                effect.World = world;
                effect.View = Camera.Instance.View;
                effect.Projection = Camera.Instance.Projection;
                effect.Alpha = 1f;
                effect.DiffuseColor = Vector3.One;
                effect.ReferenceAlpha = 0;
                effect.AlphaFunction = CompareFunction.Greater;
                effect.VertexColorEnabled = true;
                effect.FogEnabled = white;
                if (white)
                {
                    // Full white fog preserves the cutout mask of each body texture.
                    effect.FogColor = Vector3.One;
                    effect.FogStart = -2f;
                    effect.FogEnd = -1f;
                }

                player.Helm?.DrawFighterPart(effect, pose, opacity);
                player.HelmMask?.DrawFighterPart(effect, pose, opacity);
                player.Armor?.DrawFighterPart(effect, pose, opacity);
                player.Gloves?.DrawFighterPart(effect, pose, opacity);
                player.Pants?.DrawFighterPart(effect, pose, opacity);
                player.Boots?.DrawFighterPart(effect, pose, opacity);
            }
            finally
            {
                effect.Texture = oldTexture;
                effect.World = oldWorld;
                effect.View = oldView;
                effect.Projection = oldProjection;
                effect.Alpha = oldAlpha;
                effect.DiffuseColor = oldColor;
                effect.ReferenceAlpha = oldReference;
                effect.AlphaFunction = oldComparison;
                effect.VertexColorEnabled = oldVertexColor;
                effect.FogEnabled = oldFog;
                effect.FogStart = oldStart;
                effect.FogEnd = oldEnd;
                effect.FogColor = oldFogColor;
                device.BlendState = blend;
                device.DepthStencilState = depth;
                device.RasterizerState = raster;
                device.SamplerStates[0] = sampler;
                device.Textures[0] = texture;
            }
        }

        private void DrawFighterPart(AlphaTestEffect effect, ReadOnlySpan<Matrix> pose, float opacity)
        {
            if (!Visible || TotalAlpha <= 0f || Model?.Meshes is not { } meshes)
                return;

            var tint = new Color(1f, 1f, 1f, MathHelper.Clamp(opacity * TotalAlpha, 0f, 1f));
            for (int i = 0; i < meshes.Length; i++)
            {
                if (GetMeshTexture(i) is not { IsDisposed: false } texture || IsHiddenMesh(i))
                    continue;

                var mesh = meshes[i];
                var triangles = mesh.Triangles;
                if (triangles.Length == 0)
                    continue;
                var vertices = ArrayPool<VertexPositionColorTexture>.Shared.Rent(triangles.Length * 3);
                try
                {
                    int count = 0;
                    foreach (var triangle in triangles)
                    {
                        if (triangle.Polygon != 3 || triangle.VertexIndex is not { Length: >= 3 } ||
                            triangle.TexCoordIndex is not { Length: >= 3 })
                            continue;
                        int start = count;
                        for (int corner = 0; corner < 3; corner++)
                        {
                            if ((uint)triangle.VertexIndex[corner] >= mesh.Vertices.Length ||
                                (uint)triangle.TexCoordIndex[corner] >= mesh.TexCoords.Length)
                            {
                                count = start;
                                break;
                            }
                            var vertex = mesh.Vertices[triangle.VertexIndex[corner]];
                            var uv = mesh.TexCoords[triangle.TexCoordIndex[corner]];
                            var position = new Vector3(vertex.Position.X, vertex.Position.Y, vertex.Position.Z);
                            if ((uint)vertex.Node < pose.Length)
                                position = Vector3.Transform(position, pose[vertex.Node]);
                            vertices[count++] = new VertexPositionColorTexture(position, tint, new Vector2(uv.U, uv.V));
                        }
                    }
                    if (count == 0)
                        continue;
                    effect.Texture = texture;
                    effect.CurrentTechnique.Passes[0].Apply();
                    effect.GraphicsDevice.DrawUserPrimitives(PrimitiveType.TriangleList, vertices, 0, count / 3);
                }
                finally
                {
                    ArrayPool<VertexPositionColorTexture>.Shared.Return(vertices);
                }
            }
        }
    }
}
