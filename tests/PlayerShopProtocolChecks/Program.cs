using System.Buffers.Binary;
using System.Text;
using Client.Main.Core.Client;
using Client.Main.Networking.PacketHandling;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static byte[] Header(int length, byte count)
{
    var data = new byte[length];
    data[0] = 0xC2;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(1), (ushort)length);
    data[3] = 0x3F; data[4] = 0x05; data[5] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 0x1234);
    Encoding.UTF8.GetBytes("Seller").CopyTo(data, 8);
    Encoding.UTF8.GetBytes("Shop").CopyTo(data, 18);
    data[54] = count;
    return data;
}

var legacy = Header(95, 2);
legacy[55] = 204; legacy[56] = 0x42;
BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(71), 123456);
legacy[75] = 205; legacy[76] = 0x43;
BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(91), 876543);
Check(PlayerShopListParser.TryParse(legacy, false, out var shop), "classic packet rejected");
Check(shop!.OwnerId == 0x1234 && shop.OwnerName == "Seller" && shop.ShopName == "Shop", "owner identity lost");
Check(shop.Items.Count == 2 && shop.Items[0].Slot == 204 && shop.Items[0].Price == 123456 && shop.Items[1].Price == 876543, "classic slots or prices corrupted");
Check(shop.Items[0].ItemData.Length == 12, "fixed Season 6 shop item was shortened");
Check(PlayerShopListParser.TryParse(legacy, false, out var compactShop, TargetProtocolVersion.Version097) &&
      compactShop!.Items[0].ItemData is [2, 0, 0, 0, 0, 0x20] && compactShop.Items[1].Price == 876543,
    "compact items must be decoded without changing the fixed offer stride");
legacy[75] = 204;
Check(!PlayerShopListParser.TryParse(legacy, false, out _), "duplicate slots accepted");
legacy[75] = 205;
Check(!PlayerShopListParser.TryParse(legacy.AsSpan(0, 94), false, out _), "truncated packet accepted");
legacy[4] = 0x13;
Check(PlayerShopListParser.TryParse(legacy, false, out var update) && update!.IsUpdate, "shop update not recognized");
legacy[5] = 0;
Check(!PlayerShopListParser.TryParse(legacy, false, out _), "failed shop response accepted");
var empty = Header(55, 0);
Check(PlayerShopListParser.TryParse(empty, false, out var emptyShop) && emptyShop!.Items.Count == 0, "empty shop rejected");
var extended = Header(69, 1);
BinaryPrimitives.WriteUInt32LittleEndian(extended.AsSpan(55), 98765);
extended[63] = 207; extended[64] = 0x44; // five-byte extended item with no flags
Check(PlayerShopListParser.TryParse(extended, true, out var ext), "extended packet rejected");
Check(ext!.Items[0].Slot == 207 && ext.Items[0].Price == 98765 && ext.Items[0].ItemData.Length == 5, "extended item parsed incorrectly");
extended[59] = 1;
Check(!PlayerShopListParser.TryParse(extended, true, out _), "unsupported item currency accepted as Zen");
BinaryPrimitives.WriteUInt16LittleEndian(extended.AsSpan(59), 0xFFF1);
Check(PlayerShopListParser.TryParse(extended, true, out var coinOffer) &&
      coinOffer!.Items[0].Price == 98765 && coinOffer.Currencies[207] == 0xFFF1,
      "account coin amount must not be presented as Zen");
BinaryPrimitives.WriteUInt16LittleEndian(extended.AsSpan(59), 0xE00D);
extended[61] = 7;
Check(!PlayerShopListParser.TryParse(extended, true, out _), "mixed item and money payment is ambiguous");
BinaryPrimitives.WriteUInt32LittleEndian(extended.AsSpan(55), 0);
Check(PlayerShopListParser.TryParse(extended, true, out var itemOffer) &&
      itemOffer!.Items[0].Price == 7 && itemOffer.Currencies[207] == 0xE00D,
      "item payment must preserve the amount, group and number");
Check(PlayerShopCurrency.TryParseTypes([0xC1, 9, 0x3F, 0x0A, 2, 13, 0xE0, 0xF1, 0xFF], out var currencies) &&
      currencies is [0xE00D, 0xFFF1], "the server determines the offered price types");
Check(!PlayerShopCurrency.TryParseTypes([0xC1, 7, 0x3F, 0x0A, 2, 13, 0xE0], out _),
      "a partial announcement must not enable an unadvertised currency");
var priceRequest = new byte[PlayerShopCurrency.PricePacketLength];
PlayerShopCurrency.WritePrice(priceRequest, 12, 0xE00D, 7);
Check(priceRequest is [0xC3, 13, 0x3F, 9, 0, 0, 0, 0, 13, 0xE0, 7, 0, 12],
      "extended item prices must never debit Zen");
