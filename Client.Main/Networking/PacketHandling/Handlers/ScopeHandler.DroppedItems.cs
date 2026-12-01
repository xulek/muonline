using Client.Main.Core.Models;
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
            _scopeManager.GetScopeObjectByMaskedId(id)?.ObjectType == drop.ObjectType;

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
