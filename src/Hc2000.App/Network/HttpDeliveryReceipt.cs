using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hc2000.App.Network;

/// <summary>
/// Parses one complete HTTP/1 response as delivered on the wire. Finish must be called at the
/// response boundary: a framed body alone is not evidence that no extra bytes were delivered.
/// This is a receipt, not authentication or a signature verification mechanism.
/// </summary>
internal sealed class HttpDeliveryReceipt : IDisposable
{
    private enum State { Headers, Fixed, ChunkLine, ChunkData, ChunkEnd, Trailers, End, Failed }
    private const int MaxMetadata = 32768;
    private static readonly Regex Field = new(@"^[!#$%&'*+.^_`|~0-9A-Za-z-]+:[\x20-\x7e\t]*$", RegexOptions.CultureInvariant);
    private static readonly Regex Chunk = new("^[0-9A-Fa-f]+(?:;[!#$%&'*+.^_`|~0-9A-Za-z-]+(?:=(?:[!#$%&'*+.^_`|~0-9A-Za-z-]+|\"(?:[\\x20-\\x21\\x23-\\x5b\\x5d-\\x7e]|\\\\[\\x20-\\x7e])*\"))?)*$", RegexOptions.CultureInvariant);
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private MemoryStream? body;
    private readonly int retainLimit;
    private readonly bool bestEffortRetention;
    private readonly List<byte> line = new();
    private State state;
    private int metadata;
    private bool cr;
    private long remaining;
    private long length;
    private bool hasLength, hasTransfer;
    private bool statusSeen;
    private bool finished;
    private byte[]? digest;

    // null disables retention; a finite limit rejects overflow unless best effort is requested.
    internal HttpDeliveryReceipt(int? retainLimit = null, bool bestEffortRetention = false)
    {
        if (retainLimit < 0) throw new ArgumentOutOfRangeException(nameof(retainLimit));
        this.retainLimit = retainLimit ?? 0;
        this.bestEffortRetention = bestEffortRetention;
        if (retainLimit.HasValue) body = new MemoryStream();
    }

    internal bool IsComplete => finished && state == State.End;
    internal long BodyLength => IsComplete ? length : throw new InvalidOperationException();
    internal byte[] Digest => IsComplete ? (byte[])digest!.Clone() : throw new InvalidOperationException();
    internal byte[]? Body => IsComplete ? body?.ToArray() : throw new InvalidOperationException();

    internal void Append(ReadOnlySpan<byte> data)
    {
        if (finished || state == State.Failed) throw new InvalidOperationException("Receipt is closed.");
        try
        {
            while (!data.IsEmpty)
            {
                if (state == State.End) throw new FormatException("Extra response data.");
                if (state == State.Fixed || state == State.ChunkData)
                {
                    int count = (int)Math.Min(remaining, data.Length);
                    if (length > long.MaxValue - count)
                        throw new FormatException("Body exceeds limit.");
                    if (body != null && length + count > retainLimit)
                    {
                        if (!bestEffortRetention) throw new FormatException("Body exceeds limit.");
                        body.Dispose();
                        body = null;
                    }
                    hash.AppendData(data[..count]);
                    body?.Write(data[..count]);
                    length += count;
                    remaining -= count;
                    data = data[count..];
                    if (remaining == 0) state = state == State.Fixed ? State.End : State.ChunkEnd;
                    continue;
                }
                byte b = data[0];
                data = data[1..];
                if (++metadata > MaxMetadata) throw new FormatException("Metadata exceeds limit.");
                if (cr)
                {
                    if (b != '\n') throw new FormatException("Invalid line ending.");
                    cr = false;
                    string value = Encoding.ASCII.GetString(line.ToArray());
                    line.Clear();
                    ProcessLine(value);
                }
                else if (b == '\r') cr = true;
                else if (b == '\n' || b > 0x7e || (b < 0x20 && b != '\t')) throw new FormatException("Invalid metadata byte.");
                else line.Add(b);
            }
        }
        catch { state = State.Failed; throw; }
    }

    private void ProcessLine(string value)
    {
        if (state == State.ChunkEnd)
        {
            if (value.Length != 0) throw new FormatException("Invalid chunk terminator.");
            state = State.ChunkLine;
            return;
        }
        if (state == State.ChunkLine)
        {
            if (!Chunk.IsMatch(value)) throw new FormatException("Invalid chunk size or extension.");
            string size = value.Split(';')[0];
            if (!long.TryParse(size, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out remaining) || remaining < 0)
                throw new FormatException("Chunk size overflow.");
            state = remaining == 0 ? State.Trailers : State.ChunkData;
            return;
        }
        if (state == State.Trailers)
        {
            if (value.Length == 0) { state = State.End; return; }
            ValidateField(value, out string name, out _);
            // Framing and representation metadata cannot be changed by trailers.
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Trailer", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Forbidden trailer.");
            return;
        }
        if (!statusSeen)
        {
            statusSeen = true;
            if (!Regex.IsMatch(value, @"^HTTP/1\.[01] 2[0-9][0-9](?: [\x20-\x7e\t]*)?$", RegexOptions.CultureInvariant))
                throw new FormatException("Not a successful HTTP/1 response.");
            // 204 and 205 have special no-body semantics and are not suitable for this receipt.
            if (value.Substring(9, 3) is "204" or "205") throw new FormatException("Unsupported status.");
            return;
        }
        if (value.Length == 0)
        {
            if (hasLength == hasTransfer) throw new FormatException("Missing or conflicting framing.");
            state = hasTransfer ? State.ChunkLine : remaining == 0 ? State.End : State.Fixed;
            return;
        }
        ValidateField(value, out string field, out string fieldValue);
        if (field.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
        {
            if (hasLength || fieldValue.Length == 0 || fieldValue.Any(c => c < '0' || c > '9') ||
                !long.TryParse(fieldValue, NumberStyles.None, CultureInfo.InvariantCulture, out remaining))
                throw new FormatException("Invalid content length.");
            hasLength = true;
        }
        else if (field.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
        {
            if (hasTransfer || !fieldValue.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Unsupported transfer coding.");
            hasTransfer = true;
        }
        else if (field.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Unsupported content coding.");
    }

    private static void ValidateField(string value, out string name, out string fieldValue)
    {
        if (!Field.IsMatch(value)) throw new FormatException("Invalid header field.");
        int colon = value.IndexOf(':');
        name = value[..colon];
        fieldValue = value[(colon + 1)..].Trim(' ', '\t');
    }

    internal void Finish()
    {
        if (finished || state != State.End) { state = State.Failed; throw new InvalidOperationException("Incomplete response."); }
        digest = hash.GetHashAndReset();
        finished = true;
    }

    public void Dispose() { hash.Dispose(); body?.Dispose(); }
}
