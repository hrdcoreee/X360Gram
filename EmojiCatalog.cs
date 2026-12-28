using System;
using System.Collections.Generic;
using System.Text;

namespace X360Gram;

sealed record EmojiEntry(string Unicode, string Badge, string LabelRu, string LabelEn, string AccentHex)
{
    public string Label => Loc.T(LabelRu, LabelEn);
}

static class EmojiCatalog
{
    public static readonly EmojiEntry[] All =
    {
        // Emotions
        new("\U0001F600", ":D", "Улыбка", "Smile", "#E6A100"),
        new("\U0001F602", "XD", "Слёзы смеха", "Laugh", "#E6A100"),
        new("\U0001F923", "ROFL", "Катаюсь", "ROFL", "#D99200"),
        new("\U0001F609", ";)", "Подмигнул", "Wink", "#E6A100"),
        new("\U0001F60D", "<3", "Влюблён", "Heart eyes", "#D81B60"),
        new("\U0001F618", ":*", "Поцелуй", "Kiss", "#D81B60"),
        new("\U0001F60E", "B)", "Крутой", "Cool", "#1E88E5"),
        new("\U0001F929", "*.*", "Восторг", "Star eyes", "#E6A100"),
        new("\U0001F970", "^^", "Нежность", "Smiling hearts", "#E91E63"),
        new("\U0001F605", ":')", "Неловко", "Sweat smile", "#E6A100"),
        new("\U0001F643", "):", "Вверх ногами", "Upside down", "#F59E0B"),
        new("\U0001F914", "?", "Думаю", "Thinking", "#F59E0B"),
        new("\U0001F634", "ZZZ", "Сонный", "Sleepy", "#5C6BC0"),
        new("\U0001F62E", ":O", "Шок", "Wow", "#FB8C00"),
        new("\U0001F631", "O_O", "Ужас", "Scream", "#5C6BC0"),
        new("\U0001F622", ":'(", "Грусть", "Sad", "#42A5F5"),
        new("\U0001F62D", "T_T", "Плачу", "Cry", "#1E88E5"),
        new("\U0001F621", ">:(", "Злой", "Angry", "#E53935"),
        new("\U0001F92F", "BOOM", "Взрыв мозга", "Mind blown", "#E65100"),
        new("\U0001F97A", "o.o", "Умоляю", "Pleading", "#42A5F5"),
        new("\U0001F633", "//", "Смутился", "Flushed", "#EF5350"),
        new("\U0001F928", "-.-", "Сомнение", "Raised brow", "#F59E0B"),
        new("\U0001F610", ":|", "Покерфейс", "Neutral", "#78909C"),
        new("\U0001F921", "CLN", "Клоун", "Clown", "#D81B60"),

        // Gestures
        new("\U0001F44D", "+1", "Класс", "Like", "#2E7D32"),
        new("\U0001F44E", "-1", "Дизлайк", "Dislike", "#C62828"),
        new("\U0001F44F", "CLAP", "Браво", "Clap", "#F59E0B"),
        new("\U0001F64F", "THX", "Спасибо", "Please / Thanks", "#8E24AA"),
        new("\U0001F44C", "OK", "Окей", "OK", "#2E7D32"),
        new("\U0001F91D", "HSH", "Рукопожатие", "Handshake", "#00897B"),
        new("\U0001F44B", "HI", "Привет", "Wave", "#1E88E5"),
        new("\U0001F4AA", "STR", "Сила", "Strong", "#E65100"),
        new("\u270C", "V", "Мир", "Peace", "#43A047"),
        new("\U0001F91E", "LUCK", "Удачи", "Fingers crossed", "#8E24AA"),

        // Hearts & Reactions
        new("\u2764", "<3", "Сердце", "Heart", "#E53935"),
        new("\U0001F494", "</3", "Разбито", "Broken heart", "#AD1457"),
        new("\U0001F525", "FIRE", "Огонь", "Fire", "#EF6C00"),
        new("\U0001F4AF", "100", "Сотка", "Hundred", "#C62828"),
        new("\u26A1", "ZAP", "Молния", "Zap", "#F9A825"),
        new("\U0001F389", "WIN", "Праздник", "Party", "#AB47BC"),
        new("\U0001F480", "RIP", "Скелет", "Skull", "#607D8B"),
        new("\U0001F3AE", "GG", "Игра", "Game", "#107C10"),
    };

    static readonly Dictionary<string, EmojiEntry> ByNormalizedUnicode = BuildLookup();

    static Dictionary<string, EmojiEntry> BuildLookup()
    {
        var map = new Dictionary<string, EmojiEntry>(All.Length + 8, StringComparer.Ordinal);
        for (int i = 0; i < All.Length; i++)
        {
            string norm = All[i].Unicode.Replace("\uFE0F", "");
            map.TryAdd(norm, All[i]);
        }
        return map;
    }

    public static string FormatEmojiFallback(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";

        var tokens = new List<string>(6);
        int i = 0;
        while (i < raw.Length && tokens.Count < 6)
        {
            string key;
            if (char.IsHighSurrogate(raw[i]) && i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1]))
            {
                key = raw.Substring(i, 2);
                i += 2;
            }
            else
            {
                char c = raw[i];
                i++;
                if (c == '\uFE0F' || c == '\uFE0E' || c == '\u200D' || char.IsWhiteSpace(c))
                    continue;
                key = c.ToString();
            }

            if (ByNormalizedUnicode.TryGetValue(key, out EmojiEntry? entry))
                tokens.Add($"[{entry.Label}]");
        }

        if (tokens.Count > 0)
            return string.Join(" ", tokens);

        return Loc.T("[Эмодзи]", "[Emoji]");
    }
}
