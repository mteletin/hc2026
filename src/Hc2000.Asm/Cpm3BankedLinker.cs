namespace Hc2000.Asm;

/// <summary>Relocates DRI's banked BDOS pair (<c>RESBDOS3.SPR</c> and <c>BNKBDOS3.SPR</c>) the way DRI's GENCPM does
/// (its <c>RelFix</c> routine), onto the banked map of hc2000-cpm3-banked: the resident part in common at
/// <see cref="ResidentBase"/>, the banked part in bank 0 just below the common base at <see cref="BankedBase"/> (System
/// Guide 1.9: the banked part loads "into the area of memory below common base in Bank 0"). The mark bitmap is
/// MSB-first, as in <see cref="Cpm3BdosRelocator"/>: a mark means the byte is the high byte of an address.</summary>
/// <remarks>
/// GENCPM substitutes each marked high byte by what it names:
/// <list type="bullet">
/// <item><c>0xFF</c>: the BIOS jump-vector page;</item>
/// <item><c>0xFE</c>: the SCB page, with the low byte before it raised by <c>9Ch</c> (the SCB starts at offset
/// <c>9Ch</c> of its page). Neither BDOS part carries one: they are the BIOS's SCB references;</item>
/// <item><c>0xFD</c>: the resident part's page: its entry and shared data block (<c>move$out</c>, <c>move$tpa</c>,
/// <c>search$hash</c>, <c>xdmaadd</c>, <c>curdma</c>, ...);</item>
/// <item><c>0xFC</c>: the banked part's page (its BDOS entry at offset 6 and error entry at 7Ch);</item>
/// <item><c>0xFB</c>: the SCB page itself, unadjusted: the resident part's last page, holding its console stubs
/// from offset 68h and the SCB from 9Ch;</item>
/// <item>anything else: a page of the module itself, which gains its load page.</item>
/// </list>
/// </remarks>
public static class Cpm3BankedLinker
{
    /// <summary>Where the resident part sits: the bottom of the 8 KiB common window C000-DFFF.</summary>
    public const int ResidentBase = 0xC000;

    /// <summary>Where the banked part sits: loaded to end just below the common base, <c>0x9200 + 0x2E00 = 0xC000</c>.</summary>
    public const int BankedBase = 0x9200;

    public const int ResidentImage = 0x600;
    public const int BankedImage = 0x2E00;

    /// <summary>The SCB page: the resident part's last page. The SCB itself starts at offset 9Ch of it.</summary>
    public const int ScbPage = (ResidentBase + ResidentImage - 0x100) >> 8;
    public const int ScbBase = (ScbPage << 8) + 0x9C;

    /// <summary>The banked BIOS's jump vectors: at D300 in common, where the C:-boot loader enters the system.</summary>
    public const int BiosVectorPage = 0xD3;
    public const int BiosVectorAddress = BiosVectorPage << 8;

    /// <summary>Marks of the pinned resident part: 155 of its own pages, 2 into the banked part, 41 vectors.</summary>
    public static readonly MarkCounts ResidentMarks = new(Self: 155, Resident: 0, Banked: 2, Scb: 0, Vectors: 41);

    /// <summary>Marks of the pinned banked part: 1894 of its own pages, 51 into the resident block, 216 into the SCB
    /// page, 31 vectors.</summary>
    public static readonly MarkCounts BankedMarks = new(Self: 1894, Resident: 51, Banked: 0, Scb: 216, Vectors: 31);

    /// <summary>The resident image (1,536 bytes) at <see cref="ResidentBase"/>. Refuses anything but the pinned
    /// <c>RESBDOS3.SPR</c>.</summary>
    public static byte[] RelocateResident(ReadOnlySpan<byte> spr, int biosVectorPage = BiosVectorPage) =>
        Relocate(spr, ResidentBase, ResidentImage, ResidentMarks, biosVectorPage, "RESBDOS3.SPR");

    /// <summary>The banked image (11,776 bytes) at <see cref="BankedBase"/>, in bank 0. Refuses anything but the
    /// pinned <c>BNKBDOS3.SPR</c>.</summary>
    public static byte[] RelocateBanked(ReadOnlySpan<byte> spr, int biosVectorPage = BiosVectorPage) =>
        Relocate(spr, BankedBase, BankedImage, BankedMarks, biosVectorPage, "BNKBDOS3.SPR");

    /// <summary>The banked BDOS entry, banked offset 6, which the resident part calls for every disk function.</summary>
    public static int BankedEntry => BankedBase + 6;

    public sealed record MarkCounts(int Self, int Resident, int Banked, int Scb, int Vectors);

    private static byte[] Relocate(ReadOnlySpan<byte> spr, int baseAddress, int imageLength, MarkCounts expected,
        int biosVectorPage, string name)
    {
        if (biosVectorPage is < 0x01 or > 0xFF)
            throw new ArgumentException("The BIOS vector page must be a whole page between 01 and FF.");
        if (spr.Length < 258)
            throw new ArgumentException($"{name} is shorter than its header.");
        var length = spr[1] | (spr[2] << 8);
        if (length != imageLength)
            throw new ArgumentException($"{name} image length is 0x{length:X4}; expected 0x{imageLength:X4}.");
        var bitmapBytes = (length + 7) / 8;
        if (spr.Length < 256 + length + bitmapBytes)
            throw new ArgumentException($"{name} has no mark bitmap for its image.");

        var image = spr.Slice(256, length).ToArray();
        var bitmap = spr.Slice(256 + length, bitmapBytes).ToArray();
        bool Marked(int index) => (bitmap[index >> 3] & (0x80 >> (index & 7))) != 0;

        int self = 0, resident = 0, banked = 0, scb = 0, vectors = 0;
        for (var index = 0; index < length; index++)
        {
            if (!Marked(index)) continue;
            if (index == 0 || Marked(index - 1))
                throw new ArgumentException($"Marked byte at 0x{index:X4} in {name} has no low byte before it.");
            switch (image[index])
            {
                case 0xFF:
                    if (image[index - 1] % 3 != 0)
                        throw new ArgumentException($"Marked 0xFF byte at 0x{index:X4} in {name} is not a BIOS vector word.");
                    image[index] = (byte)biosVectorPage;
                    vectors++;
                    break;
                case 0xFE:
                    throw new ArgumentException($"{name} marks an 0xFE byte at 0x{index:X4}; SCB references belong to the BIOS.");
                case 0xFD:
                    image[index] = ResidentBase >> 8;
                    resident++;
                    break;
                case 0xFC:
                    image[index] = BankedBase >> 8;
                    banked++;
                    break;
                case 0xFB:
                    image[index] = ScbPage;
                    scb++;
                    break;
                default:
                    if (image[index] >= imageLength >> 8)
                        throw new ArgumentException($"{name} marks page 0x{image[index]:X2} at 0x{index:X4}, above its own image.");
                    image[index] = unchecked((byte)(image[index] + (baseAddress >> 8)));
                    self++;
                    break;
            }
        }
        var actual = new MarkCounts(self, resident, banked, scb, vectors);
        if (actual != expected)
            throw new ArgumentException($"{name} has marks {actual}; expected {expected}.");
        return image;
    }
}
