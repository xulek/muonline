#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Client.Main.Core.Client;
using Client.Main.Core.Utilities;

namespace Client.Main.Networking.PacketHandling
{
    internal sealed record PlayerShopList(ushort OwnerId, string OwnerName, string ShopName,
        bool IsUpdate, IReadOnlyList<(byte Slot, byte[] ItemData, uint Price)> Items);

    internal sealed record PlayerShopBuyResultData(ushort SellerId, byte Result, byte InventorySlot, byte[] ItemData)
    {
        public bool Success => Result == 1;
    }

    internal static class PlayerShopTitlesParser
    {
        private const int HeaderLength = 6;
        private const int EntryLength = 38;

        /// <summary>Parses 0x3F/00: the shop titles of players that entered the scope.</summary>
        public static bool TryParse(ReadOnlySpan<byte> data, out IReadOnlyList<(ushort PlayerId, string Title)>? shops)
        {
            shops = null;
            if (data.Length < HeaderLength || data[0] != 0xC2 || BinaryPrimitives.ReadUInt16BigEndian(data[1..]) != data.Length ||
                data[3] != 0x3F || data[4] != 0x00 || data.Length != HeaderLength + data[5] * EntryLength)
                return false;

            var list = new List<(ushort PlayerId, string Title)>(data[5]);
            for (int i = 0; i < data[5]; i++)
            {
                var entry = data.Slice(HeaderLength + i * EntryLength, EntryLength);
                list.Add((BinaryPrimitives.ReadUInt16BigEndian(entry), PlayerShopListParser.ReadString(entry[2..])));
            }

            shops = list;
            return true;
        }
    }

    internal static class PlayerShopSoldParser
    {
        /// <summary>Parses 0x3F/08: an item of the own shop was sold to <paramref name="buyerName"/>.</summary>
        public static bool TryParse(ReadOnlySpan<byte> data, out byte inventorySlot, out string buyerName)
        {
            inventorySlot = 0;
            buyerName = string.Empty;
            if (data.Length != 15 || data[0] != 0xC1 || data[1] != 15 || data[2] != 0x3F || data[3] != 0x08)
                return false;

            inventorySlot = data[4];
            buyerName = PlayerShopListParser.ReadString(data.Slice(5, 10));
            return true;
        }
    }

    internal static class PlayerShopBuyResultParser
    {
        public static bool TryParse(ReadOnlySpan<byte> data, bool extended, out PlayerShopBuyResultData? result,
            TargetProtocolVersion version = TargetProtocolVersion.Season6)
        {
            result = null;
            if (data.Length < (extended ? 8 : 21) || data[0] != 0xC1 || data[1] != data.Length || data[2] != 0x3F || data[3] != 0x06)
                return false;
            ushort seller = extended ? BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) : BinaryPrimitives.ReadUInt16BigEndian(data[5..]);
            byte status = data[extended ? 6 : 4];
            if (status != 1)
            {
                result = new PlayerShopBuyResultData(seller, status, 0, Array.Empty<byte>());
                return true;
            }
            byte inventorySlot = data[extended ? 7 : 20];
            if (inventorySlot >= 236) return false;
            if (extended)
            {
                if (!ItemDataParser.TryGetExtendedItemLength(data[8..], out int size) ||
                    (size != data.Length - 8 && (data.Length - 8 != 15 || data[(8 + size)..].IndexOfAnyExcept((byte)0) >= 0)))
                    return false;
                result = new PlayerShopBuyResultData(seller, status, inventorySlot, data.Slice(8, size).ToArray());
            }
            else
            {
                if (data.Length != 21) return false;
                result = new PlayerShopBuyResultData(seller, status, inventorySlot,
                    PlayerShopListParser.ReadFixedItem(data[7..], version));
            }
            return true;
        }
    }

    internal static class PlayerShopListParser
    {
        public static bool TryParse(ReadOnlySpan<byte> data, bool extended, out PlayerShopList? shop,
            TargetProtocolVersion version = TargetProtocolVersion.Season6)
        {
            shop = null;
            if (data.Length < 55 || data[0] != 0xC2 || BinaryPrimitives.ReadUInt16BigEndian(data[1..]) != data.Length ||
                data[3] != 0x3F || (data[4] != 0x05 && data[4] != 0x13) || data[5] == 0)
                return false;

            if (data[54] > 32) return false;
            var items = new List<(byte Slot, byte[] ItemData, uint Price)>(data[54]);
            var slots = new HashSet<byte>();
            int offset = 55;
            for (int i = 0; i < data[54]; i++)
            {
                if (extended)
                {
                    if (data.Length - offset < 14 || BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 4)..]) != 0 ||
                        BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 6)..]) != 0 ||
                        !ItemDataParser.TryGetExtendedItemLength(data[(offset + 9)..], out int size) ||
                        data.Length - offset < 9 + size)
                        return false;
                    if (!slots.Add(data[offset + 8])) return false;
                    items.Add((data[offset + 8], data.Slice(offset + 9, size).ToArray(),
                        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..])));
                    offset += 9 + size;
                }
                else
                {
                    if (data.Length - offset < 20) return false;
                    if (!slots.Add(data[offset])) return false;
                    items.Add((data[offset], ReadFixedItem(data[(offset + 1)..], version),
                        BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 16)..])));
                    offset += 20;
                }
            }
            if (offset != data.Length) return false;

            shop = new PlayerShopList(BinaryPrimitives.ReadUInt16BigEndian(data[6..]),
                ReadString(data.Slice(8, 10)), ReadString(data.Slice(18, 36)), data[4] == 0x13, items);
            return true;
        }

        // The fixed shop messages reserve more space than the active serializer writes.
        // Padding can be nonzero and must never become part of a later move request.
        internal static byte[] ReadFixedItem(ReadOnlySpan<byte> data, TargetProtocolVersion version)
        {
            int length = version switch
            {
                TargetProtocolVersion.Version075 => 3,
                TargetProtocolVersion.Version097 => 4,
                _ => 12
            };
            return ItemDataParser.ReadStoredItem(data[..length], version);
        }

        internal static string ReadString(ReadOnlySpan<byte> data)
        {
            int terminator = data.IndexOf((byte)0);
            return Encoding.UTF8.GetString(terminator < 0 ? data : data[..terminator]);
        }
    }
}
