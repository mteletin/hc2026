using System.Text;

namespace Hc2000.App.Network.Agent;

/// <summary>The model's text as the machine's console shows it (hc2000-machine-agent): ASCII (typographic quotes,
/// dashes, ellipses and spaces to their plain forms, anything else to '?'), wrapped at word boundaries to the
/// console's columns, lines ended with CR LF. It streams: words that have not ended yet wait for the next piece, and
/// the column carries over between pieces and between replies.</summary>
public sealed class AgentScreenText(int columns)
{
    private readonly StringBuilder word = new();
    private int column, spaces;
    private bool wrapped;   // the line began because the last one was full, not at a new line of the text

    public int Columns { get; set; } = Math.Max(columns, 8);

    /// <summary>The column the next character goes to.</summary>
    public int Column => column;

    /// <summary>The text that can be shown now, for a piece of the model's reply.</summary>
    public string Add(string piece)
    {
        var shown = new StringBuilder();
        foreach (var ch in Ascii(piece))
        {
            if (ch == '\n') { Flush(shown); spaces = 0; shown.Append("\r\n"); column = 0; wrapped = false; }
            else if (ch == ' ') { Flush(shown); spaces++; }
            else if (ch != '\r') word.Append(ch);
        }
        return shown.ToString();
    }

    /// <summary>What is left of the last word, at the reply's end.</summary>
    public string End()
    {
        var shown = new StringBuilder();
        Flush(shown);
        spaces = 0;
        return shown.ToString();
    }

    /// <summary>A new line unless the console is at the start of one.</summary>
    public string NewLine()
    {
        var shown = End();
        wrapped = false;
        if (column == 0) return shown;
        column = 0;
        return shown + "\r\n";
    }

    /// <summary>A whole line of the card's own (a tool's line) as it is, cut to the columns, on a line of its own.</summary>
    public string Line(string text)
    {
        var line = Ascii(text).Replace("\r", "").Replace("\n", " ");
        if (line.Length > Columns) line = line[..Columns];
        return NewLine() + line + "\r\n";
    }

    // A word goes on the line with the spaces before it when they fit; at the start of a new line the spaces go.
    private void Flush(StringBuilder shown)
    {
        if (word.Length == 0) return;
        var text = word.ToString();
        word.Clear();
        if (column > 0 && column + spaces + text.Length > Columns) { shown.Append("\r\n"); column = 0; wrapped = true; }
        else if (column == 0 && wrapped) { }
        else if (column > 0 || spaces > 0)
        {
            var lead = Math.Min(spaces, Columns - column - 1);
            shown.Append(' ', Math.Max(lead, 0));
            column += Math.Max(lead, 0);
        }
        spaces = 0;
        while (column + text.Length > Columns)
        {
            shown.Append(text, 0, Columns - column).Append("\r\n");
            text = text[(Columns - column)..];
            column = 0;
            wrapped = true;
        }
        shown.Append(text);
        column += text.Length;
        wrapped = false;
        if (column >= Columns) { shown.Append("\r\n"); column = 0; wrapped = true; }
    }

    /// <summary>Typographic characters to ASCII; tabs to a space; other non-ASCII to '?'.</summary>
    public static string Ascii(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var ch in text)
            plain.Append(ch switch
            {
                '‘' or '’' or '‚' or '′' => "'",
                '“' or '”' or '„' or '″' => "\"",
                '‐' or '‑' or '‒' or '–' or '—' or '―' or '−' => "-",
                '…' => "...",
                ' ' or ' ' or ' ' or ' ' or ' ' or '\t' => " ",
                '•' or '·' => "*",
                '→' => "->",
                '×' => "x",
                _ when ch is '\n' or '\r' || ch >= ' ' && ch < '\u007F' => ch.ToString(),
                _ => "?",
            });
        return plain.ToString();
    }
}
