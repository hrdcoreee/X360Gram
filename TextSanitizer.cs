using System.Text;

namespace X360Gram;

/// <summary>
/// Preserves real Unicode emoji (rendered via bundled Twemoji Mozilla COLRv0 fallback font)
/// while normalizing whitespace and stripping invisible broken characters.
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

            if (c == '\u200B' || c == '\uFFFD' || c == '\r')
                continue;

            if (c == ' ' || c == '\t')
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            sb.Append(c);
            lastWasSpace = c == '\n';
        }

        return sb.ToString().Trim();
    }

    public static string CleanMessageText(string? input) => Clean(input);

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
