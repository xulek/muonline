using Android.Content;
using Android.OS;
using Android.Util;
using Client.Main;
using Client.Main.Models;
using Client.Main.Scenes;
using Microsoft.Xna.Framework;
using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace MuAndroid
{
    // On devices without performance hint sessions, touch input can move the game
    // thread to the smallest cores for several frames. Leave the choice among
    // larger cores to Android and restore the original mask outside gameplay.
    internal sealed class GameplayCpuAffinity : GameComponent
    {
        private readonly int _tid = Android.OS.Process.MyTid();
        private readonly ulong _original;
        private readonly ulong _gameplay;
        private bool _applied;

        [DllImport("libc", EntryPoint = "sched_getaffinity")]
        private static extern int GetAffinity(int tid, nuint size, out ulong mask);

        [DllImport("libc", EntryPoint = "sched_setaffinity")]
        private static extern int SetAffinity(int tid, nuint size, ref ulong mask);

        public GameplayCpuAffinity(MuGame game, Context context) : base(game)
        {
            Enabled = false;
            if (OperatingSystem.IsAndroidVersionAtLeast(31) &&
                context.GetSystemService(Context.PerformanceHintService) is PerformanceHintManager { PreferredUpdateRateNanos: > 0 })
                return;

            if (GetAffinity(_tid, sizeof(ulong), out _original) != 0)
                return;

            // Read the topology once during startup, never while walking. Some
            // kernels don't expose it to apps. Keep the system policy in that case.
            int minimum = int.MaxValue;
            ulong smallest = 0;
            try
            {
                for (ulong remaining = _original; remaining != 0; remaining &= remaining - 1)
                {
                    int cpu = BitOperations.TrailingZeroCount(remaining);
                    string path = $"/sys/devices/system/cpu/cpu{cpu}/cpu_capacity";
                    if (!int.TryParse(File.ReadAllText(path), out int capacity) || capacity <= 0)
                        return;
                    if (capacity < minimum)
                    {
                        minimum = capacity;
                        smallest = 0;
                    }
                    if (capacity == minimum)
                        smallest |= 1UL << cpu;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            _gameplay = _original & ~smallest;
            if (BitOperations.PopCount(_gameplay) < 2)
                return;

            Enabled = true;
            game.Deactivated += OnDeactivated;
        }

        public override void Update(GameTime gameTime) =>
            Apply(Game.IsActive && ((MuGame)Game).ActiveScene is GameScene { Status: GameControlStatus.Ready });

        private void OnDeactivated(object sender, EventArgs e) => Apply(false);

        private void Apply(bool gameplay)
        {
            if (gameplay == _applied)
                return;

            ulong mask = gameplay ? _gameplay : _original;
            if (SetAffinity(_tid, sizeof(ulong), ref mask) == 0)
                _applied = gameplay;
            else
            {
                Enabled = false;
                Log.Warn("MuAndroid", "Could not change game thread CPU affinity.");
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Game.Deactivated -= OnDeactivated;
                Apply(false);
            }
            base.Dispose(disposing);
        }
    }
}
