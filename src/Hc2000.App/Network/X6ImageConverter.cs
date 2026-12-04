using System.Buffers.Binary;
using System.Net.Security;
using System.Text;
using Hc2000.Machine.Expansion;
using SkiaSharp;

namespace Hc2000.App.Network;

/// <summary>Host-side image decoder, scaler and X2 palette quantizer on the X6 card (ops 0x30-0x37).
/// Supports both guest-fed raw bytes (local files) and card-side HTTP/HTTPS fetching through
/// <see cref="OutboundGateway"/>, handing the Z80 ready palette-indexed pixel bytes for X2.</summary>
public sealed class X6ImageConverter : IDisposable
{
    public const byte ImgBegin = 0x30, ImgFeed = 0x31, ImgFinish = 0x32, ImgRead = 0x33,
        ImgUrl = 0x34, ImgFetch = 0x35, ImgStatus = 0x36, ImgRewind = 0x37;

    public const int SlotCount = 8;
    public const int MaxRawBytes = 2 * 1024 * 1024;
    public const int MaxUrlBytes = 512;
    public const int MaxRedirects = 5;
    private const int MaxDimension = 1280;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);

    // Page background colour (StandardPalette[7] = #D7D7D7) used when alpha-compositing transparent images.
    private const byte MatteR = 0xD7, MatteG = 0xD7, MatteB = 0xD7;

    private readonly OutboundGateway gateway;
    private readonly RemoteCertificateValidationCallback? tlsValidation;
    private readonly ImageSlot[] slots = Enumerable.Range(0, SlotCount).Select(_ => new ImageSlot()).ToArray();
    private bool disposed;

    public X6ImageConverter(OutboundGateway gateway, RemoteCertificateValidationCallback? tlsValidation = null)
    {
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        this.tlsValidation = tlsValidation;
    }

    public byte[] Handle(byte op, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
        var slotIdx = payload[0];
        if (slotIdx >= SlotCount) return ExpansionX6NetCard.Reply(op, X6NetResult.Invalid, []);
        var slot = slots[slotIdx];
        var args = payload[1..];

        return op switch
        {
            ImgBegin => HandleBegin(slot, args),
            ImgFeed => HandleFeed(slot, args),
            ImgFinish => HandleFinish(slot, args),
            ImgRead => HandleRead(slot, args),
            ImgUrl => HandleUrl(slot, args),
            ImgFetch => HandleFetch(slot, args),
            ImgStatus => HandleStatus(slot),
            ImgRewind => HandleRewind(slot),
            _ => ExpansionX6NetCard.Reply(op, X6NetResult.Unsupported, [])
        };
    }

    private static byte[] HandleBegin(ImageSlot slot, ReadOnlySpan<byte> args)
    {
        if (args.Length != 5) return ExpansionX6NetCard.Reply(ImgBegin, X6NetResult.Invalid, []);
        var maxW = BinaryPrimitives.ReadUInt16LittleEndian(args[..2]);
        var maxH = BinaryPrimitives.ReadUInt16LittleEndian(args[2..4]);
        var paletteMode = args[4];
        if (maxW is 0 or > MaxDimension || maxH is 0 or > MaxDimension || paletteMode > 1)
            return ExpansionX6NetCard.Reply(ImgBegin, X6NetResult.Invalid, []);

        slot.BeginLocal(maxW, maxH, paletteMode);
        return ExpansionX6NetCard.Reply(ImgBegin, X6NetResult.Ok, []);
    }

    private static byte[] HandleFeed(ImageSlot slot, ReadOnlySpan<byte> args)
    {
        if (args.Length == 0) return ExpansionX6NetCard.Reply(ImgFeed, X6NetResult.Invalid, []);
        return slot.Feed(args)
            ? ExpansionX6NetCard.Reply(ImgFeed, X6NetResult.Ok, [])
            : ExpansionX6NetCard.Reply(ImgFeed, X6NetResult.Invalid, []);
    }

    private static byte[] HandleFinish(ImageSlot slot, ReadOnlySpan<byte> args)
    {
        if (args.Length != 0) return ExpansionX6NetCard.Reply(ImgFinish, X6NetResult.Invalid, []);
        if (!slot.TryTakeLocalInput(out var raw, out var maxW, out var maxH, out var paletteMode))
            return ExpansionX6NetCard.Reply(ImgFinish, X6NetResult.Invalid, []);

        if (TryConvert(raw, maxW, maxH, paletteMode, out var w, out var h, out var pixels, out var error))
        {
            slot.SetReady(w, h, pixels);
            var reply = new byte[9];
            reply[0] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1), (ushort)w);
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(3), (ushort)h);
            BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(5), (uint)pixels.Length);
            return ExpansionX6NetCard.Reply(ImgFinish, X6NetResult.Ok, reply);
        }

        slot.SetFailed(error);
        return ExpansionX6NetCard.Reply(ImgFinish, X6NetResult.Ok, BuildErrorPayload(1, error));
    }

    private static byte[] HandleRead(ImageSlot slot, ReadOnlySpan<byte> args)
    {
        if (args.Length > 1) return ExpansionX6NetCard.Reply(ImgRead, X6NetResult.Invalid, []);
        var wanted = args.Length == 1 ? Math.Min((int)args[0], X6NetRuntime.MaximumData) : X6NetRuntime.MaximumData;
        var chunk = slot.Read(wanted);
        return ExpansionX6NetCard.Reply(ImgRead, X6NetResult.Ok, chunk);
    }

    private static byte[] HandleUrl(ImageSlot slot, ReadOnlySpan<byte> args)
    {
        if (args.Length < 1) return ExpansionX6NetCard.Reply(ImgUrl, X6NetResult.Invalid, []);
        var clear = (args[0] & 1) != 0;
        var text = args[1..];
        return slot.AppendUrl(clear, text)
            ? ExpansionX6NetCard.Reply(ImgUrl, X6NetResult.Ok, [])
            : ExpansionX6NetCard.Reply(ImgUrl, X6NetResult.Invalid, []);
    }

    private byte[] HandleFetch(ImageSlot slot, ReadOnlySpan<byte> args)
    {
        if (args.Length != 5) return ExpansionX6NetCard.Reply(ImgFetch, X6NetResult.Invalid, []);
        var maxW = BinaryPrimitives.ReadUInt16LittleEndian(args[..2]);
        var maxH = BinaryPrimitives.ReadUInt16LittleEndian(args[2..4]);
        var paletteMode = args[4];
        if (maxW is 0 or > MaxDimension || maxH is 0 or > MaxDimension || paletteMode > 1)
            return ExpansionX6NetCard.Reply(ImgFetch, X6NetResult.Invalid, []);

        var url = slot.GetUrl();
        if (!TryParseHttpUrl(url, out var uri))
            return ExpansionX6NetCard.Reply(ImgFetch, X6NetResult.Invalid, []);

        var purpose = uri.Scheme == Uri.UriSchemeHttps ? "tls" : "tcp";
        if (!gateway.Admits(uri.Host, uri.Port, purpose))
            return ExpansionX6NetCard.Reply(ImgFetch, X6NetResult.GatewayOff, []);

        var ct = slot.BeginFetch(maxW, maxH, paletteMode);
        _ = Task.Run(() => FetchAndConvertAsync(slot, uri, maxW, maxH, paletteMode, ct), ct);
        return ExpansionX6NetCard.Reply(ImgFetch, X6NetResult.Ok, []);
    }

    private static byte[] HandleStatus(ImageSlot slot)
    {
        var (state, w, h, total, error) = slot.Observe();
        return state switch
        {
            SlotState.Idle => ExpansionX6NetCard.Reply(ImgStatus, X6NetResult.Ok, [0]),
            SlotState.Busy => ExpansionX6NetCard.Reply(ImgStatus, X6NetResult.Ok, [1]),
            SlotState.Ready => ExpansionX6NetCard.Reply(ImgStatus, X6NetResult.Ok, BuildReadyPayload(2, w, h, total)),
            _ => ExpansionX6NetCard.Reply(ImgStatus, X6NetResult.Ok, BuildErrorPayload(3, error))
        };
    }

    private static byte[] HandleRewind(ImageSlot slot)
    {
        slot.Rewind();
        return ExpansionX6NetCard.Reply(ImgRewind, X6NetResult.Ok, []);
    }

    private static byte[] BuildReadyPayload(byte code, int w, int h, int total)
    {
        var buf = new byte[9];
        buf[0] = code;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(1), (ushort)w);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(3), (ushort)h);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(5), (uint)total);
        return buf;
    }

    private static byte[] BuildErrorPayload(byte code, string message)
    {
        var max = X6NetRuntime.MaximumData - 1;
        var text = message.Length > max ? message[..max] : message;
        var bytes = Encoding.ASCII.GetBytes(text);
        var buf = new byte[1 + bytes.Length];
        buf[0] = code;
        bytes.CopyTo(buf, 1);
        return buf;
    }

    private async Task FetchAndConvertAsync(ImageSlot slot, Uri startUri, int maxW, int maxH, byte paletteMode, CancellationToken ct)
    {
        try
        {
            var current = startUri;
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                ct.ThrowIfCancellationRequested();
                var purpose = current.Scheme == Uri.UriSchemeHttps ? "tls" : "tcp";
                using var conn = await gateway.ConnectAsync(current.Host, current.Port, purpose, FetchTimeout, ct).ConfigureAwait(false);
                if (!conn.Connected)
                {
                    slot.SetFailed(conn.Refusal ?? "connect failed");
                    return;
                }

                IX6Channel channel = current.Scheme == Uri.UriSchemeHttps
                    ? await X6TlsChannel.ConnectAsync(conn.Stream!, current.Host, tlsValidation, ct).ConfigureAwait(false)
                    : new X6StreamChannel(conn.Stream!);

                using (channel)
                {
                    var hostHeader = current.IsDefaultPort ? current.Host : $"{current.Host}:{current.Port}";
                    var req = $"GET {current.PathAndQuery} HTTP/1.1\r\nHost: {hostHeader}\r\nConnection: close\r\nUser-Agent: HC2000-Web/1.0\r\n\r\n";
                    await channel.WriteAsync(Encoding.ASCII.GetBytes(req), ct).ConfigureAwait(false);

                    var (statusCode, location, body) = await ReadHttpResponseAsync(channel, ct).ConfigureAwait(false);
                    if (statusCode is 301 or 302 or 303 or 307 or 308 && !string.IsNullOrWhiteSpace(location))
                    {
                        if (hop == MaxRedirects)
                        {
                            slot.SetFailed("too many redirects");
                            return;
                        }
                        if (!Uri.TryCreate(current, location.Trim(), out var next) ||
                            next.Scheme is not ("http" or "https"))
                        {
                            slot.SetFailed("bad redirect");
                            return;
                        }
                        current = next;
                        continue;
                    }

                    if (statusCode is < 200 or >= 300)
                    {
                        slot.SetFailed($"HTTP {statusCode}");
                        return;
                    }

                    if (TryConvert(body, maxW, maxH, paletteMode, out var w, out var h, out var pixels, out var error))
                        slot.SetReady(w, h, pixels);
                    else
                        slot.SetFailed(error);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            slot.SetFailed("cancelled");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            slot.SetFailed(ex.Message);
        }
    }

    private static async Task<(int StatusCode, string? Location, byte[] Body)> ReadHttpResponseAsync(IX6Channel channel, CancellationToken ct)
    {
        using var all = new MemoryStream();
        var buf = new byte[4096];
        var headerEnd = -1;
        while (true)
        {
            var n = await channel.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) break;
            if (all.Length + n > MaxRawBytes + 16384)
                throw new InvalidDataException("image too large");
            all.Write(buf, 0, n);
            if (headerEnd < 0)
            {
                headerEnd = FindHeaderEnd(all.GetBuffer().AsSpan(0, (int)all.Length));
                if (headerEnd > 16384) throw new InvalidDataException("headers too large");
            }
        }

        var full = all.GetBuffer().AsSpan(0, (int)all.Length);
        if (headerEnd < 0) throw new InvalidDataException("incomplete HTTP response");
        var headerText = Encoding.ASCII.GetString(full[..headerEnd]);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) throw new InvalidDataException("empty status line");
        var parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var statusCode))
            throw new InvalidDataException("bad HTTP status");

        string? location = null;
        var chunked = false;
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var name = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            if (name.Equals("Location", StringComparison.OrdinalIgnoreCase)) location = value;
            else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                     value.Contains("chunked", StringComparison.OrdinalIgnoreCase)) chunked = true;
        }

        var rawBody = full[(headerEnd + 4)..];
        var body = chunked ? DecodeChunked(rawBody) : rawBody.ToArray();
        return (statusCode, location, body);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        return -1;
    }

    private static byte[] DecodeChunked(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        var pos = 0;
        while (pos < data.Length)
        {
            var crlf = -1;
            for (var i = pos; i <= data.Length - 2; i++)
                if (data[i] == '\r' && data[i + 1] == '\n') { crlf = i; break; }
            if (crlf < 0) break;
            var sizeStr = Encoding.ASCII.GetString(data[pos..crlf]).Split(';')[0].Trim();
            if (!int.TryParse(sizeStr, System.Globalization.NumberStyles.HexNumber, null, out var size) || size < 0)
                throw new InvalidDataException("bad chunk size");
            pos = crlf + 2;
            if (size == 0) break;
            if (pos + size > data.Length) size = data.Length - pos;
            if (output.Length + size > MaxRawBytes) throw new InvalidDataException("image too large");
            output.Write(data.Slice(pos, size));
            pos += size;
            if (pos + 2 <= data.Length && data[pos] == '\r' && data[pos + 1] == '\n') pos += 2;
        }
        return output.ToArray();
    }

    private static bool TryParseHttpUrl(string url, out Uri uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) &&
            parsed.Scheme is "http" or "https" &&
            !string.IsNullOrWhiteSpace(parsed.Host))
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    /// <summary>Decodes any image format SkiaSharp supports (PNG, JPEG, GIF, BMP, WebP, etc.), scales preserving
    /// aspect ratio to fit within (maxW, maxH), alpha-composites onto the page background, and Floyd-Steinberg
    /// dithers into the X2 palette (indices 16..255 for 8bpp Mode 0/1, or 0..15 for 4bpp Mode 2).</summary>
    public static bool TryConvert(byte[] rawBytes, int maxW, int maxH, byte paletteMode,
        out int width, out int height, out byte[] pixels, out string error)
    {
        width = height = 0;
        pixels = [];
        error = "";
        if (rawBytes.Length == 0) { error = "empty image"; return false; }

        SKBitmap? decoded;
        try
        {
            using var codec = SKCodec.Create(new MemoryStream(rawBytes, writable: false));
            decoded = codec is null ? null : SKBitmap.Decode(codec);
        }
        catch
        {
            decoded = null;
        }
        using var ownedDecoded = decoded;
        if (ownedDecoded is null || ownedDecoded.Width <= 0 || ownedDecoded.Height <= 0)
        {
            error = "unsupported image format";
            return false;
        }

        // Preserve aspect ratio; scale down to fit within (maxW, maxH) without upscaling tiny images.
        var targetW = ownedDecoded.Width;
        var targetH = ownedDecoded.Height;
        if (targetW > maxW || targetH > maxH)
        {
            var scale = Math.Min((double)maxW / targetW, (double)maxH / targetH);
            targetW = Math.Max(1, (int)Math.Round(targetW * scale));
            targetH = Math.Max(1, (int)Math.Round(targetH * scale));
            if (targetW > maxW) targetW = maxW;
            if (targetH > maxH) targetH = maxH;
        }

        SKBitmap? resized = null;
        var source = ownedDecoded;
        if (targetW != ownedDecoded.Width || targetH != ownedDecoded.Height)
        {
            resized = ownedDecoded.Resize(new SKImageInfo(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Unpremul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (resized is null) { error = "scale failed"; return false; }
            source = resized;
        }

        try
        {
            width = source.Width;
            height = source.Height;
            pixels = QuantizeFloydSteinberg(source, paletteMode);
            return true;
        }
        finally
        {
            resized?.Dispose();
        }
    }

    private static byte[] QuantizeFloydSteinberg(SKBitmap bitmap, byte paletteMode)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var palette = paletteMode == 1 ? X2WebPalette.Standard16 : X2WebPalette.Palette256;
        var startIdx = paletteMode == 1 ? 0 : X2WebPalette.BaseIndex;
        var endIdx = paletteMode == 1 ? 16 : 256;

        // Pre-unpack palette RGB for fast nearest-colour lookup.
        var count = endIdx - startIdx;
        var pr = new int[count];
        var pg = new int[count];
        var pb = new int[count];
        for (var i = 0; i < count; i++)
        {
            var argb = palette[startIdx + i];
            pr[i] = (int)((argb >> 16) & 0xFF);
            pg[i] = (int)((argb >> 8) & 0xFF);
            pb[i] = (int)(argb & 0xFF);
        }

        // Convert to floating-point RGB composited over page background.
        var fr = new float[w * h];
        var fg = new float[w * h];
        var fb = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var c = bitmap.GetPixel(x, y);
                var idx = y * w + x;
                if (c.Alpha == 255)
                {
                    fr[idx] = c.Red;
                    fg[idx] = c.Green;
                    fb[idx] = c.Blue;
                }
                else
                {
                    var a = c.Alpha / 255f;
                    var inv = 1f - a;
                    fr[idx] = c.Red * a + MatteR * inv;
                    fg[idx] = c.Green * a + MatteG * inv;
                    fb[idx] = c.Blue * a + MatteB * inv;
                }
            }
        }

        var result = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var idx = y * w + x;
                var r = Math.Clamp((int)MathF.Round(fr[idx]), 0, 255);
                var g = Math.Clamp((int)MathF.Round(fg[idx]), 0, 255);
                var b = Math.Clamp((int)MathF.Round(fb[idx]), 0, 255);

                var best = 0;
                var bestDist = int.MaxValue;
                for (var i = 0; i < count; i++)
                {
                    var dr = r - pr[i];
                    var dg = g - pg[i];
                    var db = b - pb[i];
                    var dist = dr * dr * 2 + dg * dg * 4 + db * db;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        best = i;
                        if (dist == 0) break;
                    }
                }

                result[idx] = (byte)(startIdx + best);
                var er = r - pr[best];
                var eg = g - pg[best];
                var eb = b - pb[best];

                if (x + 1 < w) AddError(idx + 1, er, eg, eb, 7f / 16f);
                if (y + 1 < h)
                {
                    var nextRow = idx + w;
                    if (x > 0) AddError(nextRow - 1, er, eg, eb, 3f / 16f);
                    AddError(nextRow, er, eg, eb, 5f / 16f);
                    if (x + 1 < w) AddError(nextRow + 1, er, eg, eb, 1f / 16f);
                }
            }
        }
        return result;

        void AddError(int index, float er, float eg, float eb, float weight)
        {
            fr[index] += er * weight;
            fg[index] += eg * weight;
            fb[index] += eb * weight;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var slot in slots) slot.Dispose();
    }

    private enum SlotState : byte { Idle = 0, Busy = 1, Ready = 2, Failed = 3 }

    private sealed class ImageSlot : IDisposable
    {
        private readonly object sync = new();
        private readonly MemoryStream raw = new();
        private readonly StringBuilder url = new();
        private CancellationTokenSource? cts;
        private SlotState state = SlotState.Idle;
        private bool feeding;
        private int maxW, maxH;
        private byte paletteMode;
        private int width, height;
        private byte[] pixels = [];
        private int cursor;
        private string error = "";

        public void BeginLocal(int maxW, int maxH, byte paletteMode)
        {
            lock (sync)
            {
                CancelLocked();
                raw.SetLength(0);
                feeding = true;
                this.maxW = maxW;
                this.maxH = maxH;
                this.paletteMode = paletteMode;
                pixels = [];
                cursor = 0;
                width = height = 0;
                error = "";
                state = SlotState.Idle;
            }
        }

        public bool Feed(ReadOnlySpan<byte> data)
        {
            lock (sync)
            {
                if (!feeding || raw.Length + data.Length > MaxRawBytes) return false;
                raw.Write(data);
                return true;
            }
        }

        public bool TryTakeLocalInput(out byte[] data, out int w, out int h, out byte mode)
        {
            lock (sync)
            {
                if (!feeding) { data = []; w = h = 0; mode = 0; return false; }
                feeding = false;
                data = raw.ToArray();
                raw.SetLength(0);
                w = maxW; h = maxH; mode = paletteMode;
                return true;
            }
        }

        public bool AppendUrl(bool clear, ReadOnlySpan<byte> bytes)
        {
            lock (sync)
            {
                if (clear) url.Clear();
                if (url.Length + bytes.Length > MaxUrlBytes) return false;
                for (var i = 0; i < bytes.Length; i++)
                    if (bytes[i] is < 0x20 or > 0x7E) return false;
                url.Append(Encoding.ASCII.GetString(bytes));
                return true;
            }
        }

        public string GetUrl() { lock (sync) return url.ToString(); }

        public CancellationToken BeginFetch(int maxW, int maxH, byte paletteMode)
        {
            lock (sync)
            {
                CancelLocked();
                feeding = false;
                raw.SetLength(0);
                this.maxW = maxW;
                this.maxH = maxH;
                this.paletteMode = paletteMode;
                pixels = [];
                cursor = 0;
                width = height = 0;
                error = "";
                state = SlotState.Busy;
                cts = new CancellationTokenSource();
                return cts.Token;
            }
        }

        public void SetReady(int w, int h, byte[] data)
        {
            lock (sync)
            {
                width = w;
                height = h;
                pixels = data;
                cursor = 0;
                error = "";
                state = SlotState.Ready;
            }
        }

        public void SetFailed(string reason)
        {
            lock (sync)
            {
                pixels = [];
                cursor = 0;
                width = height = 0;
                error = string.IsNullOrWhiteSpace(reason) ? "image error" : reason;
                state = SlotState.Failed;
            }
        }

        public (SlotState State, int Width, int Height, int Total, string Error) Observe()
        {
            lock (sync) return (state, width, height, pixels.Length, error);
        }

        public byte[] Read(int wanted)
        {
            lock (sync)
            {
                if (state != SlotState.Ready || cursor >= pixels.Length || wanted <= 0) return [];
                var take = Math.Min(wanted, pixels.Length - cursor);
                var slice = pixels.AsSpan(cursor, take).ToArray();
                cursor += take;
                return slice;
            }
        }

        public void Rewind() { lock (sync) cursor = 0; }

        private void CancelLocked()
        {
            if (cts is null) return;
            try { cts.Cancel(); } catch { }
            cts.Dispose();
            cts = null;
        }

        public void Dispose() { lock (sync) CancelLocked(); }
    }
}
