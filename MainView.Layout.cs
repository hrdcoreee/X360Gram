using Adk360.Controls;
using Adk360.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace X360Gram;

partial class MainView
{
    readonly Border appIconCircle = new()
    {
        Width = 28,
        Height = 28,
        CornerRadius = new CornerRadius(14),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0),
        Child = CreatePaperPlaneIcon(18),
    };
    readonly TextBlock appTitleText = new()
    {
        Text = "X360Gram",
        FontSize = 21,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0),
    };
    readonly TextBlock searchBadgeText = new() { FontSize = 13, Foreground = Brushes.White, Text = "" };
    readonly Border searchBadge = new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(9, 3),
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    readonly TextBlock statusText = new()
    {
        FontSize = 14,
        VerticalAlignment = VerticalAlignment.Center,
        Text = "",
    };

    readonly StackPanel foldersPanel = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly HorizontalScrollBox foldersScroll = new();
    readonly Border foldersBar = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(6, 2),
        Margin = new Thickness(14, 0),
        Background = Brushes.Transparent,
        VerticalAlignment = VerticalAlignment.Center,
        ClipToBounds = true,
    };

    readonly Border chatsFocusBar = new() { Height = 2 };
    readonly TileGrid chatListGrid = new()
    {
        Direction = ScrollDirection.Vertical,
        Lines = 1,
        TileWidth = 0,
        TileHeight = 70,
        Spacing = 3,
        LeadTiles = 1,
        ShowsSelectionUnfocused = true,
        EmptyText = "В этой папке нет чатов",
    };
    readonly Border chatsContainer = new()
    {
        CornerRadius = new CornerRadius(10),
        ClipToBounds = true,
    };

    readonly TextBlock chatHeaderInitials = new()
    {
        FontSize = 16,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Text = "",
    };
    readonly Border chatHeaderAvatar = new()
    {
        Width = 42,
        Height = 42,
        CornerRadius = new CornerRadius(21),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 12, 0),
    };
    readonly TextBlock chatHeaderTitle = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
    readonly TextBlock chatHeaderSubtitle = new() { FontSize = 14, Text = "" };
    readonly Border messagesFocusBar = new() { Height = 2 };
    readonly Border chatHeaderBorder = new() { Padding = new Thickness(16, 9) };

    readonly Border pinnedAccentBar = new()
    {
        Width = 3,
        CornerRadius = new CornerRadius(1.5),
        Margin = new Thickness(0, 1, 10, 1),
    };
    readonly TextBlock pinnedBarLabel = new()
    {
        Text = "Закреплено",
        FontSize = 11,
        FontWeight = FontWeight.Bold,
    };
    readonly TextBlock pinnedBarText = new()
    {
        FontSize = 13,
        Foreground = Brushes.Gainsboro,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };
    readonly Border pinnedBar = new()
    {
        Padding = new Thickness(16, 5),
        IsVisible = false,
    };

    readonly TextBlock voiceBarTitle = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    readonly TextBlock voiceBarTime = new()
    {
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0),
        Text = "0:00",
    };
    readonly Border voiceBarFill = new()
    {
        Height = 3,
        CornerRadius = new CornerRadius(1.5),
        HorizontalAlignment = HorizontalAlignment.Left,
        Width = 0,
    };
    readonly Border voiceBarTrack = new()
    {
        Height = 3,
        CornerRadius = new CornerRadius(1.5),
        Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
        Width = 180,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(14, 0, 0, 0),
    };
    readonly Border voicePlayerBar = new()
    {
        Padding = new Thickness(16, 7),
        IsVisible = false,
    };

    readonly TextBlock loadingOlderBanner = new()
    {
        Text = "Загрузка старых сообщений...",
        FontSize = 14,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 4, 0, 6),
        IsVisible = false,
    };
    readonly StackPanel messagesPanel = new() { Spacing = 0, Margin = new Thickness(12, 8, 20, 12) };
    readonly VerticalScrollBox messagesScroll = new();
    readonly TextBlock jumpToBottomText = new()
    {
        FontSize = 13,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border jumpToBottomPill = new()
    {
        CornerRadius = new CornerRadius(18),
        Padding = new Thickness(12, 7),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 18, 14),
        IsVisible = false,
    };
    readonly Image chatWallpaperImage = new()
    {
        Stretch = Stretch.UniformToFill,
        IsVisible = false,
    };
    readonly Border chatWallpaperScrim = new()
    {
        IsVisible = false,
    };
    readonly Grid messagesViewportGrid = new();
    readonly Border messagesContainer = new()
    {
        CornerRadius = new CornerRadius(10),
        ClipToBounds = true,
    };

    readonly Border composeInputPill = new()
    {
        CornerRadius = new CornerRadius(18),
        Padding = new Thickness(14, 8),
    };
    readonly TextBlock composeAttachHintText = new()
    {
        Text = "Файл",
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock composeMediaHintText = new()
    {
        Text = "Стикеры · GIF · Эмодзи",
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border composeBar = new() { Padding = new Thickness(14, 8) };
    readonly TextBlock joinChannelText = new()
    {
        Text = "Вступить в канал / группу",
        FontSize = 15,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border joinChannelPill = new()
    {
        CornerRadius = new CornerRadius(18),
        Padding = new Thickness(18, 9),
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    readonly Border joinChannelBar = new()
    {
        Padding = new Thickness(14, 8),
        IsVisible = false,
    };

    readonly Grid chatsScreen = new()
    {
        Margin = new Thickness(14, 8),
        RowDefinitions = new RowDefinitions("*"),
        ColumnDefinitions = new ColumnDefinitions("366,10,*"),
    };

    // --- Auth Wizard ---
    readonly Border authProxyDot = new()
    {
        Width = 8,
        Height = 8,
        CornerRadius = new CornerRadius(4),
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock authProxyText = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border authProxyChip = new()
    {
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(12, 6),
        BorderThickness = new Thickness(1),
    };
    readonly TextBlock authLangText = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border authLangChip = new()
    {
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(12, 6),
        BorderThickness = new Thickness(1),
    };
    readonly TextBlock composeHintText = new()
    {
        FontSize = 15,
        Foreground = Brushes.Gainsboro,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock proxyTitleText = new()
    {
        FontSize = 22,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
    };
    readonly ButtonLegend proxyModalLegend = new()
    {
        GlyphSize = 20,
        FontSize = 15,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 6, 0, 0),
    };
    readonly ButtonLegend actionModalLegend = new()
    {
        GlyphSize = 20,
        FontSize = 14,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 10, 0, 0),
    };
    readonly ButtonLegend profileModalLegend = new()
    {
        GlyphSize = 20,
        FontSize = 14,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    readonly Border authEmblemCircle = new()
    {
        Width = 52,
        Height = 52,
        CornerRadius = new CornerRadius(26),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 16, 0),
        Child = CreatePaperPlaneIcon(28),
    };
    readonly TextBlock authStepTitle = new()
    {
        FontSize = 25,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
    };
    readonly TextBlock authStepSubtitle = new()
    {
        FontSize = 15,
        TextWrapping = TextWrapping.Wrap,
    };
    readonly TextBlock authErrorText = new()
    {
        FontSize = 14,
        Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB4, 0xAB)),
        TextWrapping = TextWrapping.Wrap,
    };
    readonly Border authErrorBanner = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x55, 0xB7, 0x1C, 0x1C)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x53, 0x50)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 9),
        IsVisible = false,
    };
    readonly StackPanel authBodyPanel = new() { Spacing = 10 };
    readonly TextBlock authTipText = new()
    {
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0),
    };
    readonly Border authCard = new()
    {
        Width = 740,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(32, 26),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Grid authScreen = new() { IsVisible = false };

    readonly QrCodeView qrCodeView = new() { Width = 248, Height = 248 };
    readonly TextBlock qrStatusText = new()
    {
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
    };

    // --- Android Telegram-style Settings ---
    readonly TextBlock profileAvatarInitials = new()
    {
        FontSize = 26,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Text = "?",
    };
    readonly Border profileAvatarBorder = new()
    {
        Width = 76,
        Height = 76,
        CornerRadius = new CornerRadius(38),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 20, 0),
    };
    readonly TextBlock profileNameText = new()
    {
        FontSize = 23,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
    };
    readonly TextBlock profileStatusText = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Text = "в сети",
    };
    readonly TextBlock profileMetaText = new()
    {
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
        Text = "",
    };
    readonly Border profileCard = new()
    {
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(24, 18),
        Margin = new Thickness(0, 0, 0, 14),
    };
    readonly StackPanel settingsItemsPanel = new() { Spacing = 6, Margin = new Thickness(0, 0, 12, 10) };
    readonly VerticalScrollBox settingsScroll = new();
    readonly Border settingsCard = new()
    {
        Width = 820,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(24, 20),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Stretch,
    };
    readonly Border settingsScreen = new()
    {
        Padding = new Thickness(20, 14),
        IsVisible = false,
    };

    // --- Proxy Modal ---
    readonly StackPanel proxyItemsPanel = new() { Spacing = 8 };
    readonly TextBlock proxyStatusText = new()
    {
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
        Text = "Укажите адрес SOCKS5 прокси для подключения к серверам Telegram.",
    };
    readonly Border proxyCard = new()
    {
        Width = 660,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(28, 22),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border proxyOverlay = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xDC, 0x05, 0x09, 0x0E)),
        IsVisible = false,
    };

    readonly Border topBar = new() { Padding = new Thickness(20, 9) };
    readonly Border footer = new() { Padding = new Thickness(20, 8) };
    readonly ButtonLegend footerLegend = new()
    {
        GlyphSize = 21,
        FontSize = 15,
        Foreground = Brushes.Gainsboro,
        Text = "",
    };

    readonly Grid mainGrid = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

    // --- Toast Notification ---
    readonly Border toastAccentBar = new()
    {
        Width = 4,
        CornerRadius = new CornerRadius(2),
        Margin = new Thickness(0, 2, 10, 2),
    };
    readonly TextBlock toastAvatarInitials = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border toastAvatarBorder = new()
    {
        Width = 36,
        Height = 36,
        CornerRadius = new CornerRadius(18),
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    readonly TextBlock toastTitleText = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    readonly TextBlock toastBodyText = new()
    {
        FontSize = 13,
        Foreground = Brushes.Gainsboro,
        TextWrapping = TextWrapping.Wrap,
        MaxLines = 2,
    };
    readonly Border toastOverlay = new()
    {
        MaxWidth = 380,
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(12, 10),
        Margin = new Thickness(0, 56, 20, 0),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        IsVisible = false,
    };

    // --- Action / Forward Picker Modal ---
    readonly TextBlock actionModalTitle = new()
    {
        FontSize = 21,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
    };
    readonly TextBlock actionModalSubtitle = new()
    {
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        MaxLines = 2,
    };
    readonly StackPanel actionItemsPanel = new() { Spacing = 7, Margin = new Thickness(0, 0, 10, 4) };
    readonly VerticalScrollBox actionModalScroll = new();
    readonly Border actionCard = new()
    {
        Width = 540,
        MaxHeight = 520,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(24, 20),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border actionOverlay = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xDC, 0x05, 0x09, 0x0E)),
        IsVisible = false,
    };

    // --- Peer / Chat Profile Modal ---
    readonly TextBlock peerAvatarInitials = new()
    {
        FontSize = 26,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Text = "?",
    };
    readonly Border peerAvatarBorder = new()
    {
        Width = 76,
        Height = 76,
        CornerRadius = new CornerRadius(38),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 18, 0),
    };
    readonly TextBlock peerTitleText = new()
    {
        FontSize = 22,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        TextWrapping = TextWrapping.Wrap,
    };
    readonly TextBlock peerSubtitleText = new()
    {
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
    };
    readonly TextBlock peerMetaText = new()
    {
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
    };
    readonly TextBlock peerBioText = new()
    {
        FontSize = 14,
        Foreground = Brushes.Gainsboro,
        TextWrapping = TextWrapping.Wrap,
    };
    readonly Border peerBioBorder = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 10),
        IsVisible = false,
    };
    readonly StackPanel peerActionsPanel = new() { Spacing = 8 };
    readonly Border profileModalCard = new()
    {
        Width = 620,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(26, 22),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Border profileOverlay = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xDC, 0x05, 0x09, 0x0E)),
        IsVisible = false,
    };

    readonly MediaPickerOverlay mediaPickerOverlay = new();
    readonly SharedMediaOverlay sharedMediaOverlay = new();
    readonly PhotoViewerOverlay photoViewer = new();
    readonly MediaPlayerOverlay mediaPlayerOverlay = new();
    readonly FileBrowserOverlay fileBrowserOverlay = new();
    readonly OnScreenKeyboard keyboard = new();

    void InitializeLayout()
    {
        searchBadge.Child = searchBadgeText;

        Control lbHint = ButtonGlyph.Make(GamePadButton.LeftShoulder, 22);
        lbHint.Margin = new Thickness(0, 0, 8, 0);
        lbHint.VerticalAlignment = VerticalAlignment.Center;

        Control rbHint = ButtonGlyph.Make(GamePadButton.RightShoulder, 22);
        rbHint.Margin = new Thickness(8, 0, 0, 0);
        rbHint.VerticalAlignment = VerticalAlignment.Center;

        foldersScroll.Content = foldersPanel;
        var foldersDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(lbHint, Dock.Left);
        DockPanel.SetDock(rbHint, Dock.Right);
        foldersDock.Children.Add(lbHint);
        foldersDock.Children.Add(rbHint);
        foldersDock.Children.Add(foldersScroll);
        foldersBar.Child = foldersDock;

        var leftGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var listHolder = new Border { Padding = new Thickness(6), Child = chatListGrid };
        Grid.SetRow(chatsFocusBar, 0);
        Grid.SetRow(listHolder, 1);
        leftGrid.Children.Add(chatsFocusBar);
        leftGrid.Children.Add(listHolder);
        chatsContainer.Child = leftGrid;

        messagesScroll.Content = messagesPanel;

        Control startGlyph = ButtonGlyph.Make(GamePadButton.Start, 18);
        startGlyph.VerticalAlignment = VerticalAlignment.Center;
        Control ltGlyph = ButtonGlyph.Make("LT", 18);
        ltGlyph.VerticalAlignment = VerticalAlignment.Center;
        Control rtGlyph = ButtonGlyph.Make("RT", 18);
        rtGlyph.VerticalAlignment = VerticalAlignment.Center;
        var composeLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { startGlyph, composeHintText },
        };
        var composeRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ltGlyph, composeAttachHintText, rtGlyph, composeMediaHintText },
        };
        var composeGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(composeLeft, 0);
        Grid.SetColumn(composeRight, 1);
        composeGrid.Children.Add(composeLeft);
        composeGrid.Children.Add(composeRight);
        composeInputPill.Child = composeGrid;
        composeBar.Child = composeInputPill;

        Control joinStartGlyph = ButtonGlyph.Make(GamePadButton.Start, 18);
        joinStartGlyph.VerticalAlignment = VerticalAlignment.Center;
        joinChannelPill.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { joinStartGlyph, joinChannelText },
        };
        joinChannelBar.Child = joinChannelPill;

        voiceBarTrack.Child = voiceBarFill;
        var voiceDot = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = AppTheme.Current.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        var voiceDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(voiceDot, Dock.Left);
        DockPanel.SetDock(voiceBarTime, Dock.Right);
        DockPanel.SetDock(voiceBarTrack, Dock.Right);
        voiceDock.Children.Add(voiceDot);
        voiceDock.Children.Add(voiceBarTime);
        voiceDock.Children.Add(voiceBarTrack);
        voiceDock.Children.Add(voiceBarTitle);
        voicePlayerBar.Child = voiceDock;

        chatHeaderAvatar.Child = chatHeaderInitials;
        var chatHeaderText = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { chatHeaderTitle, chatHeaderSubtitle },
        };
        var chatHeaderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(chatHeaderAvatar, 0);
        Grid.SetColumn(chatHeaderText, 1);
        chatHeaderRow.Children.Add(chatHeaderAvatar);
        chatHeaderRow.Children.Add(chatHeaderText);
        chatHeaderBorder.Child = chatHeaderRow;

        var pinnedGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var pinnedStack = new StackPanel
        {
            Spacing = 1,
            Children = { pinnedBarLabel, pinnedBarText },
        };
        Grid.SetColumn(pinnedAccentBar, 0);
        Grid.SetColumn(pinnedStack, 1);
        pinnedGrid.Children.Add(pinnedAccentBar);
        pinnedGrid.Children.Add(pinnedStack);
        pinnedBar.Child = pinnedGrid;

        jumpToBottomPill.Child = jumpToBottomText;
        messagesViewportGrid.Children.Add(chatWallpaperImage);
        messagesViewportGrid.Children.Add(chatWallpaperScrim);
        messagesViewportGrid.Children.Add(messagesScroll);
        messagesViewportGrid.Children.Add(jumpToBottomPill);

        var bottomBarHost = new Grid();
        bottomBarHost.Children.Add(composeBar);
        bottomBarHost.Children.Add(joinChannelBar);

        var rightGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto") };
        Grid.SetRow(messagesFocusBar, 0);
        Grid.SetRow(chatHeaderBorder, 1);
        Grid.SetRow(pinnedBar, 2);
        Grid.SetRow(voicePlayerBar, 3);
        Grid.SetRow(messagesViewportGrid, 4);
        Grid.SetRow(bottomBarHost, 5);
        rightGrid.Children.Add(messagesFocusBar);
        rightGrid.Children.Add(chatHeaderBorder);
        rightGrid.Children.Add(pinnedBar);
        rightGrid.Children.Add(voicePlayerBar);
        rightGrid.Children.Add(messagesViewportGrid);
        rightGrid.Children.Add(bottomBarHost);
        messagesContainer.Child = rightGrid;

        Grid.SetRow(chatsContainer, 0);
        Grid.SetColumn(chatsContainer, 0);
        Grid.SetRow(messagesContainer, 0);
        Grid.SetColumn(messagesContainer, 2);
        chatsScreen.Children.Add(chatsContainer);
        chatsScreen.Children.Add(messagesContainer);

        // Build Auth Wizard screen
        Control proxyBtnGlyph = ButtonGlyph.Make(GamePadButton.Y, 18);
        proxyBtnGlyph.VerticalAlignment = VerticalAlignment.Center;
        authProxyChip.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { proxyBtnGlyph, authProxyDot, authProxyText },
        };

        authErrorBanner.Child = authErrorText;
        var authHeaderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var authHeaderStack = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { authStepTitle, authStepSubtitle },
        };
        Grid.SetColumn(authEmblemCircle, 0);
        Grid.SetColumn(authHeaderStack, 1);
        authHeaderRow.Children.Add(authEmblemCircle);
        authHeaderRow.Children.Add(authHeaderStack);

        authCard.Child = new StackPanel
        {
            Spacing = 16,
            Children = { authHeaderRow, authErrorBanner, authBodyPanel, authTipText },
        };

        Control langBtnGlyph = ButtonGlyph.Make(GamePadButton.X, 18);
        langBtnGlyph.VerticalAlignment = VerticalAlignment.Center;
        authLangChip.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { langBtnGlyph, authLangText },
        };

        var authTopChips = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 22, 0),
            Children = { authLangChip, authProxyChip },
        };

        authScreen.Children.Add(authCard);
        authScreen.Children.Add(authTopChips);

        // Build Android-style Settings screen
        profileAvatarBorder.Child = profileAvatarInitials;
        var profileTextStack = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { profileNameText, profileStatusText, profileMetaText },
        };
        var profileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(profileAvatarBorder, 0);
        Grid.SetColumn(profileTextStack, 1);
        profileRow.Children.Add(profileAvatarBorder);
        profileRow.Children.Add(profileTextStack);
        profileCard.Child = profileRow;

        settingsScroll.Content = settingsItemsPanel;
        var settingsGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(profileCard, 0);
        Grid.SetRow(settingsScroll, 1);
        settingsGrid.Children.Add(profileCard);
        settingsGrid.Children.Add(settingsScroll);
        settingsCard.Child = settingsGrid;
        settingsScreen.Child = settingsCard;

        // Build Proxy Modal
        proxyCard.Child = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                proxyTitleText,
                proxyStatusText,
                proxyItemsPanel,
                proxyModalLegend,
            },
        };
        proxyOverlay.Child = proxyCard;

        var topLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { appIconCircle, appTitleText, searchBadge },
        };
        var topGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(topLeft, 0);
        Grid.SetColumn(foldersBar, 1);
        Grid.SetColumn(statusText, 2);
        topGrid.Children.Add(topLeft);
        topGrid.Children.Add(foldersBar);
        topGrid.Children.Add(statusText);
        topBar.Child = topGrid;

        footer.Child = footerLegend;

        Grid.SetRow(topBar, 0);
        Grid.SetRow(authScreen, 1);
        Grid.SetRow(chatsScreen, 1);
        Grid.SetRow(settingsScreen, 1);
        Grid.SetRow(footer, 2);
        mainGrid.Children.Add(topBar);
        mainGrid.Children.Add(authScreen);
        mainGrid.Children.Add(chatsScreen);
        mainGrid.Children.Add(settingsScreen);
        mainGrid.Children.Add(footer);

        // Build Toast Notification
        toastAvatarBorder.Child = toastAvatarInitials;
        var toastGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        var toastStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { toastTitleText, toastBodyText } };
        Grid.SetColumn(toastAccentBar, 0);
        Grid.SetColumn(toastAvatarBorder, 1);
        Grid.SetColumn(toastStack, 2);
        toastGrid.Children.Add(toastAccentBar);
        toastGrid.Children.Add(toastAvatarBorder);
        toastGrid.Children.Add(toastStack);
        toastOverlay.Child = toastGrid;

        // Build Action / Forward Picker Modal
        actionModalScroll.Content = actionItemsPanel;
        var actionHeader = new StackPanel
        {
            Spacing = 3,
            Margin = new Thickness(0, 0, 0, 10),
            Children = { actionModalTitle, actionModalSubtitle },
        };
        var actionLayout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(actionHeader, 0);
        Grid.SetRow(actionModalScroll, 1);
        Grid.SetRow(actionModalLegend, 2);
        actionLayout.Children.Add(actionHeader);
        actionLayout.Children.Add(actionModalScroll);
        actionLayout.Children.Add(actionModalLegend);
        actionCard.Child = actionLayout;
        actionOverlay.Child = actionCard;

        // Build Peer / Chat Profile Modal
        peerAvatarBorder.Child = peerAvatarInitials;
        var peerHeroText = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { peerTitleText, peerSubtitleText, peerMetaText },
        };
        var peerHero = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(peerAvatarBorder, 0);
        Grid.SetColumn(peerHeroText, 1);
        peerHero.Children.Add(peerAvatarBorder);
        peerHero.Children.Add(peerHeroText);
        peerBioBorder.Child = peerBioText;
        profileModalCard.Child = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                peerHero,
                peerBioBorder,
                peerActionsPanel,
                profileModalLegend,
            },
        };
        profileOverlay.Child = profileModalCard;

        var overlayRoot = new Grid();
        overlayRoot.Children.Add(mainGrid);
        overlayRoot.Children.Add(toastOverlay);
        overlayRoot.Children.Add(proxyOverlay);
        overlayRoot.Children.Add(actionOverlay);
        overlayRoot.Children.Add(profileOverlay);
        overlayRoot.Children.Add(mediaPickerOverlay);
        overlayRoot.Children.Add(sharedMediaOverlay);
        overlayRoot.Children.Add(photoViewer);
        overlayRoot.Children.Add(mediaPlayerOverlay);
        overlayRoot.Children.Add(fileBrowserOverlay);
        overlayRoot.Children.Add(keyboard);

        Content = overlayRoot;
        ApplyThemeToLayout();
        ApplyLanguageToLayout();
    }

    void ApplyLanguageToLayout()
    {
        chatListGrid.EmptyText = Loc.T("В этой папке нет чатов", "No chats in this folder");
        if (activeChatId == 0)
            chatHeaderTitle.Text = Loc.T("Нет открытого чата", "No chat open");
        pinnedBarLabel.Text = Loc.T("Закреплено", "Pinned");
        loadingOlderBanner.Text = Loc.T("Загрузка старых сообщений...", "Loading older messages...");
        composeHintText.Text = Loc.T("Написать сообщение...", "Write a message...");
        joinChannelText.Text = Loc.T("Вступить в канал / группу", "Join channel / group");
        composeAttachHintText.Text = Loc.T("Файл", "File");
        composeMediaHintText.Text = Loc.T("Стикеры · GIF · Эмодзи", "Stickers · GIF · Emoji");
        mediaPickerOverlay.ApplyLanguage();
        sharedMediaOverlay.ApplyLanguage();
        fileBrowserOverlay.ApplyLanguage();
        proxyTitleText.Text = Loc.T("Настройки прокси (SOCKS5)", "Proxy Settings (SOCKS5)");
        proxyStatusText.Text = Loc.T(
            "Укажите адрес SOCKS5 прокси для подключения к серверам Telegram.",
            "Enter a SOCKS5 proxy address to connect to Telegram servers.");
        string modalLegend = Loc.T("A Выбрать   B Закрыть", "A Select   B Close");
        proxyModalLegend.Text = modalLegend;
        actionModalLegend.Text = modalLegend;
        profileModalLegend.Text = modalLegend;
        authLangText.Text = Loc.ShortLanguageLabel();
        profileStatusText.Text = Loc.T("в сети", "online");
    }

    static Control CreatePaperPlaneIcon(double size) => new Path
    {
        Data = StreamGeometry.Parse("M 4 11 L 19 4 L 15.5 18.5 L 10.5 13.5 L 8 16.5 L 8.2 12.2 L 15.2 6.8 L 7.5 11.2 Z"),
        Fill = Brushes.White,
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    void ApplyThemeToLayout()
    {
        ThemePalette p = AppTheme.Current;

        mainGrid.Background = p.BgRoot;
        topBar.Background = p.BgHeader;
        appIconCircle.Background = p.Accent;
        authEmblemCircle.Background = p.Accent;
        footer.Background = p.BgPanel;
        foldersBar.Background = Brushes.Transparent;
        chatsContainer.Background = p.BgPanel;
        messagesContainer.Background = p.BgChat;
        chatHeaderBorder.Background = p.BgHeader;
        voicePlayerBar.Background = p.BgSelectedUnfocused;
        voiceBarFill.Background = p.Accent;
        composeBar.Background = p.BgHeader;
        joinChannelBar.Background = p.BgHeader;
        joinChannelPill.Background = p.Accent;
        composeInputPill.Background = p.BgRoot;
        composeAttachHintText.Foreground = p.TextMuted;
        composeMediaHintText.Foreground = p.TextMuted;
        mediaPickerOverlay.ApplyTheme();
        sharedMediaOverlay.ApplyTheme();
        fileBrowserOverlay.ApplyTheme();

        authScreen.Background = p.BgRoot;
        authCard.Background = p.BgPanel;
        authProxyChip.Background = p.BgHeader;
        authProxyChip.BorderBrush = p.BorderSubtle;
        authLangChip.Background = p.BgHeader;
        authLangChip.BorderBrush = p.BorderSubtle;
        authStepSubtitle.Foreground = p.TextMuted;
        authTipText.Foreground = p.TextMuted;
        qrStatusText.Foreground = p.TextMuted;

        settingsScreen.Background = p.BgRoot;
        settingsCard.Background = p.BgPanel;
        profileCard.Background = p.BgHeader;
        profileStatusText.Foreground = p.Accent;
        profileMetaText.Foreground = p.TextMuted;

        proxyCard.Background = p.BgPanel;
        proxyStatusText.Foreground = p.TextMuted;

        pinnedBar.Background = p.BgPanel;
        pinnedAccentBar.Background = p.Accent;
        pinnedBarLabel.Foreground = p.Accent;

        toastOverlay.Background = p.BgHeader;
        toastOverlay.BorderBrush = p.BorderSubtle;
        toastOverlay.BorderThickness = new Thickness(1.5);
        toastAccentBar.Background = p.Accent;

        actionCard.Background = p.BgPanel;
        actionModalSubtitle.Foreground = p.TextMuted;

        profileModalCard.Background = p.BgPanel;
        peerSubtitleText.Foreground = p.Accent;
        peerMetaText.Foreground = p.TextMuted;
        peerBioBorder.Background = p.FieldBg;

        searchBadge.Background = p.Accent;
        jumpToBottomPill.Background = p.Accent;
        statusText.Foreground = p.TextMuted;
        voiceBarTime.Foreground = p.TextMuted;
        chatHeaderSubtitle.Foreground = p.TextMuted;
        loadingOlderBanner.Foreground = p.TextMuted;

        chatHeaderTitle.FontSize = AppTheme.Fs(20);
        chatHeaderSubtitle.FontSize = AppTheme.Fs(14);
    }
}
