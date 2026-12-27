using Client.Data.BMD;
using Client.Main.Core.Utilities;
using Client.Main.Models;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace Client.Main.Data
{
    public class GateTeleport
    {
        public ushort Index { get; set; }
        public BMDGate Source { get; set; }
        public BMDGate Target { get; set; }
    }
    public class GateDataManager
    {
        private static GateDataManager _instance;
        public static GateDataManager Instance => _instance ??= new GateDataManager();

        private BMDGate[] _gates;

        private Dictionary<byte, BMDGate[]> _gatesByMap = [];

        internal static string GetGatesPath(string dataPath) =>
            Utils.GetActualPath(Path.Combine(dataPath, "Gate.bmd"));

        public async Task LoadData()
        {
            var reader = new BMDGateReader();
            var gatesPath = GetGatesPath(Constants.DataPath);
            var gates = await reader.Load(gatesPath);
            if (gates.Length == 0)
                throw new InvalidDataException("Gate.bmd contains no gate records.");

            // Group gates by map for faster access
            _gates = gates;
            _gatesByMap = _gates
                .GroupBy(g => g.Map)
                .ToDictionary(g => g.Key, g => g.ToArray());
        }

        public GateTeleport GetTeleport(byte mapId, byte x, byte y)
        {
            if (!_gatesByMap.TryGetValue(mapId, out var gatesInMap))
                return null;

            var sourceGate = gatesInMap.FirstOrDefault(g => g.Flag == 1 && x >= g.X1 && x <= g.X2 && y >= g.Y1 && y <= g.Y2);

            if (sourceGate.Flag == 0 || sourceGate.Target >= _gates.Length)
                return null;

            var targetGate = _gates[sourceGate.Target];

            var index = Array.IndexOf(_gates, sourceGate);

            return new GateTeleport
            {
                Index = (ushort)index,
                Source = sourceGate,
                Target = targetGate
            };
        }
    }
}
