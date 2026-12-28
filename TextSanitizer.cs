using System.Text;

namespace X360Gram;

/// <summary>
/// Strips emoji, variation selectors, ZWJ, and symbols missing from Xbox 360's bundled Inter font
/// so the UI renders clean text instead of tofu boxes.
/// </summary>
static class TextSanitizer
{
    public static string Clean(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return "";

        var sb = new StringBuilder(input.Length);
        bool lastWasSpace = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];

            if (char.IsSurrogate(c)
                || c == '\uFE0E'
                || c == '\uFE0F'
                || c == '\u200D'
                || c == '\u20E3'
                || c == '\u200B'
                || c == '\u200C'
                || c == '\uFFFD'
                || (c >= '\u2600' && c <= '\u27BF')
                || (c >= '\u2B00' && c <= '\u2BFF')
                || (c >= '\u2300' && c <= '\u23FF')
                || (c >= '\u25A0' && c <= '\u25FF')
                || c == '\u203C'
                || c == '\u2049'
                || c == '\u2122'
                || c == '\u2139'
                || c == '\u00A9'
                || c == '\u00AE')
            {
                continue;
            }

            if (c == ' ' || c == '\t')
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            if (c == '\r')
                continue;

            sb.Append(c);
            lastWasSpace = c == '\n';
        }

        return sb.ToString().Trim();
    }

    public static string CleanMessageText(string? input)
    {
        string cleaned = Clean(input);
        if (!string.IsNullOrEmpty(cleaned))
            return cleaned;
        return string.IsNullOrWhiteSpace(input) ? "" : EmojiCatalog.FormatEmojiFallback(input);
    }

    public static string CleanName(string? rawName, string? username = null, string fallback = "Пользователь")
    {
        string cleaned = Clean(rawName);
        if (!string.IsNullOrWhiteSpace(cleaned))
            return cleaned;

        if (!string.IsNullOrWhiteSpace(username))
            return $"@{username.TrimStart('@')}";

        return fallback;
    }

    public static string BuildInitials(string cleanName)
    {
        if (string.IsNullOrWhiteSpace(cleanName))
            return "?";

        string trimmed = cleanName.Trim().TrimStart('@');
        if (trimmed.Length == 0)
            return "?";

        string[] parts = trimmed.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
        char first = FirstReadableChar(parts[0]);
        if (parts.Length >= 2)
        {
            char second = FirstReadableChar(parts[1]);
            if (first != '\0' && second != '\0')
                return $"{char.ToUpperInvariant(first)}{char.ToUpperInvariant(second)}";
        }

        return first != '\0' ? char.ToUpperInvariant(first).ToString() : "?";
    }

    static char FirstReadableChar(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsLetterOrDigit(s[i]))
                return s[i];
        }
        return '\0';
    }
}
