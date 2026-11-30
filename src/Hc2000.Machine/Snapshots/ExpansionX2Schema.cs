using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hc2000.Machine.Expansion;

namespace Hc2000.Machine.Snapshots;

/// <summary>Bounded X2 metadata; MODE 0's two card planes remain part of the existing RAM asset. What does not fit the
/// bounded metadata goes to the card's own buffer asset, <see cref="AssetId"/> (hc2000-x2-snapshot-modes): the
/// console's cells (characters, attributes, flags, a byte each per cell) and, in MODE 1 and 2, the displayed picture
/// and the back and front planes, which are the card's memory, not the arena's. The metadata keeps the console's cell
/// count; MODE 0's displayed picture stays in the metadata, chunked as before, so its form is what it was.</summary>
internal static class ExpansionX2Schema
{
    internal const string ComponentId = "expansion-x2";
    internal const string AssetId = "x2-state";
    private const int MetadataBytes = 256 * 1024;
    private const int PixelChunkChars = 2048;
    private const int PixelChars = 4 * ((ExpansionX2Surface.Width * ExpansionX2Surface.Height + 2) / 3);

    internal static JsonElement Encode(X2CardMetadata state) => Capture(state).Element;

    /// <summary>The metadata and the buffer asset's bytes (null when it needs none: a state from before the console was
    /// kept, in MODE 0).</summary>
    internal static (JsonElement Element, byte[]? Blob) Capture(X2CardMetadata state)
    {
        var node = JsonSerializer.SerializeToNode(state, ExpansionX0Schema.Options)!;
        var engine = node["Engine"]!;
        var display = engine["Display"]!;
        var blob = new List<byte>();
        if (state.Engine.Console is { } console)
        {
            var consoleNode = engine["Console"]!.AsObject();
            consoleNode.Remove("Characters");
            consoleNode.Remove("Attributes");
            consoleNode.Remove("Flags");
            consoleNode["Cells"] = console.Characters.Length;
            blob.AddRange(console.Characters);
            blob.AddRange(console.Attributes);
            blob.AddRange(console.Flags);
            // The main screen the alternate one keeps (hc2000-x2-console-terminal): its cells after the console's.
            if (console.Saved is { } main)
            {
                if (main.Characters.Length != console.Characters.Length) throw new ArgumentException("Invalid expansion X2 state.");
                var mainNode = consoleNode["Saved"]!.AsObject();
                mainNode.Remove("Characters");
                mainNode.Remove("Attributes");
                mainNode.Remove("Flags");
                blob.AddRange(main.Characters);
                blob.AddRange(main.Attributes);
                blob.AddRange(main.Flags);
            }
        }
        if (state.Engine.Display.Mode != 0)
        {
            if (state.Engine.ModeBack is not { } back || state.Engine.ModeFront is not { } front)
                throw new ArgumentException("Invalid expansion X2 state.");
            blob.AddRange(state.Engine.Display.Pixels);
            blob.AddRange(back);
            blob.AddRange(front);
            display["Pixels"] = new JsonArray();
            engine.AsObject().Remove("ModeBack");
            engine.AsObject().Remove("ModeFront");
        }
        else
        {
            var pixels = display["Pixels"]!.GetValue<string>();
            var chunks = new JsonArray();
            for (var offset = 0; offset < pixels.Length; offset += PixelChunkChars)
                chunks.Add(pixels.Substring(offset, Math.Min(PixelChunkChars, pixels.Length - offset)));
            display["Pixels"] = chunks;
        }
        var element = JsonSerializer.SerializeToElement(node);
        if (Encoding.UTF8.GetByteCount(element.GetRawText()) > MetadataBytes)
            throw new HcsException(HcsError.LimitExceeded, "expansion-x2 metadata");
        return (element, blob.Count == 0 ? null : blob.ToArray());
    }

    /// <summary>Reads the metadata with its buffer asset's bytes (null when the snapshot has none).</summary>
    internal static X2CardMetadata Read(JsonElement element, byte[]? blob = null)
    {
        try
        {
            var decoded = Decode(element, blob, shapeOnly: false)!;
            var state = decoded.Deserialize<X2CardMetadata>(ExpansionX0Schema.Options) ?? throw Invalid();
            var (again, againBlob) = Capture(state);
            if (!JsonElement.DeepEquals(element, again) || !(blob ?? []).AsSpan().SequenceEqual(againBlob ?? [])) throw Invalid();
            ValidateShape(state);
            return state;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or
            KeyNotFoundException or NullReferenceException or OverflowException or FormatException)
        {
            throw new HcsException(HcsError.StateInconsistent, "expansion-x2 metadata: " + error.GetType().Name);
        }
    }

