using System;
using System.Collections.Generic;

namespace X360Gram;

sealed record EmojiEntry(string Unicode, string LabelRu, string LabelEn)
{
    public string Label => Loc.T(LabelRu, LabelEn);
}

static class EmojiCatalog
{
    public static readonly EmojiEntry[] All =
    {
        // Emotions
        new("\U0001F600", "Улыбка", "Smile"),
        new("\U0001F602", "Слёзы смеха", "Laugh"),
        new("\U0001F923", "Катаюсь", "ROFL"),
        new("\U0001F609", "Подмигнул", "Wink"),
        new("\U0001F60D", "Влюблён", "Heart eyes"),
        new("\U0001F618", "Поцелуй", "Kiss"),
        new("\U0001F60E", "Крутой", "Cool"),
        new("\U0001F929", "Восторг", "Star eyes"),
        new("\U0001F970", "Нежность", "Smiling hearts"),
        new("\U0001F605", "Неловко", "Sweat smile"),
        new("\U0001F643", "Вверх ногами", "Upside down"),
        new("\U0001F914", "Думаю", "Thinking"),
        new("\U0001F634", "Сонный", "Sleepy"),
        new("\U0001F62E", "Шок", "Wow"),
        new("\U0001F631", "Ужас", "Scream"),
        new("\U0001F622", "Грусть", "Sad"),
        new("\U0001F62D", "Плачу", "Cry"),
        new("\U0001F621", "Злой", "Angry"),
        new("\U0001F92F", "Взрыв мозга", "Mind blown"),
        new("\U0001F97A", "Умоляю", "Pleading"),
        new("\U0001F633", "Смутился", "Flushed"),
        new("\U0001F928", "Сомнение", "Raised brow"),
        new("\U0001F610", "Покерфейс", "Neutral"),
        new("\U0001F921", "Клоун", "Clown"),
        new("\U0001F92A", "Безумие", "Zany"),
        new("\U0001F973", "Праздную", "Partying"),
        new("\U0001F60F", "Ухмылка", "Smirk"),
        new("\U0001F644", "Закатил глаза", "Eye roll"),
        new("\U0001F922", "Фу", "Nauseated"),
        new("\U0001F976", "Холодно", "Cold"),

        // Gestures
        new("\U0001F44D", "Класс", "Like"),
        new("\U0001F44E", "Дизлайк", "Dislike"),
        new("\U0001F44F", "Браво", "Clap"),
        new("\U0001F64F", "Спасибо", "Thanks"),
        new("\U0001F44C", "Окей", "OK"),
        new("\U0001F91D", "Рукопожатие", "Handshake"),
        new("\U0001F44B", "Привет", "Wave"),
        new("\U0001F4AA", "Сила", "Strong"),
        new("\u270C\uFE0F", "Мир", "Peace"),
        new("\U0001F91E", "Удачи", "Fingers crossed"),
        new("\U0001F918", "Рок", "Rock on"),
        new("\U0001F440", "Глаза", "Eyes"),

        // Hearts & Symbols
        new("\u2764\uFE0F", "Сердце", "Heart"),
        new("\U0001F9E1", "Оранжевое", "Orange heart"),
        new("\U0001F49B", "Жёлтое", "Yellow heart"),
        new("\U0001F49A", "Зелёное", "Green heart"),
        new("\U0001F499", "Синее", "Blue heart"),
        new("\U0001F494", "Разбито", "Broken heart"),
        new("\U0001F525", "Огонь", "Fire"),
        new("\U0001F4AF", "Сотка", "Hundred"),
        new("\u26A1\uFE0F", "Молния", "Zap"),
        new("\u2728", "Искры", "Sparkles"),
        new("\u2B50\uFE0F", "Звезда", "Star"),
        new("\U0001F389", "Праздник", "Party"),
        new("\U0001F480", "Скелет", "Skull"),
        new("\U0001F3AE", "Игра", "Game"),
        new("\u2705", "Готово", "Check"),
        new("\u274C", "Отмена", "Cross"),
        new("\u2600\uFE0F", "Солнце", "Sun"),
        new("\U0001F319", "Луна", "Moon"),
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
                tokens.Add(entry.Unicode);
        }

        return tokens.Count > 0 ? string.Join(" ", tokens) : raw.Trim();
    }
}
