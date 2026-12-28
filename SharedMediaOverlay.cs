using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Adk360.Controls;
using Adk360.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace X360Gram;

enum SharedMediaTab
{
    Photos,
    Videos,
    Files,
    Audio,
    Links,
}

sealed class SharedMediaOverlay : Border
{
    const int PageStep = 6;
    const int PageSize = 25;

    static readonly IBrush ScrimBrush = new SolidColorBrush(Color.FromArgb(0xB4, 0x08, 0x0D, 0x14));
    static readonly IBrush PhotoBadgeBg = new SolidColorBrush(Color.FromArgb(0x40, 0x3B, 0x82, 0xF6));
    static readonly IBrush VideoBadgeBg = new SolidColorBrush(Color.FromArgb(0x40, 0xA8, 0x55, 0xF7));
    static readonly IBrush AudioBadgeBg = new SolidColorBrush(Color.FromArgb(0x40, 0xF5, 0x9E, 0x0B));
    static readonly IBrush LinkBadgeBg = new SolidColorBrush(Color.FromArgb(0x40, 0x10, 0xB9, 0x81));
    static readonly IBrush FileBadgeBg = new SolidColorBrush(Color.FromArgb(0x38, 0x64, 0x74, 0x8B));
    static readonly Thickness SelectedBorderThickness = new(2);
    static readonly Thickness NormalBorderThickness = new(1);

