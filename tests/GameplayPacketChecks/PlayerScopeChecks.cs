using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Client.Main.Controls;
using Client.Main.Core.Client;
using Client.Main.Core.Models;
using Client.Main.Helpers;
using Client.Main.Models;
using Client.Main.Networking.PacketHandling.Handlers;
using Client.Main.Objects;
using Client.Main.Objects.Player;

internal static class PlayerScopeChecks
{
    internal static async Task RunAsync(CharacterState state, ScopeManager scope, Func<byte[], Task> route,
        Func<byte, byte[], byte[]> c2, Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var snapshot = typeof(ScopeHandler).GetMethod("SnapshotPendingPlayers", flags)!
            .CreateDelegate<Func<ushort, List<PlayerScopeObject>>>();
        var current = typeof(ScopeHandler).GetMethod("IsCurrentPlayer", flags)!
            .CreateDelegate<Func<ushort, PlayerScopeObject, bool>>();

        var mapChanged = typeof(ScopeManager).GetMethod("OnServerMapChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action>(scope);

        const ushort id = 0x2356, npcId = 0x2357, dropId = 0x2358, mapB = 2, mapC = 3;
        byte[] Spawn(string name, byte classCode)
        {
            // Extended 0x12 carries the class separately from the 25 appearance bytes.
            byte[] body = new byte[50];
            BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)(id | 0x8000));
            body[2] = body[4] = 77;
            body[3] = body[5] = 88;
            Encoding.ASCII.GetBytes(name).CopyTo(body, 12);
            body[22] = classCode;
            body[24] = 0x4B;
            return c2(0x12, body);
        }

