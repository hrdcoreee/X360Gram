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
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace X360Gram;

sealed class MediaPickerOverlay : Border
{
    enum PickerTab { Emoji, Stickers, Gif }

    const int MaxPickerBitmaps = 20;
    const int EmojiCols = 6;
    const int StickerCols = 5;
    const int GifCols = 4;

    static readonly IBrush ScrimBrush = new SolidColorBrush(Color.FromArgb(0xB4, 0x08, 0x0D, 0x14));
    static readonly Thickness SelectedBorderThickness = new(2);

    readonly Border card = new()
    {
        Width = 880,
        Height = 560,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(20, 16),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly Border[] tabBorders = new Border[3];
    readonly TextBlock[] tabLabels = new TextBlock[3];
    readonly TextBlock contextText = new()
    {
        FontSize = 13,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 300,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
    };

    readonly Border subBar = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(10, 6),
    };
    readonly TextBlock emojiDraftText = new()
    {
        FontSize = 14,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly HorizontalScrollBox packsScroll = new() { Height = 34 };
    readonly StackPanel packsPanel = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock gifSubBarText = new()
    {
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly DockPanel packsDock = new() { LastChildFill = true };

    readonly VerticalScrollBox gridScroll = new();
    readonly StackPanel gridRowsPanel = new() { Spacing = 8, Margin = new Thickness(0, 4, 8, 8) };
    readonly TextBlock statusLabel = new()
    {
        FontSize = 15,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(24),
        IsVisible = false,
    };
    readonly ButtonLegend legend = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        FontSize = 13,
    };

    TelegramService? service;
    Func<string, int, CancellationToken, Task<Bitmap?>>? decodeBitmapAsync;
    Action<string>? onSendEmoji;
    Action<long>? onSendDocument;
    Action<string>? onComposeWithText;
    Action? onClosed;

    PickerTab activeTab = PickerTab.Emoji;
    int selectedIndex;
    int currentCols = EmojiCols;

    readonly List<Border> cellBorders = new();
    readonly List<Border> packBorders = new();
    readonly List<TextBlock> packLabels = new();
    readonly List<EmojiEntry> draftEmojis = new();

    readonly List<StickerPackInfo> stickerPacks = new();
    int selectedPackIndex;
    readonly List<PickerMediaItem> activeMediaItems = new();
    readonly Dictionary<long, (Image Img, TextBlock Fallback)> mediaTargets = new();
    readonly Dictionary<long, Bitmap> pickerBitmaps = new();
    readonly LinkedList<long> pickerBitmapOrder = new();
    readonly HashSet<long> thumbsInFlight = new();
    CancellationTokenSource? loadCts;
    int loadSeq;

    public bool IsOpen => IsVisible;

    public MediaPickerOverlay()
    {
        Background = ScrimBrush;
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var tabsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Control lbGlyph = ButtonGlyph.Make(GamePadButton.LeftShoulder, 18);
        lbGlyph.VerticalAlignment = VerticalAlignment.Center;
        tabsRow.Children.Add(lbGlyph);

        for (int i = 0; i < 3; i++)
        {
            var lbl = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var tab = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 6),
                Child = lbl,
            };
            tabLabels[i] = lbl;
            tabBorders[i] = tab;
            tabsRow.Children.Add(tab);
        }

        Control rbGlyph = ButtonGlyph.Make(GamePadButton.RightShoulder, 18);
        rbGlyph.VerticalAlignment = VerticalAlignment.Center;
        tabsRow.Children.Add(rbGlyph);

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(tabsRow, Dock.Left);
        headerDock.Children.Add(tabsRow);
        headerDock.Children.Add(contextText);