    readonly Border card = new()
    {
        Width = 880,
        Height = 560,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(20, 16),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock titleText = new()
    {
        FontSize = 20,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock subtitleText = new()
    {
        FontSize = 13,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 360,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
    };

    readonly Border[] tabBorders = new Border[5];
    readonly TextBlock[] tabLabels = new TextBlock[5];

    readonly VerticalScrollBox listScroll = new();
    readonly StackPanel listPanel = new()
    {
        Spacing = 5,
        Margin = new Thickness(0, 4, 8, 6),
    };

    readonly ButtonLegend legend = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        FontSize = 13,
    };

    TelegramService? service;
    Action<long, MessageItem>? onOpenItem;
    Action<long, MessageItem>? onJumpToMessage;
    Action<long, MessageItem>? onSaveItem;
    Action? onClosed;

    long chatId;
    string chatTitle = "";
    SharedMediaTab activeTab = SharedMediaTab.Photos;
    readonly List<MessageItem> items = new();
    readonly List<Border> rowBorders = new();
    bool hasMore;
    bool isLoading;
    int selectedIndex;
    int loadSeq;
    CancellationTokenSource? loadCts;

    public bool IsOpen { get; private set; }

    public SharedMediaOverlay()
    {
        IsVisible = false;
        Background = ScrimBrush;

        var header = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(titleText, Dock.Left);
        DockPanel.SetDock(subtitleText, Dock.Right);
        header.Children.Add(titleText);
        header.Children.Add(subtitleText);

        var tabsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 8),
        };
        for (int i = 0; i < 5; i++)
        {
            var lbl = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var b = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6),
                BorderThickness = NormalBorderThickness,
                Child = lbl,
            };
            tabLabels[i] = lbl;
            tabBorders[i] = b;
            tabsRow.Children.Add(b);
        }

        listScroll.Content = listPanel;

        var topStack = new StackPanel
        {
            Children = { header, tabsRow },
        };

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(topStack, 0);
        Grid.SetRow(listScroll, 1);
        Grid.SetRow(legend, 2);
        layout.Children.Add(topStack);
        layout.Children.Add(listScroll);
        layout.Children.Add(legend);

        card.Child = layout;
        Child = card;

        ApplyTheme();
        ApplyLanguage();
    }

    public void Configure(
        TelegramService telegramService,
        Action<long, MessageItem> openItem,
        Action<long, MessageItem> jumpToMessage,
        Action<long, MessageItem> saveItem)
    {
        service = telegramService;
        onOpenItem = openItem;
        onJumpToMessage = jumpToMessage;
        onSaveItem = saveItem;
    }

    public void Open(long targetChatId, string targetChatTitle, Action? closed = null)
    {
        chatId = targetChatId;
        chatTitle = targetChatTitle;
        onClosed = closed;
        activeTab = SharedMediaTab.Photos;
        IsOpen = true;
        IsVisible = true;
        ApplyTheme();
        ApplyLanguage();
        _ = LoadTabAsync(reset: true);
    }

    public void Close()
    {
        if (!IsOpen)
            return;

        loadSeq++;
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
        IsOpen = false;
        IsVisible = false;
        items.Clear();
        rowBorders.Clear();
        listPanel.Children.Clear();
        Action? cb = onClosed;
        onClosed = null;
        cb?.Invoke();
    }

    public void ApplyTheme()
    {
        ThemePalette p = AppTheme.Current;
        card.Background = p.BgPanel;
        card.BorderBrush = p.BorderSubtle;
        card.BorderThickness = NormalBorderThickness;
        subtitleText.Foreground = p.TextMuted;
        legend.Foreground = Brushes.Gainsboro;
        UpdateTabVisuals();
        UpdateSelectionVisuals();
    }

    public void ApplyLanguage()
    {
        titleText.Text = Loc.T("Общие медиа", "Shared media");
        subtitleText.Text = chatTitle;
        tabLabels[0].Text = Loc.T("Фото", "Photos");
        tabLabels[1].Text = Loc.T("Видео", "Videos");
        tabLabels[2].Text = Loc.T("Файлы", "Files");
        tabLabels[3].Text = Loc.T("Аудио", "Audio");
        tabLabels[4].Text = Loc.T("Ссылки", "Links");
        legend.Text = Loc.T(
            "A Открыть   X К сообщению   Y Сохранить   LB RB Вкладка   B Закрыть",
            "A Open   X Jump   Y Save   LB RB Tab   B Close");
    }

    public void SmoothScrollBy(double delta)
    {
        if (!IsOpen)
            return;
        listScroll.SmoothScrollBy(delta);
    }

    public bool HandleTrigger(GamePadSide side)
    {
        if (!IsOpen || rowBorders.Count == 0)
            return false;
        MoveSelection(side == GamePadSide.Left ? -PageStep : PageStep);
        return true;
    }

    public bool HandleButton(GamePadButton button)
    {
        if (!IsOpen)
            return false;

        switch (button)
        {
            case GamePadButton.LeftShoulder:
                SwitchTab(-1);
                return true;
            case GamePadButton.RightShoulder:
                SwitchTab(+1);
                return true;
            case GamePadButton.DPadUp:
                MoveSelection(-1);
                return true;
            case GamePadButton.DPadDown:
                MoveSelection(+1);
                return true;
            case GamePadButton.A:
                ActivateSelected();
                return true;
            case GamePadButton.X:
                if (selectedIndex >= 0 && selectedIndex < items.Count)
                {
                    MessageItem msg = items[selectedIndex];
                    long cid = chatId;
                    Action<long, MessageItem>? cb = onJumpToMessage;
                    Close();
                    cb?.Invoke(cid, msg);
                }
                return true;
            case GamePadButton.Y:
                if (selectedIndex >= 0 && selectedIndex < items.Count && activeTab != SharedMediaTab.Links)
                    onSaveItem?.Invoke(chatId, items[selectedIndex]);
                return true;
            case GamePadButton.B:
                Close();
                return true;
            default:
                return false;
        }
    }

    void SwitchTab(int delta)
    {
        int next = ((int)activeTab + delta + 5) % 5;
        activeTab = (SharedMediaTab)next;
        UpdateTabVisuals();
        _ = LoadTabAsync(reset: true);
    }

    void MoveSelection(int delta)
    {
        if (rowBorders.Count == 0)
            return;
        selectedIndex = Math.Clamp(selectedIndex + delta, 0, rowBorders.Count - 1);
        UpdateSelectionVisuals();
        listScroll.EnsureChildVisible(rowBorders[selectedIndex], padding: 12);
    }

    void ActivateSelected()
    {
        if (hasMore && selectedIndex == items.Count)
        {
            if (!isLoading)
                _ = LoadTabAsync(reset: false);
            return;
        }

        if (selectedIndex < 0 || selectedIndex >= items.Count)
            return;

        MessageItem msg = items[selectedIndex];
        if (activeTab == SharedMediaTab.Links)
        {
            long cid = chatId;
            Action<long, MessageItem>? cb = onJumpToMessage;
            Close();
            cb?.Invoke(cid, msg);
            return;
        }

        onOpenItem?.Invoke(chatId, msg);
    }

    async Task LoadTabAsync(bool reset)
    {
        if (service is null)
            return;

        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        CancellationToken ct = loadCts.Token;
        int seq = ++loadSeq;
        isLoading = true;

        int offsetId = 0;
        if (reset)
        {
            items.Clear();
            rowBorders.Clear();
            selectedIndex = 0;
            hasMore = false;
            listPanel.Children.Clear();
            listPanel.Children.Add(new TextBlock
            {
                Text = Loc.T("Загрузка...", "Loading..."),
                FontSize = 15,
                Foreground = AppTheme.Current.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 28, 0, 0),
            });
        }
        else if (items.Count > 0)
        {
            offsetId = (int)items[^1].Id;
        }

        List<MessageItem> page;
        try
        {
            page = await service.GetSharedMediaAsync(chatId, activeTab, offsetId, PageSize, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            page = new List<MessageItem>();
        }

        if (seq != loadSeq || !IsOpen)
            return;

        isLoading = false;
        hasMore = page.Count >= PageSize;

        var seen = new HashSet<long>();
        for (int i = 0; i < items.Count; i++)
            seen.Add(items[i].Id);
        for (int i = 0; i < page.Count; i++)
        {
            if (seen.Add(page[i].Id))
                items.Add(page[i]);
        }

        RenderRows();
        if (reset)
            listScroll.ScrollToTop();
    }

    void RenderRows()
    {
        ThemePalette p = AppTheme.Current;
        listPanel.Children.Clear();
        rowBorders.Clear();

        if (items.Count == 0)
        {
            listPanel.Children.Add(new TextBlock
            {
                Text = Loc.T("В этом разделе пусто", "Nothing here yet"),
                FontSize = 15,
                Foreground = p.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 28, 0, 0),
            });
            return;
        }

        (string badge, IBrush bg) = activeTab switch
        {
            SharedMediaTab.Photos => (Loc.T("ФОТО", "PHOTO"), PhotoBadgeBg),
            SharedMediaTab.Videos => (Loc.T("ВИДЕО", "VIDEO"), VideoBadgeBg),
            SharedMediaTab.Audio => (Loc.T("АУДИО", "AUDIO"), AudioBadgeBg),
            SharedMediaTab.Links => (Loc.T("ССЫЛКА", "LINK"), LinkBadgeBg),
            _ => (Loc.T("ФАЙЛ", "FILE"), FileBadgeBg),
        };

        for (int i = 0; i < items.Count; i++)
        {
            MessageItem msg = items[i];
            string title = !string.IsNullOrWhiteSpace(msg.DocumentFileName)
                ? msg.DocumentFileName
                : (!string.IsNullOrWhiteSpace(msg.Text) ? msg.Text.Replace('\n', ' ') : msg.MediaBadge);
            if (string.IsNullOrWhiteSpace(title))
                title = Loc.T($"Сообщение #{msg.Id}", $"Message #{msg.Id}");

            string dateStr = msg.LocalDate != default ? msg.LocalDate.ToString("dd.MM.yy HH:mm") : msg.Time;
            string meta = msg.DocumentSize > 0
                ? $"{FileBrowserOverlay.FormatFileSize(msg.DocumentSize)} · {dateStr}"
                : dateStr;

            var dock = new DockPanel { LastChildFill = true };

            var badgeBorder = new Border
            {
                Background = bg,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 54,
                Child = new TextBlock
                {
                    Text = badge,
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            DockPanel.SetDock(badgeBorder, Dock.Left);

            var metaBlock = new TextBlock
            {
                Text = meta,
                FontSize = AppTheme.Fs(12),
                Foreground = p.TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            DockPanel.SetDock(metaBlock, Dock.Right);

            var textBlock = new TextBlock
            {
                Text = title,
                FontSize = AppTheme.Fs(14),
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };

            dock.Children.Add(badgeBorder);
            dock.Children.Add(metaBlock);
            dock.Children.Add(textBlock);

            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8),
                Child = dock,
            };
            rowBorders.Add(row);
            listPanel.Children.Add(row);
        }

        if (hasMore)
        {
            var moreRow = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9),
                Child = new TextBlock
                {
                    Text = Loc.T("Загрузить ещё...", "Load more..."),
                    FontSize = AppTheme.Fs(14),
                    FontWeight = FontWeight.SemiBold,
                    Foreground = p.Accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            rowBorders.Add(moreRow);
            listPanel.Children.Add(moreRow);
        }

        selectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, rowBorders.Count - 1));
        UpdateSelectionVisuals();
    }

    void UpdateTabVisuals()
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < 5; i++)
        {
            bool active = i == (int)activeTab;
            tabBorders[i].Background = active ? p.Accent : p.FieldBg;
            tabBorders[i].BorderBrush = active ? p.Accent : p.BorderSubtle;
            tabLabels[i].Foreground = active ? Brushes.White : p.TextMuted;
        }
    }

    void UpdateSelectionVisuals()
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < rowBorders.Count; i++)
        {
            bool selected = i == selectedIndex;
            rowBorders[i].Background = selected ? p.FieldFocusedBg : p.FieldBg;
            rowBorders[i].BorderBrush = selected ? p.Accent : p.BorderSubtle;
            rowBorders[i].BorderThickness = selected ? SelectedBorderThickness : NormalBorderThickness;
        }
    }
}