        ushort originalMap = state.MapId;
        try
        {
            state.UpdateMap(mapB);
            await route(Spawn("First", 4));
            var first = snapshot(mapB).SingleOrDefault(p => p.Id == id);
            check(first != null && first.Name == "First" && first.RawId == (id | 0x8000) &&
                  (byte)first.Class == 4 && first.AppearanceData.Length == 25 && first.AppearanceData.Span[0] == 0x4B &&
                  first.PositionX == 77 && first.PositionY == 88,
                "0x12 keeps the class, appearance and spawn flag for a world that is still loading");
            check(first != null && snapshot(mapB).Any(p => p.Id == id && current(mapB, p)),
                "Cancelling a first import leaves the player available for a repeated warp to the same map");

            await route([0xC1, 8, 0x15, 0x23, 0x56, 79, 87, 0]);
            await route([0xC1, 10, 0xD4, 0x23, 0x56, 79, 87, 81, 85, 0]);
            check(first != null && current(mapB, first) && first.PositionX == 81 && first.PositionY == 85,
                "Movement before player publication updates the descriptor used by the outstanding load");

            scope.BeginWorldTransition(mapB, preserveCurrentMapEntries: true, acceptCurrentMapScopeUpdates: true);
            var firstNpc = scope.AddOrUpdateNpcInScope(npcId, npcId, 20, 30, 26, "First", isSummoned: true, direction: 3);
            var firstMoney = scope.AddOrUpdateMoneyInScope(dropId, dropId, 21, 31, 123);
            state.UpdateMap(mapC);
            mapChanged();
            state.UpdateMap(mapB);
            mapChanged();
            check(scope.IsWorldTransitionActive && !scope.ScopeContains(id) &&
                  !scope.ScopeContains(npcId) && !scope.ScopeContains(dropId),
                "A warp away and back during scene initialization must not revive the first visit's player, NPC or Zen");
            var secondNpc = scope.AddOrUpdateNpcInScope(npcId, npcId, 40, 50, 27);
            scope.RemoveObjectFromScope(npcId);
            var thirdNpc = scope.AddOrUpdateNpcInScope(npcId, npcId, 60, 70, 28);
            check(firstNpc.IsSummoned && firstNpc.Direction == 3 && secondNpc.TypeNumber == 27 &&
                  !ReferenceEquals(secondNpc, thirdNpc) && ReferenceEquals(scope.GetScopeObjectByMaskedId(npcId), thirdNpc),
                "Reusing an NPC ID cannot retarget a queued summon or a cancelled load");
            var secondMoney = scope.AddOrUpdateMoneyInScope(dropId, dropId, 41, 51, 222);
            scope.RemoveObjectFromScope(dropId);
            var thirdMoney = scope.AddOrUpdateMoneyInScope(dropId, dropId, 61, 71, 333);
            check(firstMoney.Amount == 123 && secondMoney.Amount == 222 && !ReferenceEquals(secondMoney, thirdMoney),
                "A removed Zen pile keeps the original amount until its old visual is released");
            var oldItem = scope.AddOrUpdateItemInScope(dropId, dropId, 61, 71, [0x10, 0, 0, 0, 0, 0]);
            var newItem = scope.AddOrUpdateItemInScope(dropId, dropId, 62, 72, [0x11, 0, 0, 0, 0, 0]);
            check(oldItem.ItemData.Span[0] == 0x10 && newItem.ItemData.Span[0] == 0x11 &&
                  !ReferenceEquals(oldItem, newItem) && ReferenceEquals(scope.GetScopeObjectByMaskedId(dropId), newItem),
                "Replacing a ground item with the same ID invalidates a delayed import of its old model");

            state.UpdateMap(mapC);
            mapChanged();
            scope.CompleteWorldTransition();
            check(!snapshot(mapC).Any(p => p.Id == id) && !snapshot(mapB).Any(p => p.Id == id),
                "A superseding destination cannot consume the old map's player");
            await route(Spawn("Second", 8));
            var second = snapshot(mapC).SingleOrDefault(p => p.Id == id);
            check(first != null && second != null && second.Name == "Second" && (byte)second.Class == 8 &&
                  first.Name == "First" && !current(mapB, first) && current(mapC, second),
                "A reused ID on another map keeps the new character and invalidates the first load");

            byte[] leave = [0xC1, 6, 0x14, 1, 0, 0];
            BinaryPrimitives.WriteUInt16BigEndian(leave.AsSpan(4), id);
            await route(leave);
            check(second != null && !current(mapC, second) && !snapshot(mapC).Any(p => p.Id == id),
                "0x14 removes a player even if the destination world has not been published yet");
            await route(Spawn("Third", 4));
            check(second != null && !current(mapC, second) && snapshot(mapC).Any(p => p.Id == id && p.Name == "Third"),
                "Leaving and entering scope on the same map cannot revive an earlier asynchronous load");

            // Hold the old visual while the packet router replaces its descriptor.
            // Only the root collection is needed, without loading terrain or graphics.
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            var world = (WalkableWorldControl)RuntimeHelpers.GetUninitializedObject(typeof(Client.Main.Worlds.AcheronWorld));
            var roots = Activator.CreateInstance(typeof(ChildrenCollection<WorldObject>), instance, null, [null, true], null);
            typeof(WorldControl).GetProperty(nameof(WorldControl.Objects))!.SetValue(world, roots);
            var entry = typeof(WalkerObject).GetProperty("ScopeEntry", instance)!;
            var deathTarget = typeof(ScopeHandler).GetMethod("ResolveDeathTarget", flags)!
                .CreateDelegate<Func<WalkableWorldControl, WalkerObject, ScopeObject?, ScopeObject?, WalkerObject?>>();
            var remove = typeof(ScopeHandler).GetMethod("RemoveStaleWalker", flags)!
                .CreateDelegate<Action<WalkableWorldControl, WalkerObject, ScopeObject?>>();

            foreach (bool isNpc in new[] { false, true })
            {
                if (isNpc)
                    scope.AddOrUpdateNpcInScope(id, id, 11, 12, 26);
                WalkerObject visible = isNpc ? new HitReactionProbe() : new PlayerObject();
                visible.NetworkId = id;
                visible.World = world;
                entry.SetValue(visible, scope.GetScopeObjectByMaskedId(id));
                world.Objects.Add(visible);
                if (isNpc)
                    scope.AddOrUpdateNpcInScope(id, id, 13, 14, 27);
                else
                    await route(Spawn("Loading", 8));

                var loading = scope.GetScopeObjectByMaskedId(id);
                await route([0xC1, 9, 0x17, 0x23, 0x56, 0, 0, 0, 0x42]);
                var target = deathTarget(world, visible, loading, scope.GetScopeObjectByMaskedId(id));
                check(loading != null && !scope.ScopeContains(id) && target == null &&
                      !world.Objects.Contains(visible) && visible.Status == GameControlStatus.Disposed,
                    $"Death during replacement retires the previous {visible.GetType().Name} without animating it");
            }

            await route(Spawn("Newest", 4));
            var newest = scope.GetScopeObjectByMaskedId(id);
            var replacement = new PlayerObject { NetworkId = id, World = world };
            entry.SetValue(replacement, newest);
            world.Objects.Add(replacement);
            var staleDeath = deathTarget(world, replacement, second, newest);
            remove(world, replacement, newest);
            check(newest != null && staleDeath == null && world.Objects.Contains(replacement) &&
                  deathTarget(world, replacement, newest, null) == replacement,
                "A late death or removal protects a newer spawn while its own death still animates");
            world.Walker = replacement;
            remove(world, replacement, null);
            check(world.Objects.Contains(replacement), "A stale removal cannot dispose the local walker");
            world.Walker = null;
            await route(Spawn("Pending", 8));
            await route(leave);
            remove(world, replacement, scope.GetScopeObjectByMaskedId(id));
            check(!world.Objects.Contains(replacement), "Leaving before replacement publication also clears the old visual");
        }
        finally
        {
            if (scope.IsWorldTransitionActive)
                scope.CompleteWorldTransition();
            scope.RemoveObjectFromScope(id);
            scope.RemoveObjectFromScope(npcId);
            scope.RemoveObjectFromScope(dropId);
            state.UpdateMap(originalMap);
        }
    }
}
