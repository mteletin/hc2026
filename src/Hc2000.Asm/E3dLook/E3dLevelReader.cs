using System.Buffers.Binary;

namespace Hc2000.Asm.E3dLook;

/// <summary>
/// A W3D v2 level read back (hc2000-3d-engine, step 3): what the file holds, in the map's axes again, as the reference
/// renderers take it. Its tests draw the level from the file's bytes alone, the way the units will (their store image)
/// and the main will (its main part), so the format is proven to carry everything.
/// </summary>
public static class E3dLevelReader
{
    public sealed record Header(int MainBytes, int StorePages, int Cells, int StartCell, int StartYaw, V3 Start, int Brushes,
        int CellTable, int BrushTable, int PlaneTable, int Palette);

    public static Header ReadHeader(byte[] image)
    {
        if (image.Length < E3dLevel.MainHeaderBytes || image[0] != 'W' || image[1] != '3' || image[2] != 'D' || image[3] != E3dLevel.Version)
            throw new InvalidDataException("Not a W3D v2 level.");
        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(at));
        short S16(int at) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(at));
        return new Header(U16(4), U16(6), U16(8), image[10], image[11], Quake(new V3(S16(12), S16(14), S16(16))), U16(18),
            U16(20), U16(22), U16(24), U16(26));
    }

    /// <summary>The engine's axes (y up) back to the map's (z up).</summary>
    private static V3 Quake(V3 g) => new(g.X, g.Z, g.Y);

    /// <summary>The level as the reference renderers take it: the faces, the cells and portals, the textures and palette.
    /// Lights and brushes are not in the file's store image (the light is baked); the brushes come from the main part.</summary>
    public static (LookWorld World, LookCells Cells) Read(byte[] image)
    {
        var h = ReadHeader(image);
        var main = image.AsSpan(0, h.MainBytes);
        var storeAt = h.MainBytes;
        int SU16(int page, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(storeAt + page * E3dLevel.PageBytes + offset));
        byte SU8(int page, int offset) => image[storeAt + page * E3dLevel.PageBytes + offset];
        short SS16(int page, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(storeAt + page * E3dLevel.PageBytes + offset));
        var store = image.AsMemory(storeAt, h.StorePages * E3dLevel.PageBytes);

        if (SU8(0, 0) != 'L' || SU8(0, 1) != '2') throw new InvalidDataException("The store image has no directory.");
        int cellCount = SU16(0, 2), colormapPage = SU8(0, 4), firstTexture = SU8(0, 5), textureCount = SU8(0, 6), table = SU16(0, 8);

        var textures = new List<byte[]>();
        for (var t = 0; t < textureCount; t++)
        {
            var texture = new byte[E3dLevel.TextureSize * E3dLevel.TextureSize];
            for (var v = 0; v < E3dLevel.TextureSize; v++)
                store.Span.Slice((firstTexture + t) * E3dLevel.PageBytes + v * E3dLevel.TextureRow, E3dLevel.TextureSize).CopyTo(texture.AsSpan(v * E3dLevel.TextureSize));
            textures.Add(texture);
        }
        // the things' pictures (directory bytes 20-23: how many, their table's page and offset): runs back to texels
        var pictures = new List<LookPicture>();
        int pictureCount = SU8(0, 20), pictureTablePage = SU8(0, 21), pictureTableAt = SU16(0, 22);
        for (var i = 0; i < pictureCount; i++)
        {
            int page = SU8(pictureTablePage, pictureTableAt + 4 * i), offset = SU16(pictureTablePage, pictureTableAt + 4 * i + 1);
            int w = SU8(page, offset), ht = SU8(page, offset + 1);
            var texels = Enumerable.Repeat(-1, w * ht).ToArray();
            for (var v = 0; v < ht; v++)
            {
                var row = offset + SU16(page, offset + 2 + 2 * v);
                for (var r = 0; r < SU8(page, row); r++)
                    for (int u = SU8(page, row + 1 + 3 * r); u < SU8(page, row + 2 + 3 * r); u++) texels[v * w + u] = SU8(page, row + 3 + 3 * r);
            }
            pictures.Add(new LookPicture($"picture {i}", w, ht, texels));
        }

        var palette = new uint[256];
        for (var i = 0; i < 256; i++)
            palette[i] = 0xFF000000u | (uint)main[h.Palette + 3 * i] << 16 | (uint)main[h.Palette + 3 * i + 1] << 8 | main[h.Palette + 3 * i + 2];

        var planes = new List<HalfSpace>();
        for (var at = h.PlaneTable; at + 8 <= h.Palette; at += 8)
            planes.Add(Plane(BinaryPrimitives.ReadInt16LittleEndian(main[at..]), BinaryPrimitives.ReadInt16LittleEndian(main[(at + 2)..]),
                BinaryPrimitives.ReadInt16LittleEndian(main[(at + 4)..]), BinaryPrimitives.ReadInt16LittleEndian(main[(at + 6)..])));

        var faces = new List<LookFace>();
        var cells = new List<LookCell>();
        for (var c = 0; c < cellCount; c++)
        {
            int page = SU8(0, table + 4 * c), offset = SU16(0, table + 4 * c + 1);
            int first = BinaryPrimitives.ReadUInt16LittleEndian(main[(h.CellTable + 4 * c)..]), count = main[h.CellTable + 4 * c + 2];
            var cell = new LookCell { Planes = planes.GetRange(first, count) };
            int corners = SU8(page, offset), faceCount = SU8(page, offset + 1), portalCount = SU8(page, offset + 2), nodes = SU8(page, offset + 3);
            var points = new List<V3>();
            var at = offset + 4;
            for (var i = 0; i < corners; i++, at += 6)
                points.Add(Quake(new V3(SS16(page, at), SS16(page, at + 2), SS16(page, at + 4))));
            at += 2 * corners;                                    // their numbers in the level
            cell.Corners.AddRange(points);
            LookFace ReadFace()
            {
                int flags = SU8(page, at), n = SU8(page, at + 1);
                var plane = Plane(SS16(page, at + 2), SS16(page, at + 4), SS16(page, at + 6), SS16(page, at + 8));
                int texture = SU8(page, at + 10);
                var (axisU, offU) = Axis(SS16(page, at + 12), SS16(page, at + 14), SS16(page, at + 16), SS16(page, at + 18));
                var (axisV, offV) = Axis(SS16(page, at + 20), SS16(page, at + 22), SS16(page, at + 24), SS16(page, at + 26));
                int lightPage = SU8(page, at + 28), lightOffset = SU16(page, at + 29), w = SU8(page, at + 31), hh = SU8(page, at + 32);
                int u0 = SS16(page, at + 34), v0 = SS16(page, at + 36);
                var polygon = Enumerable.Range(0, n).Select(i => points[SU8(page, at + E3dLevel.FaceHeaderBytes + i)]).ToList();
                at += E3dLevel.FaceHeaderBytes + n;
                return new LookFace
                {
                    Points = polygon, Normal = plane.Normal, Dist = plane.Dist, Texture = texture, AxisU = axisU, AxisV = axisV,
                    OffsetU = offU, OffsetV = offV, Sky = (flags & 1) != 0, LightU0 = u0, LightV0 = v0, LightW = w, LightH = hh,
                    Light = (flags & 1) != 0 ? [] : store.Slice(lightPage * E3dLevel.PageBytes + lightOffset, w * hh).ToArray(),
                };
            }
            for (var f = 0; f < faceCount; f++)
            {
                cell.Faces.Add(faces.Count);
                faces.Add(ReadFace());
            }
            for (var p = 0; p < portalCount; p++)
            {
                int to = SU8(page, at), n = SU8(page, at + 1);
                var plane = Plane(SS16(page, at + 2), SS16(page, at + 4), SS16(page, at + 6), SS16(page, at + 8));
                var polygon = Enumerable.Range(0, n).Select(i => points[SU8(page, at + E3dLevel.PortalHeaderBytes + i)]).ToList();
                at += E3dLevel.PortalHeaderBytes + n;
                cell.Portals.Add(new LookPortal(to, polygon, plane.Normal, plane.Dist));
            }
            var detailCount = 0;
            for (var d = 0; d < nodes; d++, at += 12)
            {
                var plane = Plane(SS16(page, at), SS16(page, at + 2), SS16(page, at + 4), SS16(page, at + 6));
                int front = SU8(page, at + 8), back = SU8(page, at + 9), from = SU8(page, at + 10), many = SU8(page, at + 11);
                cell.Detail.Add(new DetailNode(plane, from, many, front == 0xFF ? -1 : front, back == 0xFF ? -1 : back));
                detailCount = Math.Max(detailCount, from + many);
            }
            for (var f = 0; f < detailCount; f++)
            {
                cell.DetailFaces.Add(faces.Count);
                faces.Add(ReadFace());
            }
            cells.Add(cell);
        }
        var world = new LookWorld
        {
            Pictures = pictures, Faces = faces, TextureNames = [.. Enumerable.Range(0, textureCount).Select(i => $"t{i}")], Textures = textures, Palette = palette,
            Lights = [], Brushes = [], Start = h.Start,
        };
        _ = colormapPage;
        return (world, new LookCells { Cells = cells, Faces = faces, StartCell = h.StartCell, Leaves = cellCount, World = world });
    }

    private static HalfSpace Plane(short x, short y, short z, short d) =>
        new(Quake(new V3(x, y, z) * (1.0 / E3dLevel.NormalOne)), d);

    private static (V3 Axis, double Offset) Axis(short x, short y, short z, short offset) =>
        (Quake(new V3(x, y, z) * (1.0 / E3dLevel.AxisOne)), offset);
}