PlayerShopCurrency.WritePrice(priceRequest, 204, 0xFFF2, 65536);
Check(priceRequest is [0xC3, 13, 0x3F, 9, 0, 0, 1, 0, 0xF2, 0xFF, 0, 0, 204],
      "coin amount needs 32 bits and must clear any previous item count");
Check(!PlayerShopCurrency.IsValid(0xE00D, 65536), "item amounts must not wrap at 16 bits");
extended.AsSpan(59, 4).Clear();
extended[68] = 0x80;
Check(!PlayerShopListParser.TryParse(extended, true, out _), "truncated socket item accepted");
var invalidSockets = Header(76, 1);
invalidSockets[63] = 207;
invalidSockets[68] = 0x80;
invalidSockets[69] = 6;
Check(!PlayerShopListParser.TryParse(invalidSockets, true, out _), "six sockets accepted because the total item size still fits in 15 bytes");
var result = new byte[] { 0xC1, 13, 0x3F, 0x06, 0x34, 0x12, 1, 25, 0x44, 0, 0, 0, 0 };
Check(PlayerShopBuyResultParser.TryParse(result, true, out var purchase), "purchase response rejected");
Check(purchase!.SellerId == 0x1234 && purchase.Success && purchase.InventorySlot == 25 && purchase.ItemData.Length == 5, "purchase response misinterpreted");
Check(!PlayerShopBuyResultParser.TryParse(result.AsSpan(0, 12), true, out _), "truncated purchase accepted");
var badSlot = result.ToArray();
badSlot[7] = 0xFF;
Check(!PlayerShopBuyResultParser.TryParse(badSlot, true, out _), "extended purchase accepted a sentinel inventory slot");
byte[] badClassicSlot = [0xC1, 21, 0x3F, 6, 1, 0x12, 0x34, .. new byte[13], 236];
Check(!PlayerShopBuyResultParser.TryParse(badClassicSlot, false, out _), "classic purchase escaped the inventory slot range");
var paddedResult = new byte[23];
result.CopyTo(paddedResult, 0);
paddedResult[1] = (byte)paddedResult.Length;
Check(PlayerShopBuyResultParser.TryParse(paddedResult, true, out var paddedPurchase) && paddedPurchase!.ItemData.SequenceEqual(result.AsSpan(8).ToArray()), "fixed-size server purchase response rejected or item data corrupted");
paddedResult[^1] = 1;
Check(!PlayerShopBuyResultParser.TryParse(paddedResult, true, out _), "nonzero trailing purchase data accepted");
var failure = new byte[] { 0xC1, 8, 0x3F, 0x06, 0x34, 0x12, 7, 0 };
Check(PlayerShopBuyResultParser.TryParse(failure, true, out var rejected) && !rejected!.Success && rejected.Result == 7, "rejection lost");
var titles = new byte[6 + 38 * 2];
titles[0] = 0xC2; BinaryPrimitives.WriteUInt16BigEndian(titles.AsSpan(1), (ushort)titles.Length);
titles[3] = 0x3F; titles[4] = 0x00; titles[5] = 2;
BinaryPrimitives.WriteUInt16BigEndian(titles.AsSpan(6), 0x8123);
Encoding.UTF8.GetBytes("Cheap potions").CopyTo(titles, 8);
BinaryPrimitives.WriteUInt16BigEndian(titles.AsSpan(44), 0x0042);
Encoding.UTF8.GetBytes("Rare").CopyTo(titles, 46);
Check(PlayerShopTitlesParser.TryParse(titles, out var shopTitles) && shopTitles!.Count == 2, "shop titles rejected");
Check(shopTitles![0].PlayerId == 0x8123 && shopTitles[0].Title == "Cheap potions" && shopTitles[1].PlayerId == 0x42 && shopTitles[1].Title == "Rare", "shop titles misparsed");
Check(!PlayerShopTitlesParser.TryParse(titles.AsSpan(0, titles.Length - 1), out _), "truncated shop titles accepted");
titles[5] = 3;
Check(!PlayerShopTitlesParser.TryParse(titles, out _), "shop title count mismatch accepted");
var sold = new byte[15];
sold[0] = 0xC1; sold[1] = 15; sold[2] = 0x3F; sold[3] = 0x08; sold[4] = 210;
Encoding.UTF8.GetBytes("Buyer").CopyTo(sold, 5);
Check(PlayerShopSoldParser.TryParse(sold, out byte soldSlot, out string buyer) && soldSlot == 210 && buyer == "Buyer", "sold notification misparsed");
Check(!PlayerShopSoldParser.TryParse(sold.AsSpan(0, 14), out _, out _), "truncated sold notification accepted");
Console.WriteLine("Player shop packet checks passed.");
