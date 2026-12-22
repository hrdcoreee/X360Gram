using System;
using System.Collections.Generic;
using Adk360.Controls;
using Adk360.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace X360Gram;

sealed class OnScreenKeyboard : Border
{
    static readonly string[][] LowerRows =
    {
        new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" },
        new[] { "q", "w", "e", "r", "t", "y", "u", "i", "o", "p" },
        new[] { "a", "s", "d", "f", "g", "h", "j", "k", "l", "-" },
        new[] { "z", "x", "c", "v", "b", "n", "m", ".", "_", ":" },
        new[] { "+", "/", "@", "SHIFT", "SPACE", "⌫", "DONE" },
    };

    static readonly string[][] UpperRows =
    {
        new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" },
        new[] { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P" },
        new[] { "A", "S", "D", "F", "G", "H", "J", "K", "L", "-" },
        new[] { "Z", "X", "C", "V", "B", "N", "M", ".", "_", ":" },
        new[] { "+", "/", "@", "shift", "SPACE", "⌫", "DONE" },
    };

    static readonly IBrush KeyBg = new SolidColorBrush(Color.FromRgb(0x20, 0x2B, 0x38));
    static readonly IBrush KeySelectedBg = new SolidColorBrush(Color.FromRgb(0x3E, 0x88, 0xC7));

    readonly TextBlock titleBlock = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
    readonly TextBlock valueBlock = new() { FontSize = 24, Foreground = Brushes.White };
    readonly StackPanel rowsPanel = new() { Spacing = 8 };
    readonly ButtonLegend hint = new()
    {
        GlyphSize = 20,
        FontSize = 15,
        Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x9B, 0xAD)),
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    readonly List<List<Border>> keyBorders = new();

    int rowIndex;
    int colIndex;
    bool uppercase;
    string currentText = "";
    Action<string>? onConfirm;
    Action? onCancel;

    public bool IsOpen { get; private set; }

    public OnScreenKeyboard()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x0B, 0x12, 0x1B));
        Padding = new Thickness(40, 30);

        var valueBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x52, 0x88, 0xC1)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12),
            Child = valueBlock,
        };

        hint.Text = Loc.T(
            "A Ввод   X Удалить   Y Регистр   START Готово   B Отмена",
            "A Type   X Delete   Y Case   START Done   B Cancel");

        var panel = new Border
        {
            MaxWidth = 900,
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x1D, 0x26)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x41, 0x54)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(28, 22),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 14,
                Children = { titleBlock, valueBox, rowsPanel, hint },
            },
        };

        Child = panel;
    }

    public void Open(string label, string initialValue, Action<string> confirmCallback, Action cancelCallback)
    {
        titleBlock.Text = label;
        currentText = initialValue;
        onConfirm = confirmCallback;
        onCancel = cancelCallback;
        rowIndex = 0;
        colIndex = 0;
        uppercase = false;
        IsOpen = true;
        IsVisible = true;
        hint.Text = Loc.T(
            "A Ввод   X Удалить   Y Регистр   START Готово   B Отмена",
            "A Type   X Delete   Y Case   START Done   B Cancel");
        RenderKeys();
        UpdateValueDisplay();
    }

    public void Close()
    {
        IsOpen = false;
        IsVisible = false;
        onConfirm = null;
        onCancel = null;
    }

    public bool HandleButton(GamePadButton button)
    {
        if (!IsOpen)
            return false;

        string[][] rows = uppercase ? UpperRows : LowerRows;
        switch (button)
        {
            case GamePadButton.DPadUp:
                rowIndex = Math.Max(0, rowIndex - 1);
                colIndex = Math.Min(colIndex, rows[rowIndex].Length - 1);
                HighlightSelection();
                return true;

            case GamePadButton.DPadDown:
                rowIndex = Math.Min(rows.Length - 1, rowIndex + 1);
                colIndex = Math.Min(colIndex, rows[rowIndex].Length - 1);
                HighlightSelection();
                return true;

            case GamePadButton.DPadLeft:
                colIndex = Math.Max(0, colIndex - 1);
                HighlightSelection();
                return true;

            case GamePadButton.DPadRight:
                colIndex = Math.Min(rows[rowIndex].Length - 1, colIndex + 1);
                HighlightSelection();
                return true;

            case GamePadButton.A:
                ActivateKey(rows[rowIndex][colIndex]);
                return true;

            case GamePadButton.X:
                if (currentText.Length > 0)
                    currentText = currentText[..^1];
                UpdateValueDisplay();
                return true;

            case GamePadButton.Y:
                uppercase = !uppercase;
                RenderKeys();
                return true;

            case GamePadButton.Start:
                Confirm();
                return true;

            case GamePadButton.B:
                Action? cancel = onCancel;
                Close();
                cancel?.Invoke();
                return true;
        }

        return false;
    }

    void ActivateKey(string key)
    {
        switch (key)
        {
            case "SHIFT":
            case "shift":
                uppercase = !uppercase;
                RenderKeys();
                break;
            case "SPACE":
                currentText += " ";
                UpdateValueDisplay();
                break;
            case "⌫":
                if (currentText.Length > 0)
                    currentText = currentText[..^1];
                UpdateValueDisplay();
                break;
            case "DONE":
                Confirm();
                break;
            default:
                currentText += key;
                UpdateValueDisplay();
                break;
        }
    }

    void Confirm()
    {
        Action<string>? cb = onConfirm;
        string value = currentText;
        Close();
        cb?.Invoke(value);
    }

    void UpdateValueDisplay() =>
        valueBlock.Text = string.IsNullOrEmpty(currentText) ? "▌" : $"{currentText}▌";

    void RenderKeys()
    {
        rowsPanel.Children.Clear();
        keyBorders.Clear();
        string[][] rows = uppercase ? UpperRows : LowerRows;

        for (int r = 0; r < rows.Length; r++)
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var rowBorders = new List<Border>();

            for (int c = 0; c < rows[r].Length; c++)
            {
                string key = rows[r][c];
                string display = key switch
                {
                    "SPACE" => Loc.T("ПРОБЕЛ", "SPACE"),
                    "DONE" => Loc.T("ГОТОВО", "DONE"),
                    _ => key,
                };
                double width = key switch
                {
                    "DONE" => 130,
                    "SPACE" => 150,
                    "SHIFT" or "shift" => 96,
                    _ => 64,
                };

                var border = new Border
                {
                    Width = width,
                    Height = 52,
                    CornerRadius = new CornerRadius(6),
                    Background = r == rowIndex && c == colIndex ? KeySelectedBg : KeyBg,
                    Child = new TextBlock
                    {
                        Text = display,
                        FontSize = display.Length > 2 ? 16 : 22,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };

                rowBorders.Add(border);
                rowPanel.Children.Add(border);
            }

            keyBorders.Add(rowBorders);
            rowsPanel.Children.Add(rowPanel);
        }
    }

    void HighlightSelection()
    {
        for (int r = 0; r < keyBorders.Count; r++)
            for (int c = 0; c < keyBorders[r].Count; c++)
                keyBorders[r][c].Background = r == rowIndex && c == colIndex ? KeySelectedBg : KeyBg;
    }
}
