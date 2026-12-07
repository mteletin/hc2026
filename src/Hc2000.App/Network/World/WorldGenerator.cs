using System.Buffers.Binary;
using Hc2000.Machine.Expansion;

namespace Hc2000.App.Network.World;

/// <summary>
/// Deterministic, pure-integer procedural open-world terrain generator (hc2000-open-world).
/// Given a 32-bit seed, generates consistent 16x16x32 voxel chunks featuring continents and sandy coasts,
/// rolling grasslands and trees, ridged snow-capped mountains, meandering rivers, underground 3D caves
/// (including hillside cave mouths), ore veins, and bedrock. Identical seed always yields byte-identical chunks.
/// </summary>
public static class WorldGenerator
{
    public const int ChunkWidth = ExpansionWorldCard.ChunkWidth;   // 16
    public const int ChunkDepth = ExpansionWorldCard.ChunkDepth;   // 16
    public const int ChunkHeight = ExpansionWorldCard.ChunkHeight; // 32
    public const int ChunkVoxelBytes = ExpansionWorldCard.ChunkVoxelBytes; // 8192
    public const int SeaLevel = 10;

    /// <summary>Generates the raw 8,192-byte voxel array for chunk (<paramref name="cx"/>, <paramref name="cz"/>).</summary>
    public static byte[] GenerateChunkVoxels(uint seed, short cx, short cz)
    {
        var voxels = new byte[ChunkVoxelBytes];
        GenerateChunkVoxels(seed, cx, cz, voxels);
        return voxels;
    }