    /// <summary>The checks the manifest alone admits, before the assets are read (the schema's pass).</summary>
    internal static void CheckShape(JsonElement element)
    {
        try { _ = Decode(element, null, shapeOnly: true); }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or
            KeyNotFoundException or NullReferenceException or OverflowException or FormatException)
        {
            throw new HcsException(HcsError.StateInconsistent, "expansion-x2 metadata: " + error.GetType().Name);
        }
    }

    // The metadata with what the buffer asset holds put back in it; with shapeOnly, only the manifest's own checks.
    private static JsonNode? Decode(JsonElement element, byte[]? blob, bool shapeOnly)
    {
        if (Encoding.UTF8.GetByteCount(element.GetRawText()) > MetadataBytes) throw Invalid();
        var engine = element.GetProperty("Engine");
        var mode = engine.GetProperty("Display").GetProperty("Mode").GetInt32();
        if (mode is < 0 or > 2) throw Invalid();
        var chunks = engine.GetProperty("Display").GetProperty("Pixels");
        if (chunks.ValueKind != JsonValueKind.Array) throw Invalid();
        var pixels = new StringBuilder(PixelChars);
        if (mode == 0)
        {
            if (chunks.GetArrayLength() != (PixelChars + PixelChunkChars - 1) / PixelChunkChars) throw Invalid();
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (chunk.ValueKind != JsonValueKind.String || chunk.GetString() is not { } value ||
                    value.Length != Math.Min(PixelChunkChars, PixelChars - pixels.Length)) throw Invalid();
                pixels.Append(value);
            }
        }
        else if (chunks.GetArrayLength() != 0) throw Invalid();
        if (engine.TryGetProperty("ModeBack", out _) || engine.TryGetProperty("ModeFront", out _)) throw Invalid();
        var cells = 0;
        var mainCells = 0;
        if (engine.TryGetProperty("Console", out var console) && console.ValueKind != JsonValueKind.Null)
        {
            cells = console.GetProperty("Cells").GetInt32();
            if (cells is <= 0 or > 320 * 128) throw Invalid();
            if (console.TryGetProperty("Saved", out var main) && main.ValueKind != JsonValueKind.Null)
            {
                if (main.TryGetProperty("Characters", out _) || main.TryGetProperty("Attributes", out _) || main.TryGetProperty("Flags", out _))
                    throw Invalid();
                mainCells = cells;
            }
        }
        var planes = mode == 0 ? 0 : ExpansionX2Surface.PlaneBytes(mode);
        var expected = 3L * cells + 3L * mainCells + 3L * planes;
        CheckBytes(element.GetProperty("Port").GetProperty("Staging"), 32);
        if (element.GetProperty("Port").TryGetProperty("QueryReceipt", out var receiptProp) && receiptProp.ValueKind != JsonValueKind.Null)
            CheckBytes(receiptProp, 20);
        if (engine.GetProperty("BackPalette").GetArrayLength() != ExpansionX2Surface.PaletteSize ||
            engine.GetProperty("Display").GetProperty("Palette").GetArrayLength() != ExpansionX2Surface.PaletteSize)
            throw Invalid();
        if (shapeOnly) return null;
        if ((blob?.Length ?? 0) != expected) throw Invalid();
        var decoded = JsonNode.Parse(element.GetRawText())!;
        var engineNode = decoded["Engine"]!.AsObject();
        var at = 0;
        string Take(int count)
        {
            var text = Convert.ToBase64String(blob!, at, count);
            at += count;
            return text;
        }
        if (cells > 0)
        {
            var consoleNode = engineNode["Console"]!.AsObject();
            consoleNode.Remove("Cells");
            consoleNode["Characters"] = Take(cells);
            consoleNode["Attributes"] = Take(cells);
            consoleNode["Flags"] = Take(cells);
            if (mainCells > 0)
            {
                var mainNode = consoleNode["Saved"]!.AsObject();
                mainNode["Characters"] = Take(mainCells);
                mainNode["Attributes"] = Take(mainCells);
                mainNode["Flags"] = Take(mainCells);
            }
        }
        if (mode == 0) engineNode["Display"]!["Pixels"] = pixels.ToString();
        else
        {
            engineNode["Display"]!["Pixels"] = Take(planes);
            engineNode["ModeBack"] = Take(planes);
            engineNode["ModeFront"] = Take(planes);
        }
        return decoded;
    }

    internal static JsonElement ValidateCaptured(X2CardMetadata state)
    {
        ValidateShape(state);
        return Encode(state);
    }

    private static void ValidateShape(X2CardMetadata state)
    {
        if (state.Version != 1 || state.CardId is 0 or > 255 || state.DeviceId < 0 ||
            state.BackFirst > 65536 - 5 || state.FrontFirst > 65536 - 5 ||
            state.BackFirst < state.FrontFirst + 5 && state.FrontFirst < state.BackFirst + 5 ||
            state.Engine is null || state.Engine.Version != 1 || !Enum.IsDefined(state.Engine.State) ||
            state.Engine.BackPalette is not { Length: ExpansionX2Surface.PaletteSize } ||
            state.Engine.BackPalette.Any(colour => (colour >> 24) != 0xff) ||
            !ExpansionX2Surface.ValidState(state.Engine.Display)) throw Invalid();
        ExpansionX2Port.ValidateState(state.Port, state.Engine.State);
    }

    private static void CheckBytes(JsonElement value, int maximum)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > 4 * ((maximum + 2) / 3))
            throw Invalid();
    }

    private static ArgumentException Invalid() => new("Invalid expansion X2 state.");
}
