using System;
using Avalonia;
using Avalonia.Media;

namespace X360Gram;

sealed class ThemePalette
{
    public string Key { get; init; } = "dark";
    public required IBrush BgRoot { get; init; }
    public required IBrush BgPanel { get; init; }
    public required IBrush BgHeader { get; init; }
    public required IBrush BgChat { get; init; }
    public required IBrush BgSelected { get; init; }
    public required IBrush BgSelectedUnfocused { get; init; }
    public required IBrush Accent { get; init; }
    public required IBrush BgIncoming { get; init; }
    public required IBrush BgOutgoing { get; init; }
    public required IBrush BorderSubtle { get; init; }
    public required IBrush TextMuted { get; init; }
    public required IBrush BadgeBlue { get; init; }
    public required IBrush BadgeWarn { get; init; }
    public required IBrush FieldBg { get; init; }
    public required IBrush FieldFocusedBg { get; init; }
    public required IBrush ActionGreen { get; init; }
    public required IBrush DatePillBg { get; init; }
    public required IBrush ReplyBg { get; init; }
}

static class AppTheme
{
    static readonly ThemePalette DarkPalette = new()
    {
        Key = "dark",
        BgRoot = BrushOf(0x0E, 0x16, 0x21),
        BgPanel = BrushOf(0x17, 0x21, 0x2B),
        BgHeader = BrushOf(0x1F, 0x2C, 0x3A),
        BgChat = VerticalGradient(Color.FromRgb(0x10, 0x1A, 0x27), Color.FromRgb(0x0C, 0x13, 0x1D)),
        BgSelected = BrushOf(0x2B, 0x52, 0x78),
        BgSelectedUnfocused = BrushOf(0x1E, 0x32, 0x47),
        Accent = BrushOf(0x6A, 0xB3, 0xF3),
        BgIncoming = BrushOf(0x18, 0x25, 0x33),
        BgOutgoing = DiagonalGradient(Color.FromRgb(0x2F, 0x5B, 0x85), Color.FromRgb(0x24, 0x47, 0x69)),
        BorderSubtle = BrushOf(0x24, 0x2F, 0x3D),
        TextMuted = BrushOf(0x8A, 0x9B, 0xAD),
        BadgeBlue = BrushOf(0x3E, 0x88, 0xC7),
        BadgeWarn = BrushOf(0x9E, 0x47, 0x2E),
        FieldBg = BrushOf(0x11, 0x19, 0x23),
        FieldFocusedBg = BrushOf(0x24, 0x43, 0x64),
        ActionGreen = BrushOf(0x10, 0x7C, 0x10),
        DatePillBg = BrushOf(0x18, 0x24, 0x32, 0xCC),
        ReplyBg = BrushOf(0x00, 0x00, 0x00, 0x38),
    };

    static readonly ThemePalette MidnightPalette = new()
    {
        Key = "midnight",
        BgRoot = BrushOf(0x09, 0x0D, 0x12),
        BgPanel = BrushOf(0x10, 0x16, 0x1F),
        BgHeader = BrushOf(0x15, 0x1D, 0x28),
        BgChat = VerticalGradient(Color.FromRgb(0x0B, 0x11, 0x18), Color.FromRgb(0x07, 0x0A, 0x0F)),
        BgSelected = BrushOf(0x23, 0x3E, 0x5C),
        BgSelectedUnfocused = BrushOf(0x18, 0x27, 0x3A),
        Accent = BrushOf(0x74, 0xB9, 0xFF),
        BgIncoming = BrushOf(0x14, 0x1C, 0x26),
        BgOutgoing = DiagonalGradient(Color.FromRgb(0x28, 0x47, 0x69), Color.FromRgb(0x1C, 0x33, 0x4D)),
        BorderSubtle = BrushOf(0x1E, 0x28, 0x36),
        TextMuted = BrushOf(0x7F, 0x8E, 0xA0),
        BadgeBlue = BrushOf(0x3B, 0x82, 0xF6),
        BadgeWarn = BrushOf(0xA3, 0x47, 0x2B),
        FieldBg = BrushOf(0x0C, 0x11, 0x18),
        FieldFocusedBg = BrushOf(0x1D, 0x32, 0x4B),
        ActionGreen = BrushOf(0x10, 0x7C, 0x10),
        DatePillBg = BrushOf(0x14, 0x1C, 0x27, 0xD4),
        ReplyBg = BrushOf(0x00, 0x00, 0x00, 0x42),
    };

