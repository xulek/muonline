using Client.Main.Controls;
using Client.Main.Core.Client;
using Client.Main.Core.Models;
using Client.Main.Models;
using Client.Main.Objects;
using System.Collections.Concurrent;

namespace Client.Main.Networking.PacketHandling.Handlers
{
    public partial class ScopeHandler
    {
        private readonly ConcurrentQueue<DroppedItemWorkItem> _droppedItemQueue = new();
        private readonly ConcurrentDictionary<ushort, ScopeObject> _pendingDrops = new();
        private int _droppedItemWorkerRunning;

        private bool IsCurrentDrop(ushort id, ScopeObject drop) =>
            _pendingDrops.TryGetValue(id, out var pending) && ReferenceEquals(pending, drop) &&
            ReferenceEquals(_scopeManager.GetScopeObjectByMaskedId(id), drop);

        internal static bool TryPublishDrop(WalkableWorldControl world, ScopeManager scope, ScopeObject entry, DroppedItemObject drop)
        {
            if (drop.Status != GameControlStatus.Ready || !IsSpawnTargetWorldValid(world, entry.MapId) ||
                !ReferenceEquals(scope.GetScopeObjectByMaskedId(entry.Id), entry))
                return false;

            // Both the packet worker and the loading screen may have loaded this drop.
            var existing = world.FindDroppedItemById(entry.Id);
            if (existing != null && existing.Represents(entry))
                return false;

            drop.PrepareRenderResourcesForFirstFrame();
            if (existing != null)
                WorldMutationQueue.RemoveAndRecycle(world, existing);
            world.Objects.Add(drop);
            return true;
        }

        private readonly struct DroppedItemWorkItem
        {
            public DroppedItemWorkItem(
                ScopeObject dropObj,
                ushort maskedId,
                string soundPath,
                bool isFreshDrop)
            {
                DropObject = dropObj;
                MaskedId = maskedId;
                SoundPath = soundPath;
                IsFreshDrop = isFreshDrop;
            }

            public ScopeObject DropObject { get; }
            public ushort MaskedId { get; }
            public string SoundPath { get; }
            public bool IsFreshDrop { get; }
        }
    }
}
