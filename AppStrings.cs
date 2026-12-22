using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Adk360.Platform;

namespace X360Gram;

enum AppLanguage
{
    Ru,
    En,
}

static class Loc
{
    const uint XcLanguageRussian = 12u;

    static readonly string[] RuMonths =
    {
        "января", "февраля", "марта", "апреля", "мая", "июня",
        "июля", "августа", "сентября", "октября", "ноября", "декабря",
    };

    static readonly string[] EnMonths =
    {
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December",
    };

    [DllImport("xam.xex", EntryPoint = "#973")]
    static extern uint XGetLanguage();

    public static AppLanguage Current { get; private set; } = AppLanguage.En;
    public static AppLanguage SystemDefault { get; private set; } = AppLanguage.En;
    public static bool IsEn => Current == AppLanguage.En;

    public static string T(string ru, string en) => Current == AppLanguage.En ? en : ru;

    public static AppLanguage DetectSystemLanguage()
    {
        if (!XboxApp.IsDesktop)
        {
            try
            {
                return XGetLanguage() == XcLanguageRussian ? AppLanguage.Ru : AppLanguage.En;
            }
            catch
            {
                // Fall back to .NET UI culture.
            }
        }

        try
        {
            string iso = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
            if (string.Equals(iso, "ru", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.Ru;
            iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (string.Equals(iso, "ru", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.Ru;
        }
        catch
        {
        }

        return AppLanguage.En;
    }

    public static void Apply(string? configLanguage)
    {
        SystemDefault = DetectSystemLanguage();
        Current = (configLanguage?.Trim().ToLowerInvariant()) switch
        {
            "ru" => AppLanguage.Ru,
            "en" => AppLanguage.En,
            _ => SystemDefault,
        };
    }

    public static string NextLanguageKey(string? current)
    {
        string key = current?.Trim().ToLowerInvariant() ?? "auto";
        if (string.IsNullOrEmpty(key) || key == "auto")
            return SystemDefault == AppLanguage.Ru ? "en" : "ru";
        if (key == "en")
            return SystemDefault == AppLanguage.Ru ? "ru" : "auto";
        if (key == "ru")
            return SystemDefault == AppLanguage.En ? "en" : "auto";
        return "auto";
    }

    public static string LanguageLabel(string? key) => (key?.Trim().ToLowerInvariant()) switch
    {
        "ru" => "Русский",
        "en" => "English",
        _ => Current == AppLanguage.En ? "System (English)" : "Системный (Русский)",
    };

    public static string ShortLanguageLabel() => Current == AppLanguage.En ? "English" : "Русский";

    public static string FormatDateSeparator(DateTime date)
    {
        if (date == DateTime.Today)
            return T("Сегодня", "Today");
        if (date == DateTime.Today.AddDays(-1))
            return T("Вчера", "Yesterday");

        if (Current == AppLanguage.En)
        {
            string enMonth = EnMonths[date.Month - 1];
            return date.Year == DateTime.Today.Year
                ? $"{enMonth} {date.Day}"
                : $"{enMonth} {date.Day}, {date.Year}";
        }

        string ruMonth = RuMonths[date.Month - 1];
        return date.Year == DateTime.Today.Year
            ? $"{date.Day} {ruMonth}"
            : $"{date.Day} {ruMonth} {date.Year}";
    }
}