    static readonly ThemePalette AmoledPalette = new()
    {
        Key = "amoled",
        BgRoot = BrushOf(0x00, 0x00, 0x00),
        BgPanel = BrushOf(0x0D, 0x11, 0x17),
        BgHeader = BrushOf(0x14, 0x1A, 0x23),
        BgChat = VerticalGradient(Color.FromRgb(0x05, 0x07, 0x0A), Color.FromRgb(0x00, 0x00, 0x00)),
        BgSelected = BrushOf(0x17, 0x3A, 0x57),
        BgSelectedUnfocused = BrushOf(0x10, 0x26, 0x39),
        Accent = BrushOf(0x29, 0xB6, 0xF6),
        BgIncoming = BrushOf(0x12, 0x18, 0x20),
        BgOutgoing = DiagonalGradient(Color.FromRgb(0x1A, 0x4A, 0x70), Color.FromRgb(0x11, 0x32, 0x4D)),
        BorderSubtle = BrushOf(0x1C, 0x24, 0x30),
        TextMuted = BrushOf(0x7C, 0x8B, 0x9C),
        BadgeBlue = BrushOf(0x02, 0x88, 0xD1),
        BadgeWarn = BrushOf(0xA3, 0x47, 0x2B),
        FieldBg = BrushOf(0x09, 0x0C, 0x11),
        FieldFocusedBg = BrushOf(0x15, 0x2D, 0x42),
        ActionGreen = BrushOf(0x10, 0x7C, 0x10),
        DatePillBg = BrushOf(0x12, 0x18, 0x20, 0xD8),
        ReplyBg = BrushOf(0x00, 0x00, 0x00, 0x48),
    };

    static readonly ThemePalette XboxPalette = new()
    {
        Key = "xbox",
        BgRoot = BrushOf(0x0F, 0x14, 0x12),
        BgPanel = BrushOf(0x16, 0x1E, 0x1A),
        BgHeader = BrushOf(0x1C, 0x28, 0x22),
        BgChat = VerticalGradient(Color.FromRgb(0x11, 0x18, 0x14), Color.FromRgb(0x0B, 0x10, 0x0D)),
        BgSelected = BrushOf(0x1B, 0x54, 0x27),
        BgSelectedUnfocused = BrushOf(0x18, 0x36, 0x20),
        Accent = BrushOf(0x2E, 0xCC, 0x71),
        BgIncoming = BrushOf(0x19, 0x23, 0x1E),
        BgOutgoing = DiagonalGradient(Color.FromRgb(0x21, 0x62, 0x2E), Color.FromRgb(0x16, 0x47, 0x21)),
        BorderSubtle = BrushOf(0x24, 0x35, 0x2C),
        TextMuted = BrushOf(0x8B, 0xA3, 0x95),
        BadgeBlue = BrushOf(0x10, 0x7C, 0x10),
        BadgeWarn = BrushOf(0x9E, 0x47, 0x2E),
        FieldBg = BrushOf(0x11, 0x18, 0x15),
        FieldFocusedBg = BrushOf(0x1E, 0x46, 0x27),
        ActionGreen = BrushOf(0x10, 0x7C, 0x10),
        DatePillBg = BrushOf(0x1B, 0x26, 0x20, 0xCC),
        ReplyBg = BrushOf(0x00, 0x00, 0x00, 0x3A),
    };