        Control ltGlyph = ButtonGlyph.Make("LT", 16);
        ltGlyph.VerticalAlignment = VerticalAlignment.Center;
        ltGlyph.Margin = new Thickness(0, 0, 6, 0);
        Control rtGlyph = ButtonGlyph.Make("RT", 16);
        rtGlyph.VerticalAlignment = VerticalAlignment.Center;
        rtGlyph.Margin = new Thickness(6, 0, 0, 0);
        packsScroll.Content = packsPanel;
        DockPanel.SetDock(ltGlyph, Dock.Left);
        DockPanel.SetDock(rtGlyph, Dock.Right);
        packsDock.Children.Add(ltGlyph);
        packsDock.Children.Add(rtGlyph);
        packsDock.Children.Add(packsScroll);

        gridScroll.Content = gridRowsPanel;
        var centerHost = new Grid();
        centerHost.Children.Add(gridScroll);
        centerHost.Children.Add(statusLabel);

        var mainLayout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
            RowSpacing = 10,
        };
        Grid.SetRow(headerDock, 0);
        Grid.SetRow(subBar, 1);
        Grid.SetRow(centerHost, 2);
        Grid.SetRow(legend, 3);
        mainLayout.Children.Add(headerDock);
        mainLayout.Children.Add(subBar);
        mainLayout.Children.Add(centerHost);
        mainLayout.Children.Add(legend);

        card.Child = mainLayout;
        Child = card;

        ApplyTheme();
        ApplyLanguage();
    }

    public void Configure(TelegramService telegramService, Func<string, int, CancellationToken, Task<Bitmap?>> decodeBitmap)
    {
        service = telegramService;
        decodeBitmapAsync = decodeBitmap;
    }

    public void Open(
        string contextTitle,
        Action<string> sendEmoji,
        Action<long> sendDocument,
        Action<string> composeWithText,
        Action closed)
    {
        onSendEmoji = sendEmoji;
        onSendDocument = sendDocument;
        onComposeWithText = composeWithText;
        onClosed = closed;

        contextText.Text = contextTitle;
        draftEmojis.Clear();
        stickerPacks.Clear();
        selectedPackIndex = 0;
        activeTab = PickerTab.Emoji;
        selectedIndex = 0;

        IsVisible = true;
        ApplyTheme();
        ApplyLanguage();
        ShowTab(PickerTab.Emoji);
    }

    public void Close()
    {
        if (!IsVisible)
            return;

        CancelLoads();
        DisposeAllPickerBitmaps();
        cellBorders.Clear();
        gridRowsPanel.Children.Clear();
        activeMediaItems.Clear();
        draftEmojis.Clear();
        IsVisible = false;

        Action? closed = onClosed;
        onSendEmoji = null;
        onSendDocument = null;
        onComposeWithText = null;
        onClosed = null;
        closed?.Invoke();
    }

    public void ApplyTheme()
    {
        ThemePalette p = AppTheme.Current;
        card.Background = p.BgPanel;
        card.BorderBrush = p.BorderSubtle;
        card.BorderThickness = new Thickness(1.5);
        subBar.Background = p.BgRoot;
        contextText.Foreground = p.TextMuted;
        emojiDraftText.Foreground = Brushes.White;
        gifSubBarText.Foreground = p.TextMuted;
        statusLabel.Foreground = p.TextMuted;
        UpdateTabVisuals();
        UpdatePackVisuals();
        HighlightSelectedCell();
    }

    public void ApplyLanguage()
    {
        tabLabels[0].Text = Loc.T("Эмодзи", "Emoji");
        tabLabels[1].Text = Loc.T("Стикеры", "Stickers");
        tabLabels[2].Text = "GIF";
        UpdateEmojiDraftText();
        UpdateLegend();
    }

    public void SmoothScrollBy(double delta)
    {
        if (!IsVisible)
            return;
        gridScroll.SmoothScrollBy(delta);
        if (activeTab != PickerTab.Emoji)
            QueueVisibleThumbsAround(selectedIndex);
    }

    public bool HandleTrigger(GamePadSide side)
    {
        if (!IsVisible || activeTab != PickerTab.Stickers || stickerPacks.Count <= 1)
            return IsVisible;

        int delta = side == GamePadSide.Right ? 1 : -1;
        int next = (selectedPackIndex + delta + stickerPacks.Count) % stickerPacks.Count;
        if (next != selectedPackIndex)
        {
            selectedPackIndex = next;
            UpdatePackVisuals();
            if (selectedPackIndex < packBorders.Count)
                packsScroll.EnsureChildVisible(packBorders[selectedPackIndex], 12);
            _ = LoadSelectedStickerPackAsync();
        }
        return true;
    }

    public bool HandleButton(GamePadButton button)
    {
        if (!IsVisible)
            return false;

        switch (button)
        {
            case GamePadButton.B:
                Close();
                return true;

            case GamePadButton.LeftShoulder:
                ShowTab((PickerTab)(((int)activeTab + 2) % 3));
                return true;

            case GamePadButton.RightShoulder:
                ShowTab((PickerTab)(((int)activeTab + 1) % 3));
                return true;

            case GamePadButton.DPadLeft:
                MoveSelection(-1);
                return true;

            case GamePadButton.DPadRight:
                MoveSelection(+1);
                return true;

            case GamePadButton.DPadUp:
                MoveSelection(-currentCols);
                return true;

            case GamePadButton.DPadDown:
                MoveSelection(+currentCols);
                return true;

            case GamePadButton.A:
                HandleAccept();
                return true;

            case GamePadButton.Y:
                if (activeTab == PickerTab.Emoji && selectedIndex >= 0 && selectedIndex < EmojiCatalog.All.Length)
                {
                    EmojiEntry entry = EmojiCatalog.All[selectedIndex];
                    string unicode = entry.Unicode;
                    Action<string>? send = onSendEmoji;
                    Close();
                    send?.Invoke(unicode);
                    return true;
                }
                if (activeTab == PickerTab.Stickers)
                {
                    _ = HandleTrigger(GamePadSide.Right);
                    return true;
                }
                return true;

            case GamePadButton.X:
                if (activeTab == PickerTab.Emoji)
                {
                    string draft = BuildDraftUnicode();
                    if (!string.IsNullOrEmpty(draft))
                    {
                        Action<string>? compose = onComposeWithText;
                        Close();
                        compose?.Invoke(draft);
                    }
                    else
                    {
                        draftEmojis.Clear();
                        UpdateEmojiDraftText();
                    }
                }
                return true;

            case GamePadButton.Start:
                if (activeTab == PickerTab.Emoji)
                {
                    string draft = BuildDraftUnicode();
                    if (!string.IsNullOrEmpty(draft))
                    {
                        Action<string>? send = onSendEmoji;
                        Close();
                        send?.Invoke(draft);
                    }
                }
                return true;
        }

        return true;
    }

    void ShowTab(PickerTab tab)
    {
        CancelLoads();
        DisposeAllPickerBitmaps();
        activeTab = tab;
        selectedIndex = 0;
        cellBorders.Clear();
        gridRowsPanel.Children.Clear();
        activeMediaItems.Clear();
        statusLabel.IsVisible = false;
        gridScroll.ScrollToTop();

        UpdateTabVisuals();

        switch (tab)
        {
            case PickerTab.Emoji:
                currentCols = EmojiCols;
                subBar.Child = emojiDraftText;
                UpdateEmojiDraftText();
                BuildEmojiGrid();
                break;

            case PickerTab.Stickers:
                currentCols = StickerCols;
                subBar.Child = packsDock;
                _ = LoadStickersTabAsync();
                break;

            case PickerTab.Gif:
                currentCols = GifCols;
                subBar.Child = gifSubBarText;
                gifSubBarText.Text = Loc.T("Сохранённые GIF", "Saved GIFs");
                _ = LoadGifsTabAsync();
                break;
        }

        UpdateLegend();
    }

    void UpdateTabVisuals()
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < 3; i++)
        {
            bool active = (int)activeTab == i;
            tabBorders[i].Background = active ? p.Accent : p.BgRoot;
            tabLabels[i].Foreground = active ? Brushes.White : p.TextMuted;
        }
    }

    void UpdatePackVisuals()
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < packBorders.Count; i++)
        {
            bool active = i == selectedPackIndex;
            packBorders[i].Background = active ? p.BgSelected : p.BgPanel;
            packBorders[i].BorderBrush = active ? p.Accent : p.BorderSubtle;
            packBorders[i].BorderThickness = new Thickness(1);
            packLabels[i].Foreground = active ? Brushes.White : p.TextMuted;
        }
    }

    void UpdateEmojiDraftText()
    {
        if (draftEmojis.Count == 0)
        {
            emojiDraftText.Text = Loc.T(
                "A — добавить в черновик   Y — отправить сразу",
                "A — add to draft   Y — send immediately");
            emojiDraftText.Foreground = AppTheme.Current.TextMuted;
            return;
        }

        var parts = new string[draftEmojis.Count];
        for (int i = 0; i < draftEmojis.Count; i++)
            parts[i] = $"[{draftEmojis[i].Label}]";
        emojiDraftText.Text = Loc.T("Выбрано: ", "Selected: ") + string.Join(" ", parts);
        emojiDraftText.Foreground = Brushes.White;
    }

    string BuildDraftUnicode()
    {
        if (draftEmojis.Count == 0)
            return "";
        var sb = new System.Text.StringBuilder(draftEmojis.Count * 3);
        for (int i = 0; i < draftEmojis.Count; i++)
            sb.Append(draftEmojis[i].Unicode);
        return sb.ToString();
    }

    void UpdateLegend()
    {
        legend.Text = activeTab switch
        {
            PickerTab.Emoji => draftEmojis.Count > 0
                ? Loc.T(
                    "A Добавить   Y Сразу   START Отправить   X +Текст   LB RB Вкладка   B Закрыть",
                    "A Add   Y Send now   START Send   X +Text   LB RB Tab   B Close")
                : Loc.T(
                    "A Добавить   Y Отправить сразу   LB RB Вкладка   B Закрыть",
                    "A Add   Y Send now   LB RB Tab   B Close"),
            PickerTab.Stickers => Loc.T(
                "A Отправить   LT RT Набор   LB RB Вкладка   B Закрыть",
                "A Send   LT RT Pack   LB RB Tab   B Close"),
            _ => Loc.T(
                "A Отправить   LB RB Вкладка   B Закрыть",
                "A Send   LB RB Tab   B Close"),
        };
    }

    void BuildEmojiGrid()
    {
        ThemePalette p = AppTheme.Current;
        EmojiEntry[] items = EmojiCatalog.All;
        int cellWidth = 130;

        StackPanel? row = null;
        for (int i = 0; i < items.Length; i++)
        {
            if (i % EmojiCols == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                gridRowsPanel.Children.Add(row);
            }

            EmojiEntry entry = items[i];
            var badgeCircle = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(22),
                Background = Color.TryParse(entry.AccentHex, out Color ac)
                    ? new SolidColorBrush(ac)
                    : p.Accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock
                {
                    Text = entry.Badge,
                    FontSize = entry.Badge.Length >= 4 ? 11 : 14,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            var cell = new Border
            {
                Width = cellWidth,
                Height = 86,
                CornerRadius = new CornerRadius(10),
                Background = p.BgRoot,
                BorderBrush = Brushes.Transparent,
                BorderThickness = SelectedBorderThickness,
                Padding = new Thickness(6, 8),
                Child = new StackPanel
                {
                    Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        badgeCircle,
                        new TextBlock
                        {
                            Text = entry.Label,
                            FontSize = 11,
                            Foreground = Brushes.Gainsboro,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            MaxWidth = cellWidth - 14,
                        },
                    },
                },
            };

            cellBorders.Add(cell);
            row!.Children.Add(cell);
        }

        selectedIndex = 0;
        HighlightSelectedCell();
    }

    async Task LoadStickersTabAsync()
    {
        if (service is null)
            return;

        int seq = ++loadSeq;
        ShowStatus(Loc.T("Загрузка наборов стикеров...", "Loading sticker packs..."));

        if (stickerPacks.Count == 0)
        {
            List<StickerPackInfo> loaded = await service.GetInstalledStickerPacksAsync();
            if (seq != loadSeq || !IsVisible || activeTab != PickerTab.Stickers)
                return;
            stickerPacks.AddRange(loaded);
            selectedPackIndex = 0;
            RebuildPackTabs();
        }

        await LoadSelectedStickerPackAsync();
    }

    void RebuildPackTabs()
    {
        packsPanel.Children.Clear();
        packBorders.Clear();
        packLabels.Clear();

        for (int i = 0; i < stickerPacks.Count; i++)
        {
            var lbl = new TextBlock
            {
                Text = stickerPacks[i].Title,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4),
                Child = lbl,
            };
            packBorders.Add(pill);
            packLabels.Add(lbl);
            packsPanel.Children.Add(pill);
        }
        UpdatePackVisuals();
    }

    async Task LoadSelectedStickerPackAsync()
    {
        if (service is null || stickerPacks.Count == 0)
            return;

        CancelLoads();
        DisposeAllPickerBitmaps();
        cellBorders.Clear();
        gridRowsPanel.Children.Clear();
        activeMediaItems.Clear();
        selectedIndex = 0;
        gridScroll.ScrollToTop();

        int seq = ++loadSeq;
        StickerPackInfo pack = stickerPacks[Math.Clamp(selectedPackIndex, 0, stickerPacks.Count - 1)];
        ShowStatus(Loc.T($"Загрузка: {pack.Title}...", $"Loading: {pack.Title}..."));

        loadCts = new CancellationTokenSource();
        CancellationToken ct = loadCts.Token;

        List<PickerMediaItem> items = pack.IsRecent
            ? await service.GetRecentStickersAsync(ct)
            : await service.GetStickerPackItemsAsync(pack.Id, pack.AccessHash, ct);

        if (seq != loadSeq || ct.IsCancellationRequested || !IsVisible || activeTab != PickerTab.Stickers)
            return;

        if (items.Count == 0)
        {
            ShowStatus(pack.IsRecent
                ? Loc.T("Недавних стикеров пока нет. Жми RT для наборов.", "No recent stickers yet. Press RT for packs.")
                : Loc.T("В этом наборе нет стикеров.", "No stickers in this pack."));
            return;
        }

        statusLabel.IsVisible = false;
        activeMediaItems.AddRange(items);
        BuildMediaGrid(items, isGif: false);
        QueueVisibleThumbsAround(0);
    }

    async Task LoadGifsTabAsync()
    {
        if (service is null)
            return;

        CancelLoads();
        DisposeAllPickerBitmaps();
        cellBorders.Clear();
        gridRowsPanel.Children.Clear();
        activeMediaItems.Clear();
        selectedIndex = 0;
        gridScroll.ScrollToTop();

        int seq = ++loadSeq;
        ShowStatus(Loc.T("Загрузка сохранённых GIF...", "Loading saved GIFs..."));
        loadCts = new CancellationTokenSource();
        CancellationToken ct = loadCts.Token;

        List<PickerMediaItem> items = await service.GetSavedGifsAsync(ct);
        if (seq != loadSeq || ct.IsCancellationRequested || !IsVisible || activeTab != PickerTab.Gif)
            return;

        gifSubBarText.Text = Loc.T($"Сохранённые GIF ({items.Count})", $"Saved GIFs ({items.Count})");
        if (items.Count == 0)
        {
            ShowStatus(Loc.T("У вас пока нет сохранённых GIF.", "You have no saved GIFs yet."));
            return;
        }

        statusLabel.IsVisible = false;
        activeMediaItems.AddRange(items);
        BuildMediaGrid(items, isGif: true);
        QueueVisibleThumbsAround(0);
    }

    void BuildMediaGrid(List<PickerMediaItem> items, bool isGif)
    {
        ThemePalette p = AppTheme.Current;
        int cols = isGif ? GifCols : StickerCols;
        int cellW = isGif ? 198 : 156;
        int cellH = isGif ? 132 : 126;

        StackPanel? row = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (i % cols == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                gridRowsPanel.Children.Add(row);
            }

            PickerMediaItem item = items[i];
            var img = new Image
            {
                Stretch = isGif ? Stretch.UniformToFill : Stretch.Uniform,
                Width = isGif ? cellW - 8 : 96,
                Height = isGif ? cellH - 8 : 96,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var fallback = new TextBlock
            {
                Text = isGif
                    ? "GIF"
                    : (string.IsNullOrWhiteSpace(item.AltLabel) ? Loc.T("Стикер", "Sticker") : item.AltLabel),
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = p.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = cellW - 18,
            };

            var holder = new Grid { ClipToBounds = true };
            holder.Children.Add(fallback);
            holder.Children.Add(img);

            if (isGif || item.IsAnimatedSticker)
            {
                var badge = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x0B, 0x12, 0x1B)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(4),
                    Child = new TextBlock
                    {
                        Text = isGif ? "GIF" : "ANIM",
                        FontSize = 10,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                    },
                };
                holder.Children.Add(badge);
            }

            mediaTargets[item.DocumentId] = (img, fallback);

            var cell = new Border
            {
                Width = cellW,
                Height = cellH,
                CornerRadius = new CornerRadius(10),
                Background = p.BgRoot,
                BorderBrush = Brushes.Transparent,
                BorderThickness = SelectedBorderThickness,
                Padding = new Thickness(4),
                ClipToBounds = true,
                Child = holder,
            };

            cellBorders.Add(cell);
            row!.Children.Add(cell);
        }

        selectedIndex = 0;
        HighlightSelectedCell();
    }

    void QueueVisibleThumbsAround(int centerIndex)
    {
        if (service is null || decodeBitmapAsync is null || loadCts is null || activeMediaItems.Count == 0)
            return;

        int cols = currentCols;
        int centerRow = Math.Clamp(centerIndex, 0, activeMediaItems.Count - 1) / cols;
        int minIdx = Math.Max(0, (centerRow - 1) * cols);
        int maxIdx = Math.Min(activeMediaItems.Count - 1, (centerRow + 3) * cols - 1);
        int targetWidth = activeTab == PickerTab.Gif ? 120 : 96;
        CancellationToken ct = loadCts.Token;

        for (int i = minIdx; i <= maxIdx; i++)
        {
            long docId = activeMediaItems[i].DocumentId;
            if (pickerBitmaps.TryGetValue(docId, out Bitmap? cached))
            {
                if (mediaTargets.TryGetValue(docId, out var t))
                {
                    t.Img.Source = cached;
                    t.Fallback.IsVisible = false;
                }
                continue;
            }

            if (thumbsInFlight.Add(docId))
                _ = LoadPickerThumbAsync(docId, targetWidth, ct);
        }
    }

    async Task LoadPickerThumbAsync(long docId, int targetWidth, CancellationToken ct)
    {
        try
        {
            if (service is null || decodeBitmapAsync is null)
                return;

            string? path = await service.DownloadPickerThumbFileAsync(docId, ct);
            if (ct.IsCancellationRequested || string.IsNullOrEmpty(path))
                return;

            Bitmap? bmp = await decodeBitmapAsync(path, targetWidth, ct);
            if (bmp is null)
                return;

            if (ct.IsCancellationRequested)
            {
                bmp.Dispose();
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested || !IsVisible)
                {
                    bmp.Dispose();
                    return;
                }

                Bitmap stored = CachePickerBitmap(docId, bmp);
                if (mediaTargets.TryGetValue(docId, out var target))
                {
                    target.Img.Source = stored;
                    target.Fallback.IsVisible = false;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            thumbsInFlight.Remove(docId);
        }
    }

    Bitmap CachePickerBitmap(long docId, Bitmap bitmap)
    {
        if (pickerBitmaps.TryGetValue(docId, out Bitmap? existing))
        {
            if (!ReferenceEquals(existing, bitmap))
                bitmap.Dispose();
            pickerBitmapOrder.Remove(docId);
            pickerBitmapOrder.AddLast(docId);
            return existing;
        }

        pickerBitmaps[docId] = bitmap;
        pickerBitmapOrder.AddLast(docId);

        LinkedListNode<long>? node = pickerBitmapOrder.First;
        int centerRow = activeMediaItems.Count > 0 ? Math.Clamp(selectedIndex, 0, activeMediaItems.Count - 1) / currentCols : 0;
        while (node is not null && pickerBitmapOrder.Count > MaxPickerBitmaps)
        {
            LinkedListNode<long>? next = node.Next;
            long oldId = node.Value;
            int idx = activeMediaItems.FindIndex(m => m.DocumentId == oldId);
            int rowDist = idx >= 0 ? Math.Abs((idx / currentCols) - centerRow) : 99;
            if (rowDist >= 2)
            {
                pickerBitmapOrder.Remove(node);
                if (mediaTargets.TryGetValue(oldId, out var t))
                {
                    t.Img.Source = null;
                    t.Fallback.IsVisible = true;
                }
                if (pickerBitmaps.Remove(oldId, out Bitmap? oldBmp))
                    oldBmp.Dispose();
            }
            node = next;
        }

        return bitmap;
    }

    void DisposeAllPickerBitmaps()
    {
        foreach (var target in mediaTargets.Values)
            target.Img.Source = null;
        mediaTargets.Clear();

        foreach (Bitmap bmp in pickerBitmaps.Values)
            bmp.Dispose();
        pickerBitmaps.Clear();
        pickerBitmapOrder.Clear();
        thumbsInFlight.Clear();
    }

    void CancelLoads()
    {
        loadSeq++;
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
    }

    void ShowStatus(string text)
    {
        statusLabel.Text = text;
        statusLabel.IsVisible = true;
    }

    void MoveSelection(int delta)
    {
        if (cellBorders.Count == 0)
            return;

        selectedIndex = Math.Clamp(selectedIndex + delta, 0, cellBorders.Count - 1);
        HighlightSelectedCell();
        gridScroll.EnsureChildVisible(cellBorders[selectedIndex], 14);
        if (activeTab != PickerTab.Emoji)
            QueueVisibleThumbsAround(selectedIndex);
    }

    void HighlightSelectedCell()
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < cellBorders.Count; i++)
        {
            bool selected = i == selectedIndex;
            cellBorders[i].BorderBrush = selected ? p.Accent : Brushes.Transparent;
            cellBorders[i].Background = selected ? p.BgSelectedUnfocused : p.BgRoot;
        }
    }

    void HandleAccept()
    {
        if (activeTab == PickerTab.Emoji)
        {
            if (selectedIndex < 0 || selectedIndex >= EmojiCatalog.All.Length)
                return;
            if (draftEmojis.Count < 8)
            {
                draftEmojis.Add(EmojiCatalog.All[selectedIndex]);
                UpdateEmojiDraftText();
                UpdateLegend();
            }
            return;
        }

        if (selectedIndex < 0 || selectedIndex >= activeMediaItems.Count)
            return;

        long docId = activeMediaItems[selectedIndex].DocumentId;
        Action<long>? sendDoc = onSendDocument;
        Close();
        sendDoc?.Invoke(docId);
    }
}
