using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Makes player-written text (chat messages, whispers, Steam names) safe to show in TMP rich text.
/// The server escapes all player text with EscapeRichText before it reaches any client.
/// </summary>
// Why: TMP reads rich text tags (<size>, <color>) and \uXXXX escapes, so raw player text could
// fake [System] lines or break the chat for everyone.
public static class ChatSanitizer
{
    // Why: TMP starts a tag at '<'. Inside <noparse> only </noparse> is a tag, so a '<' wrapped
    // like this is always drawn as text.
    private const string EscapedLessThan = "<noparse><</noparse>";

    // Why: TMP turns \uXXXX escapes into characters before it parses tags (003C gives '<').
    // Writing the backslash itself as such an escape (005C) shows a plain backslash.
    private const string EscapedBackslash = "\\u005C";

    /// <summary>
    /// Returns the text with every less-than sign and backslash escaped, and with line breaks and control
    /// characters turned into spaces, so TMP draws it exactly as typed, on one line.
    /// </summary>
    public static string EscapeRichText(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;

        StringBuilder sb = new StringBuilder(raw.Length + 16);
        foreach (char c in raw)
        {
            switch (c)
            {
                case '<':
                    sb.Append(EscapedLessThan);
                    break;
                case '\\':
                    sb.Append(EscapedBackslash);
                    break;
                // Why: line breaks let one message fake extra chat lines. 0x2028 and 0x2029 are the
                // Unicode line and paragraph separators, which TMP also breaks on.
                case (char)0x2028:
                case (char)0x2029:
                    sb.Append(' ');
                    break;
                default:
                    sb.Append(char.IsControl(c) ? ' ' : c);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Returns the plain text of a chat name built by the server: tags removed, escapes undone.
    /// </summary>
    // Why: /mute compares the plain name the player typed with the coloured, escaped name that
    // RPCMessage gets. Removing tags first would also remove an escaped '<'.
    public static string ToPlainText(string richText)
    {
        if (string.IsNullOrEmpty(richText)) return string.Empty;

        // Why: mark the escapes with control characters, which escaped text never contains.
        string marked = richText.Replace(EscapedLessThan, "\u0001").Replace(EscapedBackslash, "\u0002");
        string withoutTags = Regex.Replace(marked, "<.*?>", string.Empty);
        return withoutTags.Replace('\u0001', '<').Replace('\u0002', '\\');
    }
}
