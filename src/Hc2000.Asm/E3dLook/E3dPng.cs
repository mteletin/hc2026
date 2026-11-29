using System.Buffers.Binary;
using System.IO.Compression;

namespace Hc2000.Asm.E3dLook;

/// <summary>PNG files for the 3D engine's look work: read 8-bit greyscale, RGB, RGBA or palette images (not interlaced)
/// into 0xAARRGGBB pixels, write RGB images.</summary>
public static class E3dPng
{
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static (int Width, int Height, uint[] Pixels) Read(byte[] file)
    {
        if (file.Length < 8 || !file.AsSpan(0, 8).SequenceEqual(Signature)) throw new InvalidDataException("Not a PNG file.");
        int width = 0, height = 0, depth = 0, colour = 0;
        byte[]? palette = null;
        var data = new MemoryStream();
        for (var at = 8; at + 8 <= file.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            var type = System.Text.Encoding.ASCII.GetString(file, at + 4, 4);
            var body = file.AsSpan(at + 8, length);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    depth = body[8]; colour = body[9];
                    if (depth != 8 || body[12] != 0) throw new InvalidDataException("Only 8-bit, not interlaced PNGs.");
                    break;
                case "PLTE": palette = body.ToArray(); break;
                case "IDAT": data.Write(body); break;
                case "IEND": at = file.Length; continue;
            }
            at += 12 + length;
        }
        var channels = colour switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException($"PNG colour type {colour}.") };
        data.Position = 0;
        using var z = new ZLibStream(data, CompressionMode.Decompress);
        var raw = new MemoryStream();
        z.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = width * channels;
        var previous = new byte[stride];
        var row = new byte[stride];
        var pixels = new uint[width * height];
        for (var y = 0; y < height; y++)
        {
            var filter = bytes[y * (stride + 1)];
            Array.Copy(bytes, y * (stride + 1) + 1, row, 0, stride);
            for (var i = 0; i < stride; i++)
            {
                int a = i >= channels ? row[i - channels] : 0, b = previous[i], c = i >= channels ? previous[i - channels] : 0;
                row[i] = (byte)(row[i] + filter switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException($"PNG filter {filter}."),
                });
            }
            for (var x = 0; x < width; x++)
            {
                uint r, g, bl, al = 255;
                switch (colour)
                {
                    case 0: r = g = bl = row[x]; break;
                    case 4: r = g = bl = row[x * 2]; al = row[x * 2 + 1]; break;
                    case 2: r = row[x * 3]; g = row[x * 3 + 1]; bl = row[x * 3 + 2]; break;
                    case 6: r = row[x * 4]; g = row[x * 4 + 1]; bl = row[x * 4 + 2]; al = row[x * 4 + 3]; break;
                    default: var p = row[x] * 3; r = palette![p]; g = palette[p + 1]; bl = palette[p + 2]; break;
                }
                pixels[y * width + x] = al << 24 | r << 16 | g << 8 | bl;
            }
            (previous, row) = (row, previous);
        }
        return (width, height, pixels);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>An RGB PNG of 0xRRGGBB pixels (the top byte ignored).</summary>
    public static byte[] Write(int width, int height, ReadOnlySpan<uint> pixels)
    {
        var raw = new byte[height * (width * 3 + 1)];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var p = pixels[y * width + x];
                var at = y * (width * 3 + 1) + 1 + x * 3;
                raw[at] = (byte)(p >> 16); raw[at + 1] = (byte)(p >> 8); raw[at + 2] = (byte)p;
            }
        var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
        var file = new MemoryStream();
        file.Write(Signature);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; header[9] = 2;
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", packed.ToArray());
        Chunk(file, "IEND", []);
        return file.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] body)
    {
        var head = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(head, body.Length);
        System.Text.Encoding.ASCII.GetBytes(type, head.AsSpan(4));
        s.Write(head);
        s.Write(body);
        var crc = 0xFFFFFFFFu;
        foreach (var b in head.AsSpan(4)) crc = Crc[(crc ^ b) & 0xFF] ^ crc >> 8;
        foreach (var b in body) crc = Crc[(crc ^ b) & 0xFF] ^ crc >> 8;
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, ~crc);
        s.Write(tail);
    }

    private static readonly uint[] Crc = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ c >> 1 : c >> 1;
        return c;
    }).ToArray();
}
