using System.Numerics;
using System.Reflection;
using Client.Data.BMD;
using Client.Data.Texture;
using Client.Main.Data;
using Client.Main.Scenes;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

internal static class DataReaderChecks
{
    public static async Task RunAsync(Action<bool, string, string> check)
    {
        CheckLoginFiles(check);
        CheckGates(check);
        await CheckAnimationAsync(check);
        await CheckRowsAsync(check);
    }

    private static void CheckLoginFiles(Action<bool, string, string> check)
    {
        var exists = typeof(LoadScene).GetMethod("CheckAssetsExist", BindingFlags.Static | BindingFlags.NonPublic)!;
        var root = Directory.CreateTempSubdirectory();
        bool Ready() => (bool)exists.Invoke(null, [root.FullName])!;
        try
        {
            string world = root.CreateSubdirectory("world95").FullName;
            string map = Path.Combine(world, "EncTerrain95.map");
            File.WriteAllBytes(Path.Combine(world, "EncTerrain95.att"), new byte[65540]);
            File.WriteAllBytes(Path.Combine(world, "TerrainHeight.ozb"), new byte[66620]);
            File.WriteAllBytes(map, new byte[196610]);
            check(!Ready(), "Login terrain alone cannot replace missing gates", "");
            string gates = Path.Combine(root.FullName, "gate.bmd");
            File.WriteAllBytes(gates, new byte[27]);
            check(!Ready(), "A partial final gate cannot silently disappear from the gate list", "");
            File.WriteAllBytes(gates, new byte[14]);
            check(Ready(), "Manual data with mixed file name casing does not require an install marker", "");
            File.WriteAllBytes(map, new byte[196609]);
            check(!Ready(), "A truncated terrain layer must not skip repair on the next launch", "");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void CheckGates(Action<bool, string, string> check)
    {
        var manager = new GateDataManager();
        var gates = new[]
        {
            new BMDGate { Flag = 1, Map = 5, X1 = 2, X2 = 4, Y1 = 1, Y2 = 3, Target = 1 },
            new BMDGate { Flag = 2, Map = 7 }
        };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(GateDataManager).GetField("_gates", flags)!.SetValue(manager, gates);
        typeof(GateDataManager).GetField("_gatesByMap", flags)!.SetValue(manager,
            new Dictionary<byte, BMDGate[]> { [5] = gates });
        check(manager.GetTeleport(4, 2, 1) == null && manager.GetTeleport(5, 5, 1) == null,
            "Movement on an unmapped world or outside the gate sends no transfer", "");
        check(manager.GetTeleport(5, 2, 1) is { Index: 0, Target.Map: 7 },
            "Crossing the gate boundary resolves the original gate index and destination", "");
        gates[0].Target = 2;
        check(manager.GetTeleport(5, 2, 1) == null, "A removed destination cannot trigger a transfer", "");
    }

    private static async Task CheckAnimationAsync(Action<bool, string, string> check)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)0); // Embedded stream positioned at the first model byte.
        writer.Write("BMD"u8);
        writer.Write((byte)10);
        writer.Write(new byte[32]);
        writer.Write((ushort)0); // meshes
        writer.Write((ushort)1); // bones
        writer.Write((ushort)1); // actions
        writer.Write((short)2);  // keyframes
        writer.Write(true);      // locked positions
        for (int i = 1; i <= 6; i++) writer.Write((float)i);
        writer.Write(false);     // real bone
        writer.Write(new byte[32]);
        writer.Write((short)-1);
        for (int i = 7; i <= 12; i++) writer.Write((float)i);
        for (int i = 0; i < 5; i++) writer.Write(0f);
        writer.Write(MathF.PI);

        var reader = new BMDReader();
        stream.Position = 1;
        var model = await reader.Load(stream);
        var bone = model.Bones[0].Matrixes[0];
        check(model.Actions[0].Positions[1] == new Vector3(4, 5, 6)
            && bone.Position[0] == new Vector3(7, 8, 9) && bone.Position[1] == new Vector3(10, 11, 12)
            && bone.Rotation[1] == new Vector3(0, 0, MathF.PI)
            && bone.Quaternion[0] == Quaternion.Identity && bone.Quaternion[1].Z > 0.999f,
            "Block reads keep locked positions, bone frames and rotations aligned", "");
        stream.SetLength(stream.Length - 1);
        stream.Position = 1;
        bool truncated = false;
        try { await reader.Load(stream); }
        catch (EndOfStreamException) { truncated = true; }
        check(truncated, "A partial final rotation cannot silently create an animation frame", "");
    }

    private static async Task CheckRowsAsync(Action<bool, string, string> check)
    {
        foreach (int height in new[] { 2, 3 })
        {
            using var image = new Image<Rgb24>(2, height);
            image[0, 0] = new Rgb24(255, 255, 255);
            using var stream = new MemoryStream();
            image.SaveAsJpeg(stream);
            var jpeg = stream.ToArray();
            var bytes = new byte[24 + jpeg.Length];
            jpeg.CopyTo(bytes, 24);
            using var decoded = Image.Load<Rgb24>(jpeg);
            var expected = new byte[2 * height * 3];
            decoded.CopyPixelDataTo(expected);
            foreach (byte flag in new byte[] { 0, 1 })
            {
                bytes[17] = flag;
                using var input = new MemoryStream(bytes);
                var texture = await new OZJReader().Load(input);
                check(texture.Data.SequenceEqual(expected), "OZJ keeps the JPEG row order",
                    $"height={height}, flag={flag}");
            }
        }
    }
}
