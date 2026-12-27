using Client.Main.Controls;

namespace Client.Main.Networking.PacketHandling.Handlers
{
    public partial class ScopeHandler
    {
        private bool TryGetEventWorld(long generation, out WalkableWorldControl world)
        {
            return TryGetActiveWalkableWorld(out world) && world.MapId == _characterState.MapId &&
                   generation == _scopeManager.CurrentWorldGeneration;
        }

        private static bool TryGetActiveWalkableWorld(out WalkableWorldControl world)
        {
            world = MuGame.Instance?.ActiveScene?.World as WalkableWorldControl;
            return world != null;
        }
    }
}