    public static void GenerateChunkVoxels(uint seed, short cx, short cz, Span<byte> voxels)
    {
        if (voxels.Length < ChunkVoxelBytes)
            throw new ArgumentException($"Expected at least {ChunkVoxelBytes} bytes.", nameof(voxels));
        voxels[..ChunkVoxelBytes].Clear();

        Span<int> heights = stackalloc int[ChunkWidth * ChunkDepth];
        Span<bool> isRiver = stackalloc bool[ChunkWidth * ChunkDepth];
        Span<bool> isCoast = stackalloc bool[ChunkWidth * ChunkDepth];

        var baseWx = cx * ChunkWidth;
        var baseWz = cz * ChunkDepth;

        // Pass 1: elevation, mountains, coasts, and meandering rivers.
        for (var lz = 0; lz < ChunkDepth; lz++)
        {
            var wz = baseWz + lz;
            for (var lx = 0; lx < ChunkWidth; lx++)
            {
                var wx = baseWx + lx;
                var idx = lz * ChunkWidth + lx;

                var (h, river, coast) = SampleSurface(seed, wx, wz);
                heights[idx] = h;
                isRiver[idx] = river;
                isCoast[idx] = coast;

                var colBase = (lz << 9) | (lx << 5);
                voxels[colBase + 0] = ExpansionWorldCard.BlockBedrock;

                for (var y = 1; y <= h; y++)
                {
                    byte mat;
                    if (y == h)
                    {
                        if (h <= SeaLevel + 1 && (coast || river || h <= SeaLevel))
                            mat = ExpansionWorldCard.BlockSand;
                        else if (h >= 24)
                            mat = ExpansionWorldCard.BlockSnow;
                        else if (h >= 20)
                            mat = ExpansionWorldCard.BlockStone;
                        else
                            mat = ExpansionWorldCard.BlockGrass;
                    }
                    else if (y >= h - 2 && h < 20)
                    {
                        mat = (coast || river || h <= SeaLevel)
                            ? ExpansionWorldCard.BlockSand
                            : ExpansionWorldCard.BlockDirt;
                    }
                    else
                    {
                        // Stone with deterministic underground ore veins.
                        var oreHash = Hash3D(wx, y, wz, seed ^ 0x4f524531u);
                        mat = (y is >= 2 and <= 12 && (oreHash & 31) == 0)
                            ? ExpansionWorldCard.BlockOre
                            : ExpansionWorldCard.BlockStone;
                    }
                    voxels[colBase + y] = mat;
                }

                // Fill water up to SeaLevel for oceans, coasts, and rivers.
                if (h < SeaLevel)
                {
                    for (var y = h + 1; y <= SeaLevel; y++)
                        voxels[colBase + y] = ExpansionWorldCard.BlockWater;
                }
            }
        }

        // Pass 2: 3D caves (tunnels + chambers + hillside cave entrances).
        for (var lz = 0; lz < ChunkDepth; lz++)
        {
            var wz = baseWz + lz;
            for (var lx = 0; lx < ChunkWidth; lx++)
            {
                var wx = baseWx + lx;
                var idx = lz * ChunkWidth + lx;
                var h = heights[idx];
                if (h <= SeaLevel + 1 || isRiver[idx]) continue;

                var colBase = (lz << 9) | (lx << 5);
                var maxCaveY = Math.Min(h, 21);
                for (var y = 2; y <= maxCaveY; y++)
                {
                    var cur = voxels[colBase + y];
                    if (cur is ExpansionWorldCard.BlockAir or ExpansionWorldCard.BlockWater or ExpansionWorldCard.BlockBedrock)
                        continue;

                    // Intersecting two 3D noise fields creates winding tubular tunnels and caverns.
                    var n1 = ValueNoise3D(wx, y * 2, wz, 3, seed ^ 0x43415631u) - 128;
                    var n2 = ValueNoise3D(wx + 37, y * 2 + 19, wz - 23, 3, seed ^ 0x43415632u) - 128;
                    var distSq = n1 * n1 + n2 * n2;

                    // Slightly wider caves deep underground; narrow entrances break through hillsides (h >= 15).
                    var threshold = y < h - 2 ? 320 : (h >= 15 && y >= SeaLevel + 2 ? 190 : 0);
                    if (threshold > 0 && distSq < threshold)
                    {
                        voxels[colBase + y] = ExpansionWorldCard.BlockAir;
                    }
                }
            }
        }

        // Pass 3: deterministic trees inside chunk interior (lx, lz in 2..13 so canopies never cross chunk seams).
        for (var lz = 2; lz <= ChunkDepth - 3; lz++)
        {
            var wz = baseWz + lz;
            for (var lx = 2; lx <= ChunkWidth - 3; lx++)
            {
                var wx = baseWx + lx;
                var idx = lz * ChunkWidth + lx;
                var h = heights[idx];
                if (h is < 12 or > 18 || isRiver[idx] || isCoast[idx]) continue;

                var colBase = (lz << 9) | (lx << 5);
                if (voxels[colBase + h] != ExpansionWorldCard.BlockGrass) continue;
                if (h + 6 >= ChunkHeight) continue;

                var forestDensity = ValueNoise2D(wx, wz, 5, seed ^ 0x464f5231u);
                if (forestDensity < 115) continue;

                var treeHash = Hash2D(wx, wz, seed ^ 0x54524545u);
                if ((treeHash & 63) != 7) continue;

                // Trunk (3..4 blocks tall) + 3x3 leafy crown.
                var trunkH = 3 + (int)((treeHash >> 8) & 1);
                for (var ty = 1; ty <= trunkH; ty++)
                    voxels[colBase + h + ty] = ExpansionWorldCard.BlockWood;

                var crownBase = h + trunkH;
                for (var dz = -1; dz <= 1; dz++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var cb = ((lz + dz) << 9) | ((lx + dx) << 5);
                        if (voxels[cb + crownBase] == ExpansionWorldCard.BlockAir)
                            voxels[cb + crownBase] = ExpansionWorldCard.BlockLeaves;
                        if (crownBase + 1 < ChunkHeight && (Math.Abs(dx) + Math.Abs(dz) <= 1 || ((treeHash >> 10) & 1) == 0))
                            voxels[cb + crownBase + 1] = ExpansionWorldCard.BlockLeaves;
                    }
                }
                if (crownBase + 2 < ChunkHeight)
                    voxels[colBase + crownBase + 2] = ExpansionWorldCard.BlockLeaves;
            }
        }
    }

    /// <summary>Builds a complete 16 KiB level-store page from 8,192 bytes of voxel data.</summary>
    public static byte[] BuildChunkPage(short cx, short cz, uint revision, ReadOnlySpan<byte> voxels8192)
    {
        var page = new byte[ExpansionArena.PageBytes];
        BuildChunkPage(cx, cz, revision, voxels8192, page);
        return page;
    }

    public static void BuildChunkPage(short cx, short cz, uint revision, ReadOnlySpan<byte> voxels8192, Span<byte> page16384)
    {
        if (voxels8192.Length < ChunkVoxelBytes)
            throw new ArgumentException("Voxel buffer too small.", nameof(voxels8192));
        if (page16384.Length < ExpansionArena.PageBytes)
            throw new ArgumentException("Page buffer too small.", nameof(page16384));

        page16384[..ExpansionArena.PageBytes].Clear();
        voxels8192[..ChunkVoxelBytes].CopyTo(page16384);

        byte minY = 31;
        byte maxY = 0;
        byte flags = 1; // bit 0 = valid

        // Compute HeightMap, TopBlock, CaveRoof.
        for (var lz = 0; lz < ChunkDepth; lz++)
        {
            for (var lx = 0; lx < ChunkWidth; lx++)
            {
                var colIdx = lz * ChunkWidth + lx;
                var colBase = (lz << 9) | (lx << 5);

                byte highestY = 0;
                byte topMat = ExpansionWorldCard.BlockAir;
                for (var y = ChunkHeight - 1; y >= 0; y--)
                {
                    var b = voxels8192[colBase + y];
                    if (b != ExpansionWorldCard.BlockAir)
                    {
                        highestY = (byte)y;
                        topMat = b;
                        break;
                    }
                }
                if (topMat == ExpansionWorldCard.BlockWater) flags |= 4; // hasWater
                if (highestY < minY) minY = highestY;
                if (highestY > maxY) maxY = highestY;

                byte caveRoof = 0xff;
                for (var y = 1; y < highestY; y++)
                {
                    if (voxels8192[colBase + y] == ExpansionWorldCard.BlockAir)
                    {
                        caveRoof = (byte)y;
                        flags |= 2; // hasCaves
                        break;
                    }
                }

                page16384[ExpansionWorldCard.OffsetHeightMap + colIdx] = highestY;
                page16384[ExpansionWorldCard.OffsetTopBlock + colIdx] = topMat;
                page16384[ExpansionWorldCard.OffsetCaveRoof + colIdx] = caveRoof;
            }
        }

        // Compute directional slope/sunlight shading (0 = brightest sunlit, 7 = deepest shadow).
        for (var lz = 0; lz < ChunkDepth; lz++)
        {
            for (var lx = 0; lx < ChunkWidth; lx++)
            {
                var colIdx = lz * ChunkWidth + lx;
                int h = page16384[ExpansionWorldCard.OffsetHeightMap + colIdx];
                int hWest = lx > 0 ? page16384[ExpansionWorldCard.OffsetHeightMap + colIdx - 1] : h;
                int hNorth = lz > 0 ? page16384[ExpansionWorldCard.OffsetHeightMap + colIdx - ChunkWidth] : h;
                int slope = (hWest - h) + (hNorth - h);
                int shade = Math.Clamp(2 + slope, 0, 6);
                if (h >= 24) shade = Math.Max(0, shade - 1); // sunlit alpine snow
                page16384[ExpansionWorldCard.OffsetLightMap + colIdx] = (byte)shade;
            }
        }

        // Chunk header at 0x2400 ("WCH1").
        var hdr = page16384.Slice(ExpansionWorldCard.OffsetChunkHeader, 32);
        hdr[0] = (byte)'W'; hdr[1] = (byte)'C'; hdr[2] = (byte)'H'; hdr[3] = (byte)'1';
        BinaryPrimitives.WriteInt16LittleEndian(hdr[4..6], cx);
        BinaryPrimitives.WriteInt16LittleEndian(hdr[6..8], cz);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[8..12], revision);
        hdr[12] = flags;
        hdr[13] = minY;
        hdr[14] = maxY;
    }

    /// <summary>Computes a deterministic dry, scenic spawn point near (0, 0) in 1/8-block coordinates.</summary>
    public static (short SpawnX8, short SpawnY8, short SpawnZ8) ComputeSpawnPoint(uint seed)
    {
        for (var r = 0; r <= 48; r += 2)
        {
            for (var dz = -r; dz <= r; dz += 2)
            {
                for (var dx = -r; dx <= r; dx += 2)
                {
                    if (Math.Abs(dx) != r && Math.Abs(dz) != r) continue;
                    var (h, river, _) = SampleSurface(seed, dx, dz);
                    if (!river && h is >= 11 and <= 19)
                    {
                        var sx8 = (short)(dx * 8 + 4);
                        var sy8 = (short)((h + 2) * 8 + 4); // eye 2.5 blocks above ground
                        var sz8 = (short)(dz * 8 + 4);
                        return (sx8, sy8, sz8);
                    }
                }
            }
        }
        return (4, (SeaLevel + 4) * 8, 4);
    }

    public static (int Height, bool IsRiver, bool IsCoast) SampleSurface(uint seed, int wx, int wz)
    {
        // Continental base (64-block + 16-block octaves).
        int cont = (ValueNoise2D(wx, wz, 6, seed ^ 0x434f4e54u) * 3 +
                    ValueNoise2D(wx, wz, 4, seed ^ 0x434f4e32u)) >> 2; // 0..255

        // Rolling hills detail (16-block + 8-block octaves).
        int hills = (ValueNoise2D(wx, wz, 4, seed ^ 0x48494c31u) * 2 +
                     ValueNoise2D(wx, wz, 3, seed ^ 0x48494c32u)) / 3; // 0..255

        // Ridged mountain field (32-block + 16-block).
        int mMask = ValueNoise2D(wx, wz, 6, seed ^ 0x4d544e4du);
        int ridgeRaw = Math.Abs(ValueNoise2D(wx, wz, 5, seed ^ 0x4d544e31u) - 128) * 2; // 0..256
        int ridge = 255 - Math.Clamp(ridgeRaw, 0, 255); // sharp peaks near 255
        int ridge2 = 255 - Math.Clamp(Math.Abs(ValueNoise2D(wx, wz, 4, seed ^ 0x4d544e32u) - 128) * 2, 0, 255);
        int mountainBoost = mMask > 120 ? ((mMask - 120) * ((ridge * 2 + ridge2) / 3)) >> 11 : 0; // 0..~16

        // Base height: coasts dip below SeaLevel (10) when cont < 92.
        int height;
        bool coast = false;
        if (cont < 92)
        {
            // Ocean / coastal slope: Y = 5..10
            height = 5 + (cont * 6) / 92;
            coast = cont >= 72;
        }
        else
        {
            // Inland plains & hills: Y = 11..17, plus mountain ridges up to Y = 29.
            int inland = ((cont - 92) * 5) / 163;
            int hillDelta = (hills - 128) / 36;
            height = 11 + inland + hillDelta + mountainBoost;
            coast = cont < 104 && height <= SeaLevel + 1;
        }

        // Domain-warped meandering river channel.
        int warpX = (ValueNoise2D(wx, wz, 4, seed ^ 0x52575031u) - 128) >> 3;
        int warpZ = (ValueNoise2D(wx, wz, 4, seed ^ 0x52575032u) - 128) >> 3;
        int riverField = ValueNoise2D(wx + warpX, wz + warpZ, 6, seed ^ 0x52495652u);
        int riverDist = Math.Abs(riverField - 128);
        bool river = false;
        if (cont >= 86 && height <= 22 && riverDist < 10)
        {
            river = true;
            if (riverDist < 6)
                height = Math.Min(height, SeaLevel - 2); // deep water channel (Y = 8)
            else
                height = Math.Min(height, SeaLevel - 1); // shallow bank (Y = 9)
        }
        else if (cont >= 86 && height <= 22 && riverDist < 14)
        {
            // Smooth valley banks sloping down to the river.
            int bankMax = SeaLevel + (riverDist - 9);
            if (height > bankMax) height = (height + bankMax) >> 1;
        }

        return (Math.Clamp(height, 2, ChunkHeight - 3), river, coast);
    }

    private static int ValueNoise2D(int x, int z, int cellShift, uint seed)
    {
        var gx = x >> cellShift;
        var gz = z >> cellShift;
        var mask = (1 << cellShift) - 1;
        var fx = ((x & mask) << 8) >> cellShift;
        var fz = ((z & mask) << 8) >> cellShift;
        // Smoothstep: t*t*(3 - 2*t) in 0..256 fixed point
        var sx = (fx * fx * (768 - 2 * fx)) >> 16;
        var sz = (fz * fz * (768 - 2 * fz)) >> 16;

        int v00 = (int)(Hash2D(gx, gz, seed) & 0xff);
        int v10 = (int)(Hash2D(gx + 1, gz, seed) & 0xff);
        int v01 = (int)(Hash2D(gx, gz + 1, seed) & 0xff);
        int v11 = (int)(Hash2D(gx + 1, gz + 1, seed) & 0xff);

        int top = v00 + (((v10 - v00) * sx) >> 8);
        int bot = v01 + (((v11 - v01) * sx) >> 8);
        return top + (((bot - top) * sz) >> 8);
    }

    private static int ValueNoise3D(int x, int y, int z, int cellShift, uint seed)
    {
        var gx = x >> cellShift;
        var gy = y >> cellShift;
        var gz = z >> cellShift;
        var mask = (1 << cellShift) - 1;
        var fx = ((x & mask) << 8) >> cellShift;
        var fy = ((y & mask) << 8) >> cellShift;
        var fz = ((z & mask) << 8) >> cellShift;
        var sx = (fx * fx * (768 - 2 * fx)) >> 16;
        var sy = (fy * fy * (768 - 2 * fy)) >> 16;
        var sz = (fz * fz * (768 - 2 * fz)) >> 16;

        int c000 = (int)(Hash3D(gx, gy, gz, seed) & 0xff);
        int c100 = (int)(Hash3D(gx + 1, gy, gz, seed) & 0xff);
        int c010 = (int)(Hash3D(gx, gy + 1, gz, seed) & 0xff);
        int c110 = (int)(Hash3D(gx + 1, gy + 1, gz, seed) & 0xff);
        int c001 = (int)(Hash3D(gx, gy, gz + 1, seed) & 0xff);
        int c101 = (int)(Hash3D(gx + 1, gy, gz + 1, seed) & 0xff);
        int c011 = (int)(Hash3D(gx, gy + 1, gz + 1, seed) & 0xff);
        int c111 = (int)(Hash3D(gx + 1, gy + 1, gz + 1, seed) & 0xff);

        int x00 = c000 + (((c100 - c000) * sx) >> 8);
        int x10 = c010 + (((c110 - c010) * sx) >> 8);
        int x01 = c001 + (((c101 - c001) * sx) >> 8);
        int x11 = c011 + (((c111 - c011) * sx) >> 8);

        int y0 = x00 + (((x10 - x00) * sy) >> 8);
        int y1 = x01 + (((x11 - x01) * sy) >> 8);
        return y0 + (((y1 - y0) * sz) >> 8);
    }

    private static uint Hash2D(int x, int z, uint seed)
    {
        uint h = seed ^ (unchecked((uint)x) * 374761393u) ^ (unchecked((uint)z) * 668265263u);
        h = (h ^ (h >> 13)) * 1274126177u;
        return h ^ (h >> 16);
    }

    private static uint Hash3D(int x, int y, int z, uint seed)
    {
        uint h = seed ^ (unchecked((uint)x) * 374761393u) ^ (unchecked((uint)y) * 2246822519u) ^ (unchecked((uint)z) * 668265263u);
        h = (h ^ (h >> 13)) * 1274126177u;
        return h ^ (h >> 16);
    }
}