    static readonly ThemePalette BladesPalette = new()
    {
        Key = "blades",
        BgRoot = BrushOf(0x12, 0x16, 0x18),
        BgPanel = BrushOf(0x1C, 0x22, 0x26),
        BgHeader = BrushOf(0x24, 0x2C, 0x31),
        BgChat = VerticalGradient(Color.FromRgb(0x16, 0x1C, 0x1F), Color.FromRgb(0x0F, 0x13, 0x15)),
        BgSelected = BrushOf(0x2F, 0x52, 0x16),
        BgSelectedUnfocused = BrushOf(0x24, 0x3A, 0x14),
        Accent = BrushOf(0x7F, 0xBA, 0x00),
        BgIncoming = BrushOf(0x21, 0x28, 0x2D),
        BgOutgoing = DiagonalGradient(Color.FromRgb(0x3B, 0x63, 0x19), Color.FromRgb(0x29, 0x47, 0x12)),
        BorderSubtle = BrushOf(0x2F, 0x39, 0x40),
        TextMuted = BrushOf(0x97, 0xA4, 0xAD),
        BadgeBlue = BrushOf(0x5E, 0x8F, 0x00),
        BadgeWarn = BrushOf(0xA3, 0x47, 0x2B),
        FieldBg = BrushOf(0x15, 0x1A, 0x1E),
        FieldFocusedBg = BrushOf(0x2E, 0x4A, 0x17),
        ActionGreen = BrushOf(0x5E, 0x8F, 0x00),
        DatePillBg = BrushOf(0x22, 0x2A, 0x2F, 0xD0),
        ReplyBg = BrushOf(0x00, 0x00, 0x00, 0x3C),
    };

    static readonly IBrush[] SenderPalette =
    {
        BrushOf(0xFF, 0x8A, 0x80),
        BrushOf(0x82, 0xB1, 0xFF),
        BrushOf(0x80, 0xCB, 0xC4),
        BrushOf(0xFF, 0xD1, 0x80),
        BrushOf(0xEA, 0x80, 0xFC),
        BrushOf(0xCC, 0xFF, 0x90),
        BrushOf(0x84, 0xFF, 0xFF),
        BrushOf(0xFF, 0x9E, 0x80),
    };

    public static ThemePalette Current { get; private set; } = DarkPalette;
    public static double FontScale { get; private set; } = 1.0;

    public static void Apply(string? themeKey, string? fontScaleKey)
    {
        Current = (themeKey?.Trim().ToLowerInvariant()) switch
        {
            "midnight" => MidnightPalette,
            "amoled" => AmoledPalette,
            "xbox" => XboxPalette,
            "blades" => BladesPalette,
            _ => DarkPalette,
        };

        FontScale = string.Equals(fontScaleKey?.Trim(), "large", StringComparison.OrdinalIgnoreCase)
            ? 1.2
            : 1.0;
    }

    public static double Fs(double baseSize) => Math.Round(baseSize * FontScale);

    public static string NextThemeKey(string? current) => (current?.Trim().ToLowerInvariant()) switch
    {
        "dark" => "midnight",
        "midnight" => "amoled",
        "amoled" => "xbox",
        "xbox" => "blades",
        _ => "dark",
    };

    public static string ThemeLabel(string? key) => (key?.Trim().ToLowerInvariant()) switch
    {
        "midnight" => "Midnight",
        "amoled" => "AMOLED Black",
        "xbox" => "Xbox Green",
        "blades" => "Xbox 360 Blades",
        _ => "Telegram Dark",
    };

    public static string NextFontScaleKey(string? current) =>
        string.Equals(current?.Trim(), "large", StringComparison.OrdinalIgnoreCase) ? "normal" : "large";

    public static string FontScaleLabel(string? key) =>
        string.Equals(key?.Trim(), "large", StringComparison.OrdinalIgnoreCase)
            ? Loc.T("Крупный (ТВ)", "Large (TV)")
            : Loc.T("Обычный", "Normal");

    public static IBrush GetSenderBrush(long senderId)
    {
        int idx = (int)(Math.Abs(senderId) % SenderPalette.Length);
        return SenderPalette[idx];
    }

    static IBrush BrushOf(byte r, byte g, byte b, byte a = 0xFF) =>
        new SolidColorBrush(Color.FromArgb(a, r, g, b));

    static IBrush VerticalGradient(Color top, Color bottom) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(top, 0),
            new GradientStop(bottom, 1),
        },
    };

    static IBrush DiagonalGradient(Color topLeft, Color bottomRight) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(topLeft, 0),
            new GradientStop(bottomRight, 1),
        },
    };
}
