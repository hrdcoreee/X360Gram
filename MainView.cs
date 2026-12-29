using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Adk360.Controls;
using Adk360.Input;
using Adk360.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace X360Gram;

sealed partial class MainView : UserControl
{
    enum ScreenMode { Auth, Chats, Settings }
    enum AuthStep { ApiKeys, Method, QrCode, Phone, Code, Password2FA }

    const int MaxCachedAvatarBitmaps = 28;
    const int MaxCachedPhotoBitmaps = 6;
    const int MaxCachedChatHistories = 5;
    const int MaxCachedMessagesPerChat = 20;
    const int HistoryPageSize = 20;
    const int MaxLoadedMessages = 45;

    static readonly StreamGeometry PlayTriangleGeometry = StreamGeometry.Parse("M 0 0 L 12 7 L 0 14 Z");
    static readonly StreamGeometry SingleCheckGeometry = StreamGeometry.Parse("M 1 4.8 L 4.0 7.8 L 10.5 1.2");
    static readonly StreamGeometry DoubleCheckGeometry = StreamGeometry.Parse("M 0.8 4.8 L 3.8 7.8 L 10.2 1.2 M 5.2 4.8 L 8.2 7.8 L 14.6 1.2");
    static readonly StreamGeometry EyeIconGeometry = StreamGeometry.Parse("M 1 5 C 3.2 1.8 10.8 1.8 13 5 C 10.8 8.2 3.2 8.2 1 5 Z M 7 3.3 A 1.7 1.7 0 1 0 7 6.7 A 1.7 1.7 0 1 0 7 3.3");
    static readonly IBrush OutgoingUnreadCheckBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0xCC, 0xDE));
    static readonly IBrush OnlineDotBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0xCC, 0x71));
    static readonly IBrush MutedFolderBadgeBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x5A));
    static readonly IBrush OverlayScrimBrush = new SolidColorBrush(Color.FromArgb(0xA8, 0x0B, 0x12, 0x1B));
    static readonly IBrush DurationPillBrush = new SolidColorBrush(Color.FromArgb(0xB8, 0x0B, 0x12, 0x1B));
    static readonly IBrush DangerBgBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xC6, 0x28, 0x28));
    static readonly IBrush DangerTextBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
    static readonly Thickness BubbleBorderThickness = new(2);
    static readonly Thickness BubblePaddingRegular = new(13, 8);
    static readonly Thickness BubblePaddingSticker = new(4);
    static readonly Thickness BubbleMarginGrouped = new(0, 3, 0, 0);
    static readonly Thickness BubbleMarginRegular = new(0, 8, 0, 0);
    static readonly CornerRadius BubbleOutRadius = new(12, 12, 4, 12);
    static readonly CornerRadius BubbleOutGroupedRadius = new(12, 4, 4, 12);
    static readonly CornerRadius BubbleInRadius = new(12, 12, 12, 4);
    static readonly CornerRadius BubbleInGroupedRadius = new(4, 12, 12, 4);
    static readonly CornerRadius ReactionCornerRadius = new(10);
    static readonly Thickness ReactionPadding = new(7, 2);
    static readonly Thickness ReactionMargin = new(0, 2, 5, 0);
    static readonly Thickness ReactionBorderThickness = new(1);

    sealed class MenuRowEntry
    {
        public string Label { get; }
        public string Placeholder { get; }
        public bool IsSecret { get; }
        public bool IsAction { get; }
        public bool IsPrimary { get; }
        public bool IsDanger { get; }
        public bool IsReadOnlyInfo { get; }
        public Func<bool>? ToggleGetter { get; }
        public Func<string> ValueGetter { get; }
        public Action<string> ValueSetter { get; }
        public Func<Task>? Callback { get; }
        public Border RowBorder { get; set; } = new();

        public MenuRowEntry(string label, string placeholder, bool isSecret, Func<string> getter, Action<string> setter)
        {
            Label = label;
            Placeholder = placeholder;
            IsSecret = isSecret;
            ValueGetter = getter;
            ValueSetter = setter;
        }

        public MenuRowEntry(string label, Func<string> valueGetter, Func<Task> callback, bool isDanger = false, Func<bool>? toggleGetter = null)
        {
            Label = label;
            Placeholder = "";
            IsReadOnlyInfo = true;
            IsDanger = isDanger;
            ToggleGetter = toggleGetter;
            ValueGetter = valueGetter;
            ValueSetter = _ => { };
            Callback = callback;
        }

        public MenuRowEntry(string label, bool isPrimary, Func<Task> callback, bool isDanger = false)
        {
            Label = label;
            Placeholder = "";
            IsAction = true;
            IsPrimary = isPrimary;
            IsDanger = isDanger;
            ValueGetter = () => "";
            ValueSetter = _ => { };
            Callback = callback;
        }
    }

    sealed class VoiceBubbleUi
    {
        public long DocumentId { get; init; }
        public required WaveformView Waveform { get; init; }
        public required Control PlayIcon { get; init; }
        public required Control PauseIcon { get; init; }
    }

    static readonly Dictionary<string, IBrush> ParsedBrushCache = new(StringComparer.OrdinalIgnoreCase);

    sealed class FolderTabUi
    {
        public required Border Tab { get; init; }
        public required TextBlock Title { get; init; }
        public required Border Badge { get; init; }
        public required TextBlock BadgeText { get; init; }
        public required Border Underline { get; init; }
    }

    sealed class FolderCacheEntry
    {
        public List<ChatItem> Chats { get; } = new();
        public List<object> GridItems { get; } = new();
        public int UnreadCount { get; set; }
    }

    sealed class CachedChatState
    {
        public long ChatId { get; init; }
        public List<MessageItem> Messages { get; set; } = new();
        public int OldestLoadedMessageId { get; set; }
        public bool HasMoreHistory { get; set; }
        public int PinnedMessageId { get; set; }
        public string PinnedText { get; set; } = "";
        public long LastSyncedTopMsgId { get; set; }
        public DateTime LastFetchedUtc { get; set; }
        public bool IsFromDiskOnly { get; set; }
    }

    sealed class CommentThreadContext
    {
        public required long ChannelId { get; init; }
        public required ChatItem ChannelChat { get; init; }
        public required MessageItem PostMessage { get; init; }
        public required long ReturnPostMessageId { get; init; }
        public long DiscussionChatId { get; set; }
        public int DiscussionRootMsgId { get; set; }
        public int TotalCount { get; set; }
    }

    CommentThreadContext? activeCommentThread;
    bool IsInCommentThread => activeCommentThread is not null;

    readonly TelegramService service = new();
    readonly List<ChatItem> allChats = new();
    readonly List<ChatItem> chats = new();
    readonly List<ChatItem> globalSearchResults = new();
    readonly List<ChatFolder> folders = new();
    readonly List<Border> folderTabs = new();
    readonly List<FolderTabUi> folderTabUis = new();
    readonly Dictionary<int, FolderCacheEntry> folderChatCache = new();
    readonly Dictionary<int, long> folderSelectedChatIds = new();
    readonly Dictionary<int, int> folderUnreadCounts = new();
    readonly Dictionary<long, CachedChatState> chatCache = new();
    readonly LinkedList<long> chatCacheOrder = new();
    readonly List<MessageItem> loadedMessages = new();
    readonly List<Border> messageBubbleBorders = new();
    readonly List<Border?> messageReplyBorders = new();
    readonly List<bool> messageBubbleIsSticker = new();
    readonly List<int> messagePanelChildIndices = new();
    int highlightedMessageIndex = -1;
    int highlightedReplyIndex = -1;
    bool highlightedReplyFocused;
    bool focusOnReplyQuote;
    readonly Stack<long> jumpReturnStack = new();
    bool hasNewerHistory;
    bool isLoadingNewerMessages;
    readonly DispatcherTimer jumpFlashTimer = new() { Interval = TimeSpan.FromMilliseconds(480) };
    Border? jumpFlashBorder;
    IBrush? jumpFlashRestoreBg;
    static readonly Thickness ReplyBorderThickness = new(1.5);

    readonly List<MenuRowEntry> authEntries = new();
    readonly List<MenuRowEntry> settingsEntries = new();
    readonly List<MenuRowEntry> proxyEntries = new();
    readonly List<MenuRowEntry> actionEntries = new();
    readonly List<MenuRowEntry> profileEntries = new();

    readonly Dictionary<long, Bitmap> avatarBitmaps = new();
    readonly Dictionary<long, ImageBrush> avatarBrushes = new();
    readonly LinkedList<long> avatarBitmapOrder = new();
    readonly HashSet<long> avatarsInFlight = new();
    readonly Dictionary<long, List<(Border Avatar, TextBlock Initials)>> senderAvatarTargets = new();

    readonly Dictionary<long, Bitmap> photoThumbBitmaps = new();
    readonly LinkedList<long> photoThumbOrder = new();
    readonly Dictionary<long, List<(Image Img, Control? Placeholder)>> photoTargets = new();
    readonly Dictionary<long, List<(Image Img, Control? Placeholder)>> docThumbTargets = new();
    readonly HashSet<long> photosInFlight = new();
    readonly HashSet<long> docThumbsInFlight = new();
    readonly SemaphoreSlim bitmapDecodeSemaphore = new(1, 1);

    readonly record struct PendingMediaRequest(int MsgIndex, long MediaId, bool IsDocument, int TargetWidth, int MessageId);
    readonly List<PendingMediaRequest> pendingMediaLoads = new();
    int currentBuildMsgIndex = -1;

    readonly Dictionary<long, VoiceBubbleUi> voiceBubbleUis = new();
    readonly Dictionary<long, Avalonia.Controls.Shapes.Path> outgoingReadIndicators = new();
    readonly DispatcherTimer voiceProgressTimer;
    readonly DispatcherTimer toastTimer;
    readonly DispatcherTimer typingTimer;
    readonly DispatcherTimer connectionWatchTimer;
    readonly DispatcherTimer avatarQueueTimer;
    int pendingAvatarStartIndex;
    int pendingAvatarCount;
    int renderedActiveFolderIndex = -1;
    int chatOpenRequestSeq;

    readonly ChatTileTemplate chatTileTemplate;

    MediaPlayer? inlineVoicePlayer;
    long activeVoiceDocId;
    long loadingVoiceDocId;

    CancellationTokenSource? avatarLoadCts;
    CancellationTokenSource? photoLoadCts;
    CancellationTokenSource? qrCts;
    CancellationTokenSource? reconnectCts;
    CancellationTokenSource? proxyReconnectCts;
    CancellationTokenSource? globalSearchCts;
    bool isReconnecting;
    bool isProxyReconnecting;
    int loadChatsSeq;
    TopLevel? attachedTopLevel;

    ScreenMode currentScreen = ScreenMode.Auth;
    AuthStep authStep = AuthStep.ApiKeys;
    int selectedAuthIndex;
    int selectedSettingsIndex;
    int selectedProxyIndex;
    int selectedActionIndex;
    int selectedProfileIndex;
    string pendingCode = "";
    string pendingPassword = "";

    string draftProxyUrl = "";
    string draftProxyUser = "";
    string draftProxyPass = "";
    bool draftProxyEnabled;

    long activeChatId;
    bool activeChatIsGroup;
    bool activeChatIsChannel;
    bool activeChatCanSend = true;
    string baseChatSubtitle = "";
    string searchQuery = "";
    int selectedFolderIndex;
    int selectedChatIndex;
    int selectedMessageIndex = -1;
    int oldestLoadedMessageId;
    int activePinnedMessageId;
    bool hasMoreHistory;
    bool isLoadingOlderMessages;
    bool focusOnMessages;
    bool isBusy;

    List<MessageItem> viewerPhotos = new();
    int viewerPhotoIndex;
    Bitmap? viewerFullBitmap;

    int lastLeftStickDirY;
    int lastLeftStickDirX;
    long nextLeftStickRepeatMs;
    long nextVoiceSeekMs;
    bool leftTriggerPressed;
    bool rightTriggerPressed;

    public MainView(double seconds)
    {
        Focusable = true;
        TileGrid.AheadLines = 3;
        TileGrid.KeepDistance = 16;
        AppTheme.Apply(service.Config.Theme, service.Config.FontScale);
        Loc.Apply(service.Config.Language);

        voiceProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        voiceProgressTimer.Tick += (_, _) => UpdateVoiceProgress();

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            toastOverlay.IsVisible = false;
        };

        typingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        typingTimer.Tick += (_, _) =>
        {
            typingTimer.Stop();
            chatHeaderSubtitle.Text = baseChatSubtitle;
            chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
        };

        jumpFlashTimer.Tick += (_, _) => ClearJumpFlash();

        connectionWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        connectionWatchTimer.Tick += (_, _) =>
        {
            if (currentScreen == ScreenMode.Chats
                && !isBusy
                && !isReconnecting
                && !isProxyReconnecting
                && service.HasCredentials()
                && service.HasSessionFile()
                && (service.IsClientDisconnected || service.SyncState == SyncPhase.Offline || service.SyncState == SyncPhase.Connecting))
            {
                StartReconnectLoop();
            }
        };
        connectionWatchTimer.Start();

        avatarQueueTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        avatarQueueTimer.Tick += (_, _) =>
        {
            avatarQueueTimer.Stop();
            if (avatarLoadCts is not null && !avatarLoadCts.IsCancellationRequested)
                QueueAvatarsForRange(pendingAvatarStartIndex, pendingAvatarCount, avatarLoadCts.Token);
        };

        chatTileTemplate = new ChatTileTemplate(GetCachedAvatarBrush, ParseBrush, IsChatPinnedInActiveFolder);
        InitializeLayout();
        mediaPickerOverlay.Configure(service, DecodeBitmapFromFileAsync);
        sharedMediaOverlay.Configure(service, OnOpenSharedMediaItem, OnJumpToSharedMediaItem, OnSaveSharedMediaItem);
        fileBrowserOverlay.Configure(PromptTextAsync);
        _ = LoadChatWallpaperAsync();
        jumpToBottomPill.PointerPressed += (_, e) =>
        {
            _ = JumpToBottomAsync();
            e.Handled = true;
        };

        chatListGrid.TileTemplate = chatTileTemplate;
        chatListGrid.TileKey = item => ((ChatItem)item).IdKey;
        chatListGrid.SelectionChanged += OnChatSelectionChanged;
        chatListGrid.ItemInvoked += (_, _) =>
        {
            _ = OpenSelectedChatAsync();
            SetFocusOnMessages(true);
        };
        chatListGrid.EdgeReached += (_, e) =>
        {
            if (e.Edge == Edge.Right)
            {
                SetFocusOnMessages(true);
                e.Handled = true;
            }
        };

        service.IncomingMessage += OnServiceIncomingMessage;
        service.TypingStatusChanged += OnServiceTypingChanged;
        service.UserStatusChanged += OnServiceUserStatusChanged;
        service.OutboxReadUpdated += OnServiceOutboxReadUpdated;
        service.SyncStateChanged += OnServiceSyncStateChanged;
        service.ConnectionLost += OnServiceConnectionLost;
        service.PollUpdated += OnServicePollUpdated;
        service.MessageReactionsUpdated += OnServiceMessageReactionsUpdated;
        service.ChatMuteChanged += OnServiceChatMuteChanged;

        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;

        ApplySystemNotificationPosition();

        if (service.HasCredentials() && service.HasSessionFile())
        {
            SwitchScreen(ScreenMode.Chats);
            LoadCachedDialogsIntoUi();
            _ = LoadChatsAsync();
        }
        else
        {
            ShowAuth(service.HasCredentials() ? AuthStep.Method : AuthStep.ApiKeys);
        }

        Dispatcher.UIThread.Post(SplashScreen.Dismiss, DispatcherPriority.Background);

        if (seconds > 0)
        {
            DispatcherTimer.RunOnce(() =>
            {
                Console.WriteLine($"X360Gram: {XboxApp.Frames} frames, {XboxApp.Presented} presented, state={service.State}");
                XboxApp.Exit();
            }, TimeSpan.FromSeconds(seconds));
        }
    }

    ImageBrush? GetCachedAvatarBrush(long peerId) =>
        avatarBrushes.TryGetValue(peerId, out ImageBrush? brush) ? brush : null;

    void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        attachedTopLevel = TopLevel.GetTopLevel(this);
        if (attachedTopLevel is not null)
        {
            attachedTopLevel.AddHandler(GamePad.ButtonDownEvent, OnGamePadButtonDown, handledEventsToo: false);
            attachedTopLevel.AddHandler(GamePad.ThumbStickMovedEvent, OnThumbStickMoved, handledEventsToo: false);
            attachedTopLevel.AddHandler(GamePad.TriggerMovedEvent, OnTriggerMoved, handledEventsToo: false);
        }
        RestoreFocus();
    }

    void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        avatarLoadCts?.Cancel();
        photoLoadCts?.Cancel();
        qrCts?.Cancel();
        reconnectCts?.Cancel();
        proxyReconnectCts?.Cancel();
        globalSearchCts?.Cancel();
        avatarQueueTimer.Stop();
        connectionWatchTimer.Stop();
        toastTimer.Stop();
        typingTimer.Stop();
        StopVoicePlayback();
        mediaPickerOverlay.Close();
        sharedMediaOverlay.Close();
        mediaPlayerOverlay.Close();
        fileBrowserOverlay.Close();
        chatWallpaperImage.Source = null;
        chatWallpaperBitmap?.Dispose();
        chatWallpaperBitmap = null;

        if (attachedTopLevel is not null)
        {
            attachedTopLevel.RemoveHandler(GamePad.ButtonDownEvent, OnGamePadButtonDown);
            attachedTopLevel.RemoveHandler(GamePad.ThumbStickMovedEvent, OnThumbStickMoved);
            attachedTopLevel.RemoveHandler(GamePad.TriggerMovedEvent, OnTriggerMoved);
            attachedTopLevel = null;
        }
    }

    void SwitchScreen(ScreenMode mode)
    {
        currentScreen = mode;
        authScreen.IsVisible = mode == ScreenMode.Auth;
        chatsScreen.IsVisible = mode == ScreenMode.Chats;
        settingsScreen.IsVisible = mode == ScreenMode.Settings;
        foldersBar.IsVisible = mode == ScreenMode.Chats;
        if (mode == ScreenMode.Chats && !connectionWatchTimer.IsEnabled)
            connectionWatchTimer.Start();
        UpdateStatusBadge();
        UpdateFooterLegend();
        RestoreFocus();
    }

    void RestoreFocus()
    {
        if (currentScreen == ScreenMode.Chats && !keyboard.IsOpen && !fileBrowserOverlay.IsOpen && !sharedMediaOverlay.IsOpen && !proxyOverlay.IsVisible && !actionOverlay.IsVisible && !profileOverlay.IsVisible && !mediaPickerOverlay.IsOpen && !photoViewer.IsOpen && !mediaPlayerOverlay.IsOpen && !focusOnMessages)
            FocusHelper.Focus(chatListGrid);
        else
            FocusHelper.Focus(this);
    }

    void SetFocusOnMessages(bool onMessages)
    {
        focusOnMessages = onMessages;
        focusOnReplyQuote = false;
        if (onMessages && loadedMessages.Count > 0 && (selectedMessageIndex < 0 || selectedMessageIndex >= loadedMessages.Count))
            selectedMessageIndex = loadedMessages.Count - 1;

        UpdatePanelFocus();
        HighlightSelectedMessage();
        UpdateFooterLegend();
        RestoreFocus();
    }

    void UpdateFooterLegend()
    {
        if (proxyOverlay.IsVisible || actionOverlay.IsVisible || profileOverlay.IsVisible)
        {
            footerLegend.Text = Loc.T("A Выбрать   B Закрыть", "A Select   B Close");
            return;
        }

        if (sharedMediaOverlay.IsOpen)
        {
            footerLegend.Text = Loc.T(
                "A Открыть   X К сообщению   Y Сохранить   LB RB Вкладка   B Закрыть",
                "A Open   X Jump   Y Save   LB RB Tab   B Close");
            return;
        }

        if (fileBrowserOverlay.IsOpen)
        {
            footerLegend.Text = Loc.T("A Открыть / выбрать   Y Новая папка   B Назад", "A Open / select   Y New folder   B Back");
            return;
        }

        if (mediaPickerOverlay.IsOpen)
        {
            footerLegend.Text = Loc.T("LB RB Вкладка   B Закрыть", "LB RB Tab   B Close");
            return;
        }

        if (currentScreen == ScreenMode.Auth)
        {
            footerLegend.Text = authStep == AuthStep.QrCode
                ? Loc.T("X Язык   Y Прокси   B Назад   BACK START Выход", "X Language   Y Proxy   B Back   BACK START Exit")
                : Loc.T("A Выбрать   X Язык   Y Прокси   B Назад   BACK START Выход", "A Select   X Language   Y Proxy   B Back   BACK START Exit");
            return;
        }

        if (currentScreen == ScreenMode.Settings)
        {
            footerLegend.Text = Loc.T("A Выбрать   B К чатам   BACK START Выход", "A Select   B Chats   BACK START Exit");
            return;
        }

        if (!focusOnMessages)
        {
            if (string.IsNullOrEmpty(searchQuery))
            {
                footerLegend.Text = activeChatId != 0 && activeChatCanSend
                    ? Loc.T(
                        "A Открыть   LB RB Папки   BACK Поиск   START Написать   X Настройки   Y Действия",
                        "A Open   LB RB Folders   BACK Search   START Write   X Settings   Y Actions")
                    : Loc.T(
                        "A Открыть   LB RB Папки   BACK Поиск   X Настройки   Y Действия",
                        "A Open   LB RB Folders   BACK Search   X Settings   Y Actions");
            }
            else
            {
                footerLegend.Text = Loc.T(
                    "A Открыть   B Сброс поиска   LB RB Папки   X Настройки   Y Действия",
                    "A Open   B Clear search   LB RB Folders   X Settings   Y Actions");
            }
            return;
        }

        if (focusOnReplyQuote)
        {
            footerLegend.Text = Loc.T(
                "A К оригиналу   LEFT B К сообщению",
                "A Go to original   LEFT B Back to message");
            return;
        }

        if (isMultiSelectMode && focusOnMessages)
        {
            footerLegend.Text = Loc.T(
                $"A Выбрать/снять   START/Y Действия ({selectedMessageIds.Count})   B Отмена",
                $"A Toggle   START/Y Actions ({selectedMessageIds.Count})   B Cancel");
            return;
        }

        string aAction = activeChatCanSend ? Loc.T("Ответить", "Reply") : "";
        bool showStartComments = false;
        bool hasJumpableReply = false;
        if (selectedMessageIndex >= 0 && selectedMessageIndex < loadedMessages.Count)
        {
            MessageItem sel = loadedMessages[selectedMessageIndex];
            hasJumpableReply = sel.ReplyToMsgId > 0;
            showStartComments = activeChatIsChannel && !activeChatCanSend && (sel.HasComments || sel.RepliesCount > 0) && HasDirectMediaOrButtonAction(sel);
            if (sel.AlbumItems is { Count: >= 2 } selAlbum)
            {
                if (AlbumHasVideo(selAlbum))
                {
                    bool hasPhoto = selAlbum.Any(a => a.MediaKind == MediaKind.Photo);
                    aAction = hasPhoto ? Loc.T("Выбрать медиа", "Choose media") : Loc.T("Выбрать видео", "Choose video");
                }
                else
                {
                    aAction = Loc.T("Открыть фото", "Open photo");
                }
            }
            else
            {
                aAction = sel.MediaKind switch
                {
                    MediaKind.Photo => Loc.T("Открыть фото", "Open photo"),
                    MediaKind.Voice or MediaKind.Audio =>
                        activeVoiceDocId == sel.DocumentId && inlineVoicePlayer?.State == MediaState.Playing
                            ? Loc.T("Пауза", "Pause")
                            : Loc.T("Слушать", "Play"),
                    MediaKind.VideoNote or MediaKind.Video or MediaKind.Gif => Loc.T("Смотреть", "Watch"),
                    MediaKind.Sticker => IsVideoSticker(sel) ? Loc.T("Смотреть", "Watch") : (activeChatCanSend ? Loc.T("Ответить", "Reply") : ""),
                    MediaKind.Poll => sel.Poll is { IsClosed: false } ? Loc.T("Голосовать", "Vote") : "",
                    _ => sel.InlineButtons is { Count: > 0 }
                        ? Loc.T("Кнопки", "Buttons")
                        : (activeChatIsChannel && !activeChatCanSend && (sel.HasComments || sel.RepliesCount > 0)
                            ? Loc.T("Комментарии", "Comments")
                            : (activeChatCanSend ? Loc.T("Ответить", "Reply") : "")),
                };
            }
        }

        var parts = new List<string>(6);
        if (!string.IsNullOrEmpty(aAction))
            parts.Add($"A {aAction}");
        if (hasJumpableReply)
            parts.Add(Loc.T("RIGHT Цитата", "RIGHT Quote"));
        parts.Add(Loc.T("Y Действия", "Y Actions"));
        if (activeChatCanSend)
            parts.Add(IsInCommentThread ? Loc.T("START Комментировать", "START Comment") : Loc.T("START Написать", "START Write"));
        else if (showStartComments)
            parts.Add(Loc.T("START Комментарии", "START Comments"));
        parts.Add(jumpReturnStack.Count > 0
            ? Loc.T("B Вернуться", "B Return")
            : (IsInCommentThread ? Loc.T("B К каналу", "B Back to channel") : Loc.T("B К чатам", "B Chats")));
        parts.Add(Loc.T("X Настройки", "X Settings"));
        footerLegend.Text = string.Join("   ", parts);
    }

    void UpdateAuthProxyChip()
    {
        if (service.IsUsingProxy)
        {
            authProxyDot.Background = OnlineDotBrush;
            authProxyText.Text = service.ProxyLabel;
        }
        else
        {
            authProxyDot.Background = AppTheme.Current.TextMuted;
            authProxyText.Text = Loc.T("Прокси", "Proxy");
        }
    }

    // ==================== AUTH WIZARD ====================

    void ShowAuth(AuthStep step, string? error = null)
    {
        qrCts?.Cancel();
        qrCts?.Dispose();
        qrCts = null;

        authStep = step;
        selectedAuthIndex = 0;
        authEntries.Clear();
        authBodyPanel.Children.Clear();
        authLangText.Text = Loc.ShortLanguageLabel();
        UpdateAuthProxyChip();
        SetAuthError(error);

        switch (step)
        {
            case AuthStep.ApiKeys:
                authStepTitle.Text = Loc.T("Добро пожаловать в X360Gram", "Welcome to X360Gram");
                authStepSubtitle.Text = Loc.T(
                    "Шаг 1 · Введите ключи приложения с my.telegram.org",
                    "Step 1 · Enter your app keys from my.telegram.org");
                authTipText.Text = Loc.T(
                    "Вы также можете вставить apiId и apiHash напрямую в файл telegram.json рядом с default.xex.",
                    "You can also paste apiId and apiHash directly into telegram.json next to default.xex.");
                authEntries.Add(new MenuRowEntry("API ID", Loc.T("например 12345678", "e.g. 12345678"), false, () => service.Config.ApiId, v => service.Config.ApiId = v));
                authEntries.Add(new MenuRowEntry("API Hash", Loc.T("32-символьный hex-ключ", "32-character hex key"), false, () => service.Config.ApiHash, v => service.Config.ApiHash = v));
                authEntries.Add(new MenuRowEntry(Loc.T("Язык", "Language"), () => Loc.LanguageLabel(service.Config.Language), CycleLanguageAsync));
                authEntries.Add(new MenuRowEntry(Loc.T("Продолжить", "Continue"), true, () =>
                {
                    if (!service.HasCredentials())
                    {
                        SetAuthError(Loc.T("Заполните оба поля: API ID и API Hash.", "Please fill in both API ID and API Hash."));
                        return Task.CompletedTask;
                    }
                    service.SaveConfig(service.Config, resetClient: false);
                    ShowAuth(AuthStep.Method);
                    return Task.CompletedTask;
                }));
                RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
                break;

            case AuthStep.Method:
                authStepTitle.Text = Loc.T("Вход в аккаунт", "Sign in");
                authStepSubtitle.Text = Loc.T(
                    "Шаг 2 · Выберите удобный способ авторизации",
                    "Step 2 · Choose a sign-in method");
                authTipText.Text = Loc.T(
                    "Ключи и прокси сохраняются в telegram.json — при следующем запуске вход произойдёт автоматически.",
                    "Keys and proxy are saved in telegram.json — next launch will sign in automatically.");
                authEntries.Add(new MenuRowEntry(Loc.T("Войти по QR-коду", "Sign in with QR code"), true, () =>
                {
                    ShowAuth(AuthStep.QrCode);
                    _ = RunQrAuthAsync();
                    return Task.CompletedTask;
                }));
                authEntries.Add(new MenuRowEntry(Loc.T("Войти по номеру телефона", "Sign in with phone number"), false, () =>
                {
                    ShowAuth(AuthStep.Phone);
                    return Task.CompletedTask;
                }));
                authEntries.Add(new MenuRowEntry(Loc.T("Изменить ключи API", "Edit API keys"), false, () =>
                {
                    ShowAuth(AuthStep.ApiKeys);
                    return Task.CompletedTask;
                }));
                authEntries.Add(new MenuRowEntry(Loc.T("Язык", "Language"), () => Loc.LanguageLabel(service.Config.Language), CycleLanguageAsync));
                RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
                break;

            case AuthStep.QrCode:
                authStepTitle.Text = Loc.T("Вход по QR-коду", "Sign in with QR code");
                authStepSubtitle.Text = Loc.T(
                    "Отсканируйте код камерой приложения Telegram на телефоне",
                    "Scan this code with the Telegram app on your phone");
                authTipText.Text = Loc.T(
                    "Если QR-код не грузится, проверьте прокси кнопкой Y в правом верхнем углу.",
                    "If the QR code fails to load, check proxy settings with Y in the top-right corner.");
                RenderQrAuthContent();
                break;

            case AuthStep.Phone:
                authStepTitle.Text = Loc.T("Вход по номеру телефона", "Sign in with phone number");
                authStepSubtitle.Text = Loc.T(
                    "Укажите номер в международном формате, например +79001234567",
                    "Enter your phone number in international format, e.g. +15551234567");
                authTipText.Text = Loc.T(
                    "На этот номер Telegram отправит код подтверждения.",
                    "Telegram will send a verification code to this number.");
                authEntries.Add(new MenuRowEntry(Loc.T("Номер телефона", "Phone number"), "+15551234567", false, () => service.Config.Phone, v => service.Config.Phone = v));
                authEntries.Add(new MenuRowEntry(Loc.T("Получить код", "Send code"), true, StartPhoneStepAsync));
                authEntries.Add(new MenuRowEntry(Loc.T("Назад", "Back"), false, () =>
                {
                    ShowAuth(AuthStep.Method);
                    return Task.CompletedTask;
                }));
                RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
                break;

            case AuthStep.Code:
                authStepTitle.Text = Loc.T("Ожидание кода подтверждения", "Enter verification code");
                authStepSubtitle.Text = Loc.T(
                    $"Код отправлен в Telegram (или SMS) на {service.Config.Phone}",
                    $"Code sent via Telegram (or SMS) to {service.Config.Phone}");
                authTipText.Text = Loc.T(
                    "Введите код из сообщения Telegram и нажмите «Подтвердить».",
                    "Enter the code from Telegram and press Confirm.");
                pendingCode = "";
                authEntries.Add(new MenuRowEntry(Loc.T("Код подтверждения", "Verification code"), Loc.T("например 12345", "e.g. 12345"), false, () => pendingCode, v => pendingCode = v));
                authEntries.Add(new MenuRowEntry(Loc.T("Подтвердить", "Confirm"), true, SubmitCodeStepAsync));
                authEntries.Add(new MenuRowEntry(Loc.T("Изменить номер", "Change number"), false, () =>
                {
                    ShowAuth(AuthStep.Phone);
                    return Task.CompletedTask;
                }));
                RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
                break;

            case AuthStep.Password2FA:
                authStepTitle.Text = Loc.T("Двухфакторная защита (2FA)", "Two-Step Verification (2FA)");
                authStepSubtitle.Text = Loc.T(
                    "На аккаунте включён облачный пароль Telegram",
                    "Your account is protected with a cloud password");
                authTipText.Text = Loc.T(
                    "Пароль не сохраняется в telegram.json — нужен только один раз для входа.",
                    "The password is not saved to telegram.json — only needed once to sign in.");
                pendingPassword = "";
                authEntries.Add(new MenuRowEntry(Loc.T("Облачный пароль", "Cloud password"), Loc.T("введите пароль 2FA", "enter 2FA password"), true, () => pendingPassword, v => pendingPassword = v));
                authEntries.Add(new MenuRowEntry(Loc.T("Войти", "Sign in"), true, SubmitPasswordStepAsync));
                authEntries.Add(new MenuRowEntry(Loc.T("Назад к способу входа", "Back to sign-in methods"), false, () =>
                {
                    ShowAuth(AuthStep.Method);
                    return Task.CompletedTask;
                }));
                RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
                break;
        }

        SwitchScreen(ScreenMode.Auth);
    }

    void SetAuthError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            authErrorBanner.IsVisible = false;
            authErrorText.Text = "";
        }
        else
        {
            authErrorText.Text = TextSanitizer.Clean(error);
            authErrorBanner.IsVisible = true;
        }
    }

    void RenderQrAuthContent()
    {
        qrCodeView.SetUrl(null);
        qrStatusText.Text = Loc.T("Создание новой сессии и генерация QR-кода...", "Creating session and generating QR code...");

        var qrHolder = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = qrCodeView,
        };

        var instructions = new StackPanel
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = Loc.T("1. Откройте Telegram на телефоне", "1. Open Telegram on your phone"), FontSize = 16, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Loc.T("2. Настройки → Устройства", "2. Go to Settings > Devices"), FontSize = 16, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Loc.T("3. Нажмите «Подключить устройство»", "3. Tap Link Desktop Device"), FontSize = 16, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Loc.T("4. Наведите камеру на QR-код слева", "4. Point your camera at the QR code"), FontSize = 16, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                qrStatusText,
            },
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,24,*"),
            Margin = new Thickness(0, 6, 0, 4),
        };
        Grid.SetColumn(qrHolder, 0);
        Grid.SetColumn(instructions, 2);
        row.Children.Add(qrHolder);
        row.Children.Add(instructions);
        authBodyPanel.Children.Add(row);

        authEntries.Add(new MenuRowEntry(Loc.T("Повторить QR-код", "Retry QR code"), false, () =>
        {
            SetAuthError(null);
            _ = RunQrAuthAsync();
            return Task.CompletedTask;
        }));
        authEntries.Add(new MenuRowEntry(Loc.T("Войти по номеру телефона", "Sign in with phone number"), false, () =>
        {
            ShowAuth(AuthStep.Phone);
            return Task.CompletedTask;
        }));
        var buttonsPanel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        RenderMenuList(buttonsPanel, authEntries, selectedAuthIndex);
        authBodyPanel.Children.Add(buttonsPanel);
    }

    async Task RunQrAuthAsync()
    {
        qrCts?.Cancel();
        qrCts?.Dispose();
        qrCts = new CancellationTokenSource();
        CancellationToken ct = qrCts.Token;

        SetAuthError(null);
        qrStatusText.Text = Loc.T("Генерация QR-кода...", "Generating QR code...");

        LoginState result = await service.LoginWithQrCodeAsync((url, expires) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (currentScreen == ScreenMode.Auth && authStep == AuthStep.QrCode)
                {
                    qrCodeView.SetUrl(url);
                    qrStatusText.Text = Loc.T(
                        $"Ожидание подтверждения... (обновится в {expires.ToLocalTime():HH:mm:ss})",
                        $"Waiting for confirmation... (refreshes at {expires.ToLocalTime():HH:mm:ss})");
                }
            });
        }, ct);

        if (ct.IsCancellationRequested)
            return;

        if (result == LoginState.Connected)
        {
            ResetAvatarBitmaps();
            SwitchScreen(ScreenMode.Chats);
            await LoadChatsAsync();
        }
        else if (result == LoginState.NeedPassword)
        {
            ShowAuth(AuthStep.Password2FA, service.LastError);
        }
        else
        {
            SetAuthError(string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Не удалось войти по QR-коду.", "QR sign-in failed.") : service.LastError);
            qrStatusText.Text = Loc.T("Нажмите «Повторить QR-код» или проверьте прокси (Y).", "Select Retry QR code or check proxy (Y).");
        }
    }

    async Task StartPhoneStepAsync()
    {
        if (string.IsNullOrWhiteSpace(service.Config.Phone))
        {
            SetAuthError(Loc.T("Введите номер телефона.", "Enter your phone number."));
            return;
        }

        service.SaveConfig(service.Config, resetClient: false);
        SetAuthError(null);
        authStepSubtitle.Text = Loc.T("Отправка запроса в Telegram...", "Sending request to Telegram...");

        LoginState result = await service.StartPhoneLoginAsync(service.Config.Phone);
        if (result == LoginState.NeedCode)
            ShowAuth(AuthStep.Code);
        else if (result == LoginState.NeedPassword)
            ShowAuth(AuthStep.Password2FA);
        else if (result == LoginState.Connected)
        {
            ResetAvatarBitmaps();
            SwitchScreen(ScreenMode.Chats);
            await LoadChatsAsync();
        }
        else
        {
            authStepSubtitle.Text = Loc.T(
                "Укажите номер в международном формате, например +79001234567",
                "Enter your phone number in international format, e.g. +15551234567");
            SetAuthError(string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Не удалось отправить код.", "Failed to send code.") : service.LastError);
        }
    }

    async Task SubmitCodeStepAsync()
    {
        if (string.IsNullOrWhiteSpace(pendingCode))
        {
            SetAuthError(Loc.T("Введите код подтверждения.", "Enter the verification code."));
            return;
        }

        SetAuthError(null);
        LoginState result = await service.SubmitVerificationCodeAsync(pendingCode);
        if (result == LoginState.Connected)
        {
            ResetAvatarBitmaps();
            SwitchScreen(ScreenMode.Chats);
            await LoadChatsAsync();
        }
        else if (result == LoginState.NeedPassword)
        {
            ShowAuth(AuthStep.Password2FA);
        }
        else
        {
            SetAuthError(string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Неверный код.", "Invalid code.") : service.LastError);
        }
    }

    async Task SubmitPasswordStepAsync()
    {
        if (string.IsNullOrWhiteSpace(pendingPassword))
        {
            SetAuthError(Loc.T("Введите облачный пароль.", "Enter your cloud password."));
            return;
        }

        SetAuthError(null);
        LoginState result = await service.SubmitPasswordAsync(pendingPassword);
        if (result == LoginState.Connected)
        {
            pendingPassword = "";
            ResetAvatarBitmaps();
            SwitchScreen(ScreenMode.Chats);
            await LoadChatsAsync();
        }
        else
        {
            SetAuthError(string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Неверный пароль 2FA.", "Invalid 2FA password.") : service.LastError);
        }
    }

    // ==================== PROXY MODAL ====================

    void OpenProxyModal(bool forceEnableToggle = false)
    {
        draftProxyUrl = service.Config.ProxyUrl;
        draftProxyUser = service.Config.ProxyUser;
        draftProxyPass = service.Config.ProxyPass;
        draftProxyEnabled = forceEnableToggle || (service.Config.ProxyEnabled ?? !string.IsNullOrWhiteSpace(service.Config.ProxyUrl));
        selectedProxyIndex = (forceEnableToggle && string.IsNullOrWhiteSpace(draftProxyUrl)) ? 1 : 0;

        proxyEntries.Clear();
        proxyEntries.Add(new MenuRowEntry(
            Loc.T("Прокси", "Proxy"),
            () => draftProxyEnabled ? Loc.T("Включён", "Enabled") : Loc.T("Выключен", "Disabled"),
            () =>
            {
                draftProxyEnabled = !draftProxyEnabled;
                if (!draftProxyEnabled)
                {
                    bool wasEnabled = service.Config.ProxyEnabled ?? !string.IsNullOrWhiteSpace(service.Config.ProxyUrl);
                    string trimmedUrl = draftProxyUrl.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmedUrl)
                        && TelegramService.TryNormalizeProxyUri(trimmedUrl, out _, out string normDisabled))
                    {
                        service.Config.ProxyUrl = normDisabled;
                        draftProxyUrl = normDisabled;
                    }
                    service.Config.ProxyEnabled = false;
                    ApplyProxyChange(changed: wasEnabled, closeModal: false);
                    proxyStatusText.Text = Loc.T(
                        "Прокси выключен. Переподключение напрямую...",
                        "Proxy disabled. Reconnecting directly...");
                }
                else if (TelegramService.TryNormalizeProxyUri(draftProxyUrl.Trim(), out _, out string normalized))
                {
                    draftProxyUrl = normalized;
                    service.Config.ProxyEnabled = true;
                    service.Config.ProxyUrl = normalized;
                    service.Config.ProxyUser = draftProxyUser.Trim();
                    service.Config.ProxyPass = draftProxyPass;
                    ApplyProxyChange(changed: true, closeModal: false);
                    proxyStatusText.Text = Loc.T(
                        $"Подключение через {service.ProxyLabel}...",
                        $"Connecting via {service.ProxyLabel}...");
                }
                else
                {
                    proxyStatusText.Text = Loc.T(
                        "Введите адрес SOCKS5 ниже (пример: 192.168.1.5:7897).",
                        "Enter SOCKS5 address below (e.g. 192.168.1.5:7897).");
                }
                RenderMenuList(proxyItemsPanel, proxyEntries, selectedProxyIndex);
                return Task.CompletedTask;
            },
            toggleGetter: () => draftProxyEnabled));
        proxyEntries.Add(new MenuRowEntry(
            Loc.T("Адрес SOCKS5", "SOCKS5 Address"),
            "192.168.1.5:7897",
            false,
            () => draftProxyUrl,
            v =>
            {
                draftProxyUrl = v;
                if (!string.IsNullOrWhiteSpace(v))
                    draftProxyEnabled = true;
            }));
        proxyEntries.Add(new MenuRowEntry(Loc.T("Логин", "Username"), Loc.T("необязательно", "optional"), false, () => draftProxyUser, v => draftProxyUser = v));
        proxyEntries.Add(new MenuRowEntry(Loc.T("Пароль", "Password"), Loc.T("необязательно", "optional"), true, () => draftProxyPass, v => draftProxyPass = v));
        proxyEntries.Add(new MenuRowEntry(Loc.T("Сохранить и применить", "Save & apply"), true, SaveProxyModalAsync));

        proxyStatusText.Text = (forceEnableToggle && string.IsNullOrWhiteSpace(draftProxyUrl))
            ? Loc.T("Введите адрес SOCKS5 ниже (пример: 192.168.1.5:7897).", "Enter SOCKS5 address below (e.g. 192.168.1.5:7897).")
            : Loc.T("Изменения применяются сразу и сохраняются в telegram.json.", "Changes apply immediately and are saved to telegram.json.");
        RenderMenuList(proxyItemsPanel, proxyEntries, selectedProxyIndex);
        proxyOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    Task SaveProxyModalAsync()
    {
        bool prevEnabled = service.Config.ProxyEnabled ?? !string.IsNullOrWhiteSpace(service.Config.ProxyUrl);
        string prevUrl = service.Config.ProxyUrl;
        string prevUser = service.Config.ProxyUser;
        string prevPass = service.Config.ProxyPass;

        string trimmedUrl = draftProxyUrl.Trim();
        string trimmedUser = draftProxyUser.Trim();

        if (draftProxyEnabled)
        {
            if (!TelegramService.TryNormalizeProxyUri(trimmedUrl, out _, out string normalized))
            {
                proxyStatusText.Text = Loc.T(
                    "Неверный адрес. Пример: 192.168.1.5:7897 или socks5://192.168.1.5:7897",
                    "Invalid address. Example: 192.168.1.5:7897 or socks5://192.168.1.5:7897");
                return Task.CompletedTask;
            }
            trimmedUrl = normalized;
        }
        else if (!string.IsNullOrWhiteSpace(trimmedUrl)
            && TelegramService.TryNormalizeProxyUri(trimmedUrl, out _, out string normDisabled))
        {
            trimmedUrl = normDisabled;
        }

        bool changed = prevEnabled != draftProxyEnabled
            || !string.Equals(prevUrl, trimmedUrl, StringComparison.Ordinal)
            || !string.Equals(prevUser, trimmedUser, StringComparison.Ordinal)
            || !string.Equals(prevPass, draftProxyPass, StringComparison.Ordinal);

        service.Config.ProxyEnabled = draftProxyEnabled;
        service.Config.ProxyUrl = trimmedUrl;
        service.Config.ProxyUser = trimmedUser;
        service.Config.ProxyPass = draftProxyPass;
        ApplyProxyChange(changed, closeModal: true);
        return Task.CompletedTask;
    }

    Task ToggleProxyDirectFromSettingsAsync()
    {
        if (service.IsUsingProxy)
        {
            service.Config.ProxyEnabled = false;
            ApplyProxyChange(changed: true, closeModal: false);
            return Task.CompletedTask;
        }

        if (TelegramService.TryNormalizeProxyUri(service.Config.ProxyUrl, out _, out string normalized))
        {
            service.Config.ProxyUrl = normalized;
            service.Config.ProxyEnabled = true;
            ApplyProxyChange(changed: true, closeModal: false);
            return Task.CompletedTask;
        }

        OpenProxyModal(forceEnableToggle: true);
        return Task.CompletedTask;
    }

    void ApplyProxyChange(bool changed, bool closeModal = true)
    {
        service.SaveConfig(service.Config, resetClient: changed);
        if (closeModal)
            CloseProxyModal();
        else
            UpdateAuthProxyChip();

        if (currentScreen == ScreenMode.Settings)
            RenderSettingsScreen();

        if (!changed)
            return;

        if (currentScreen == ScreenMode.Auth)
        {
            UpdateAuthProxyChip();
            if (authStep == AuthStep.QrCode)
                _ = RunQrAuthAsync();
            return;
        }

        if (service.HasCredentials() && service.HasSessionFile())
        {
            reconnectCts?.Cancel();
            proxyReconnectCts?.Cancel();
            proxyReconnectCts?.Dispose();
            proxyReconnectCts = new CancellationTokenSource();
            CancellationToken ct = proxyReconnectCts.Token;

            ShowToast(
                "X360Gram",
                service.IsUsingProxy
                    ? Loc.T($"Прокси включён ({service.ProxyLabel})", $"Proxy enabled ({service.ProxyLabel})")
                    : Loc.T("Прокси выключен — переподключение...", "Proxy disabled — reconnecting..."));
            _ = ReconnectAfterProxyChangeAsync(ct);
        }
    }

    async Task ReconnectAfterProxyChangeAsync(CancellationToken ct)
    {
        isProxyReconnecting = true;
        try
        {
            UpdateStatusBadge();
            bool ok = await service.ReconnectAsync(ct);
            if (ct.IsCancellationRequested)
                return;

            if (ok)
            {
                UpdateStatusBadge();
                if (proxyOverlay.IsVisible)
                {
                    proxyStatusText.Text = service.IsUsingProxy
                        ? Loc.T($"Подключено через {service.ProxyLabel}.", $"Connected via {service.ProxyLabel}.")
                        : Loc.T("Подключено напрямую.", "Connected directly.");
                }
                ShowToast(
                    "X360Gram",
                    service.IsUsingProxy
                        ? Loc.T($"Подключено через {service.ProxyLabel}", $"Connected via {service.ProxyLabel}")
                        : Loc.T("Подключено напрямую", "Connected directly"));

                await LoadChatsAsync(preserveSelection: true, force: true);
                if (activeChatId != 0 && !ct.IsCancellationRequested)
                    await OpenSelectedChatAsync(forceRefresh: true);
            }
            else if (!service.IsAuthFailure)
            {
                UpdateStatusBadge();
                string err = string.IsNullOrWhiteSpace(service.LastError)
                    ? Loc.T("Не удалось подключиться", "Connection failed")
                    : service.LastError;
                if (proxyOverlay.IsVisible)
                    proxyStatusText.Text = err;
                ShowToast(Loc.T("Ошибка подключения", "Connection failed"), err);
                StartReconnectLoop();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            isProxyReconnecting = false;
        }
    }

    void CloseProxyModal()
    {
        proxyOverlay.IsVisible = false;
        UpdateAuthProxyChip();
        UpdateFooterLegend();
        RestoreFocus();
    }

    // ==================== ANDROID-STYLE SETTINGS ====================

    void ShowSettings()
    {
        selectedSettingsIndex = 0;
        RenderSettingsScreen();
        SwitchScreen(ScreenMode.Settings);
        _ = RefreshSettingsCacheBreakdownAsync();
    }

    (long Avatars, long Photos, long Media, long Messages, long Total) cachedBreakdown;

    async Task RefreshSettingsCacheBreakdownAsync()
    {
        cachedBreakdown = await service.GetDiskCacheBreakdownAsync();
        if (currentScreen == ScreenMode.Settings)
            RenderSettingsScreen();
    }

    string FormatCacheLimitLabel(int mb) => mb <= 0 ? Loc.T("Без лимита", "No limit") : $"{mb} {Loc.T("МБ", "MB")}";

    async Task CycleCacheLimitAsync()
    {
        service.Config.CacheLimitMb = service.Config.CacheLimitMb switch
        {
            50 => 100,
            100 => 200,
            200 => 0,
            _ => 50,
        };
        service.SaveConfig(service.Config, resetClient: false);
        await service.EnforceCacheSizeLimitAsync();
        await RefreshSettingsCacheBreakdownAsync();
        ShowToast("X360Gram", Loc.T($"Лимит кэша: {FormatCacheLimitLabel(service.Config.CacheLimitMb)}", $"Cache limit: {FormatCacheLimitLabel(service.Config.CacheLimitMb)}"));
    }

    Bitmap? chatWallpaperBitmap;

    void ApplyWallpaperDim()
    {
        int pct = Math.Clamp(service.Config.WallpaperDimPercent, 20, 90);
        byte alpha = (byte)(pct * 255 / 100);
        chatWallpaperScrim.Background = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
    }

    async Task LoadChatWallpaperAsync()
    {
        string path = service.Config.ChatWallpaperPath;
        chatWallpaperImage.Source = null;
        chatWallpaperBitmap?.Dispose();
        chatWallpaperBitmap = null;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            chatWallpaperImage.IsVisible = false;
            chatWallpaperScrim.IsVisible = false;
            return;
        }

        try
        {
            Bitmap? bmp = await DecodeBitmapFromFileAsync(path, 1280);
            if (bmp is null)
            {
                chatWallpaperImage.IsVisible = false;
                chatWallpaperScrim.IsVisible = false;
                return;
            }
            if (service.Config.ChatWallpaperPath != path)
            {
                bmp.Dispose();
                return;
            }
            chatWallpaperBitmap = bmp;
            chatWallpaperImage.Source = bmp;
            ApplyWallpaperDim();
            chatWallpaperImage.IsVisible = true;
            chatWallpaperScrim.IsVisible = true;
        }
        catch
        {
            chatWallpaperImage.IsVisible = false;
            chatWallpaperScrim.IsVisible = false;
        }
    }

    Task PickChatWallpaperAsync()
    {
        fileBrowserOverlay.OpenPickFile(
            filePath =>
            {
                var (kind, _) = FileBrowserOverlay.ClassifyAttachment(filePath);
                if (kind != AttachmentKind.Photo)
                {
                    ShowToast(Loc.T("Ошибка", "Error"), Loc.T("Выберите изображение (JPG, PNG, WEBP, BMP)", "Please choose an image (JPG, PNG, WEBP, BMP)"));
                    return;
                }
                service.Config.ChatWallpaperPath = filePath;
                service.SaveConfig(service.Config, resetClient: false);
                _ = LoadChatWallpaperAsync();
                RenderSettingsScreen();
                ShowToast("X360Gram", Loc.T("Обои обновлены", "Wallpaper updated"));
            },
            RestoreFocus);
        UpdateFooterLegend();
        FocusHelper.Focus(this);
        return Task.CompletedTask;
    }

    Task CycleWallpaperDimAsync()
    {
        service.Config.WallpaperDimPercent = service.Config.WallpaperDimPercent switch
        {
            < 50 => 55,
            < 65 => 70,
            < 80 => 85,
            _ => 40,
        };
        service.SaveConfig(service.Config, resetClient: false);
        ApplyWallpaperDim();
        RenderSettingsScreen();
        return Task.CompletedTask;
    }

    async Task ClearChatWallpaperAsync()
    {
        service.Config.ChatWallpaperPath = "";
        service.SaveConfig(service.Config, resetClient: false);
        await LoadChatWallpaperAsync();
        RenderSettingsScreen();
        ShowToast("X360Gram", Loc.T("Обои сброшены", "Wallpaper removed"));
    }

    bool isInstallingUpdate;

    async Task CheckForUpdatesAsync()
    {
        if (isInstallingUpdate)
        {
            ShowToast("X360Gram", Loc.T("Обновление уже выполняется...", "Update already in progress..."));
            return;
        }

        ShowToast("X360Gram", Loc.T("Проверяем обновления на GitHub...", "Checking GitHub for updates..."));
        var (release, error) = await UpdateChecker.CheckLatestReleaseAsync(service.Config);
        if (release is null)
        {
            ShowToast(Loc.T("Ошибка проверки", "Update check failed"), string.IsNullOrWhiteSpace(error) ? Loc.T("Не удалось получить данные", "Failed to fetch release") : error);
            return;
        }

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = release.IsNewer
            ? Loc.T($"Доступно обновление: {release.TagName}", $"Update available: {release.TagName}")
            : Loc.T($"Установлена актуальная версия ({UpdateChecker.CurrentVersion})", $"Up to date ({UpdateChecker.CurrentVersion})");

        string notes = string.IsNullOrWhiteSpace(release.Body)
            ? release.Name
            : release.Body.Replace("\r", "").Replace('\n', ' ');
        if (notes.Length > 120)
            notes = notes[..120] + "...";
        actionModalSubtitle.Text = notes;

        if (!string.IsNullOrEmpty(release.AssetUrl))
        {
            string sizeText = release.AssetSize > 0
                ? $" ({FileBrowserOverlay.FormatFileSize(release.AssetSize)})"
                : "";

            if (UpdateChecker.IsInstallableAsset(release.AssetName))
            {
                string installLabel = release.IsNewer
                    ? Loc.T($"Установить и перезапустить{sizeText}", $"Install & restart{sizeText}")
                    : Loc.T($"Переустановить {release.TagName} и перезапустить{sizeText}", $"Reinstall {release.TagName} & restart{sizeText}");

                actionEntries.Add(new MenuRowEntry(installLabel, release.IsNewer, () =>
                {
                    CloseActionModal();
                    _ = InstallUpdateAndRestartAsync(release);
                    return Task.CompletedTask;
                }));
            }

            string saveLabel = Loc.T($"Сохранить архив в папку...{sizeText}", $"Save archive to folder...{sizeText}");
            actionEntries.Add(new MenuRowEntry(saveLabel, false, () =>
            {
                CloseActionModal();
                fileBrowserOverlay.OpenSaveFolder(
                    release.AssetName,
                    null,
                    (dir, fileName) => _ = DownloadReleaseAssetAsync(release.AssetUrl, dir, fileName),
                    RestoreFocus);
                UpdateFooterLegend();
                FocusHelper.Focus(this);
                return Task.CompletedTask;
            }));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Закрыть", "Close"), !release.IsNewer, () =>
        {
            CloseActionModal();
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    async Task InstallUpdateAndRestartAsync(GitHubReleaseInfo release)
    {
        if (isInstallingUpdate)
            return;
        isInstallingUpdate = true;

        ShowToast(Loc.T("Обновление", "Updating"), release.TagName);
        int lastPct = -1;
        long lastUiMs = 0;

        var (success, error) = await UpdateChecker.InstallReleaseInPlaceAsync(
            release.AssetUrl,
            release.AssetName,
            service.Config,
            stage =>
            {
                Dispatcher.UIThread.Post(() => statusText.Text = stage);
            },
            (done, total) =>
            {
                int pct = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : -1;
                long now = Environment.TickCount64;
                if (pct == lastPct && now - lastUiMs < 250)
                    return;
                lastPct = pct;
                lastUiMs = now;
                Dispatcher.UIThread.Post(() =>
                {
                    statusText.Text = pct >= 0
                        ? Loc.T($"Загрузка {pct}%...", $"Downloading {pct}%...")
                        : Loc.T($"Загрузка {FileBrowserOverlay.FormatFileSize(done)}...", $"Downloading {FileBrowserOverlay.FormatFileSize(done)}...");
                });
            });

        if (success)
        {
            try { service.SaveConfig(service.Config, resetClient: false); } catch { }
            statusText.Text = Loc.T("Перезапуск...", "Restarting...");
            ShowToast(Loc.T("Обновление установлено", "Update installed"), Loc.T("Перезапускаем X360Gram...", "Restarting X360Gram..."));
            await Task.Delay(500);
            XboxApp.Restart();
            return;
        }

        isInstallingUpdate = false;
        UpdateStatusBadge();
        ShowToast(
            Loc.T("Ошибка обновления", "Update failed"),
            string.IsNullOrWhiteSpace(error) ? Loc.T("Не удалось установить обновление", "Failed to install update") : error);
    }

    async Task DownloadReleaseAssetAsync(string url, string destDir, string fileName)
    {
        ShowToast(Loc.T("Загрузка релиза", "Downloading release"), fileName);
        int lastPct = -1;
        long lastUiMs = 0;

        var (savedPath, error) = await UpdateChecker.DownloadAssetAsync(
            url,
            destDir,
            fileName,
            service.Config,
            (done, total) =>
            {
                int pct = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : -1;
                long now = Environment.TickCount64;
                if (pct == lastPct && now - lastUiMs < 250)
                    return;
                lastPct = pct;
                lastUiMs = now;
                Dispatcher.UIThread.Post(() =>
                {
                    statusText.Text = pct >= 0
                        ? Loc.T($"Обновление {pct}%...", $"Update {pct}%...")
                        : Loc.T($"Обновление {FileBrowserOverlay.FormatFileSize(done)}...", $"Update {FileBrowserOverlay.FormatFileSize(done)}...");
                });
            });

        UpdateStatusBadge();
        if (!string.IsNullOrEmpty(savedPath))
            ShowToast(Loc.T("Релиз скачан", "Release downloaded"), Path.GetFileName(savedPath));
        else
            ShowToast(Loc.T("Ошибка загрузки", "Download failed"), string.IsNullOrWhiteSpace(error) ? Loc.T("Не удалось скачать файл", "Failed to download file") : error);
    }

    async Task ClearMediaCacheFromSettingsAsync()
    {
        DisposeAllPhotoBitmaps();
        await Task.Run(service.ClearMediaCache);
        await RefreshSettingsCacheBreakdownAsync();
        ShowToast("X360Gram", Loc.T("Кэш фото и медиа очищен", "Photo and media cache cleared"));
    }

    void UpdateSettingsConnectionStatus()
    {
        if (service.SyncState == SyncPhase.Connecting || service.SyncState == SyncPhase.Offline || service.State == LoginState.Connecting)
            profileStatusText.Text = Loc.T("соединение...", "connecting...");
        else if (service.SyncState == SyncPhase.Updating)
            profileStatusText.Text = Loc.T("обновление...", "updating...");
        else if (service.IsUsingProxy)
            profileStatusText.Text = Loc.T($"в сети · {service.ProxyLabel}", $"online · {service.ProxyLabel}");
        else
            profileStatusText.Text = Loc.T("в сети", "online");
    }

    void RenderSettingsScreen()
    {
        string displayName = string.IsNullOrWhiteSpace(service.AccountName) ? Loc.T("Аккаунт Telegram", "Telegram Account") : service.AccountName;
        profileNameText.Text = displayName;
        UpdateSettingsConnectionStatus();

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(service.AccountUsername))
            metaParts.Add($"@{service.AccountUsername}");
        if (!string.IsNullOrWhiteSpace(service.AccountPhone))
            metaParts.Add($"+{service.AccountPhone.TrimStart('+')}");
        if (service.AccountUserId != 0)
            metaParts.Add($"ID {service.AccountUserId}");
        profileMetaText.Text = string.Join("   ·   ", metaParts);

        if (service.AccountUserId != 0 && avatarBrushes.TryGetValue(service.AccountUserId, out ImageBrush? myBrush))
        {
            ApplyBrushToAvatar(profileAvatarBorder, profileAvatarInitials, myBrush);
        }
        else
        {
            profileAvatarBorder.Background = AppTheme.Current.BadgeBlue;
            profileAvatarInitials.Text = TextSanitizer.BuildInitials(displayName);
            profileAvatarInitials.IsVisible = true;
            if (service.AccountHasPhoto && service.AccountUserId != 0)
                _ = LoadProfileAvatarAsync(service.AccountUserId, service.AccountPhotoId);
        }

        settingsEntries.Clear();
        settingsItemsPanel.Children.Clear();
        StackPanel? currentSectionStack = null;

        void AddSection(string title)
        {
            settingsItemsPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = AppTheme.Fs(12),
                FontWeight = FontWeight.Bold,
                Foreground = AppTheme.Current.Accent,
                Margin = new Thickness(10, 12, 0, 4),
            });

            currentSectionStack = new StackPanel { Spacing = 4 };
            settingsItemsPanel.Children.Add(new Border
            {
                Background = AppTheme.Current.FieldBg,
                BorderBrush = AppTheme.Current.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                Child = currentSectionStack,
            });
        }

        void AddEntry(MenuRowEntry entry)
        {
            int idx = settingsEntries.Count;
            settingsEntries.Add(entry);
            Border row = BuildMenuRow(entry, idx == selectedSettingsIndex);
            entry.RowBorder = row;
            if (currentSectionStack is not null)
                currentSectionStack.Children.Add(row);
            else
                settingsItemsPanel.Children.Add(row);
        }

        AddSection(Loc.T("ВНЕШНИЙ ВИД", "APPEARANCE"));
        AddEntry(new MenuRowEntry(Loc.T("Язык", "Language"), () => Loc.LanguageLabel(service.Config.Language), CycleLanguageAsync));
        AddEntry(new MenuRowEntry(Loc.T("Тема оформления", "Theme"), () => AppTheme.ThemeLabel(service.Config.Theme), CycleThemeAsync));
        AddEntry(new MenuRowEntry(Loc.T("Размер шрифта", "Font size"), () => AppTheme.FontScaleLabel(service.Config.FontScale), CycleFontScaleAsync));
        AddEntry(new MenuRowEntry(
            Loc.T("Обои чата", "Chat wallpaper"),
            () => string.IsNullOrWhiteSpace(service.Config.ChatWallpaperPath)
                ? Loc.T("По умолчанию", "Default")
                : Path.GetFileName(service.Config.ChatWallpaperPath),
            PickChatWallpaperAsync));
        if (!string.IsNullOrWhiteSpace(service.Config.ChatWallpaperPath))
        {
            AddEntry(new MenuRowEntry(
                Loc.T("Затемнение обоев", "Wallpaper dim"),
                () => $"{Math.Clamp(service.Config.WallpaperDimPercent, 20, 90)}%",
                CycleWallpaperDimAsync));
            AddEntry(new MenuRowEntry(
                Loc.T("Убрать обои", "Remove wallpaper"),
                () => Loc.T("Сброс", "Reset"),
                ClearChatWallpaperAsync));
        }

        AddSection(Loc.T("СЕТЬ И ДАННЫЕ", "NETWORK & DATA"));
        AddEntry(new MenuRowEntry(Loc.T("Автозагрузка фото", "Auto-load photos"), () => service.Config.AutoLoadPhotos ? Loc.T("Включена", "On") : Loc.T("Только по A", "Manual (A)"), () =>
        {
            service.Config.AutoLoadPhotos = !service.Config.AutoLoadPhotos;
            service.SaveConfig(service.Config, resetClient: false);
            RenderSettingsScreen();
            return Task.CompletedTask;
        }, toggleGetter: () => service.Config.AutoLoadPhotos));
        AddEntry(new MenuRowEntry(Loc.T("Уведомления", "Notifications"), () => service.Config.NotificationsEnabled ? Loc.T("Включены", "On") : Loc.T("Выключены", "Off"), () =>
        {
            service.Config.NotificationsEnabled = !service.Config.NotificationsEnabled;
            service.SaveConfig(service.Config, resetClient: false);
            RenderSettingsScreen();
            return Task.CompletedTask;
        }, toggleGetter: () => service.Config.NotificationsEnabled));
        AddEntry(new MenuRowEntry(
            Loc.T("Позиция уведомлений", "Notification position"),
            () => NotificationPositionLabel(service.Config.NotificationPosition),
            () =>
            {
                service.Config.NotificationPosition = service.Config.NotificationPosition switch
                {
                    "topRight" => "bottomRight",
                    "bottomRight" => "bottomLeft",
                    "bottomLeft" => "topLeft",
                    _ => "topRight",
                };
                service.SaveConfig(service.Config, resetClient: false);
                ApplySystemNotificationPosition();
                RenderSettingsScreen();
                ShowToast("X360Gram", NotificationPositionLabel(service.Config.NotificationPosition));
                return Task.CompletedTask;
            }));
        AddEntry(new MenuRowEntry(
            Loc.T("Прокси (SOCKS5)", "Proxy (SOCKS5)"),
            () => service.IsUsingProxy ? service.ProxyLabel : Loc.T("Выключен", "Off"),
            ToggleProxyDirectFromSettingsAsync,
            toggleGetter: () => service.IsUsingProxy));
        AddEntry(new MenuRowEntry(
            Loc.T("Настройки прокси", "Proxy settings"),
            () => string.IsNullOrWhiteSpace(service.Config.ProxyUrl) ? Loc.T("Не задан", "Not set") : service.Config.ProxyUrl,
            () =>
            {
                OpenProxyModal();
                return Task.CompletedTask;
            }));
        AddSection(Loc.T("ХРАНИЛИЩЕ И КЭШ", "STORAGE & CACHE"));
        AddEntry(new MenuRowEntry(
            Loc.T("Кэш по типам", "Cache breakdown"),
            () => Loc.T(
                $"Ав: {FormatBytes(cachedBreakdown.Avatars)} · Фото: {FormatBytes(cachedBreakdown.Photos)} · Медиа: {FormatBytes(cachedBreakdown.Media)} · Ист: {FormatBytes(cachedBreakdown.Messages)}",
                $"Av: {FormatBytes(cachedBreakdown.Avatars)} · Ph: {FormatBytes(cachedBreakdown.Photos)} · Media: {FormatBytes(cachedBreakdown.Media)} · Hist: {FormatBytes(cachedBreakdown.Messages)}"),
            () => RefreshSettingsCacheBreakdownAsync()));
        AddEntry(new MenuRowEntry(Loc.T("Лимит автоочистки", "Auto-clean limit"), () => FormatCacheLimitLabel(service.Config.CacheLimitMb), CycleCacheLimitAsync));
        AddEntry(new MenuRowEntry(Loc.T("Очистить фото и медиа", "Clear photos & media"), () => FormatBytes(cachedBreakdown.Photos + cachedBreakdown.Media), ClearMediaCacheFromSettingsAsync));
        AddEntry(new MenuRowEntry(Loc.T("Очистить весь кэш", "Clear all cache"), () => FormatBytes(cachedBreakdown.Total), ClearCacheFromSettingsAsync));

        AddSection(Loc.T("ДИАГНОСТИКА (XBOX 360)", "DIAGNOSTICS (XBOX 360)"));
        AddEntry(new MenuRowEntry(
            Loc.T("Память (RAM / GC)", "Memory (RAM / GC)"),
            () => Loc.T(
                $"{(GC.GetTotalMemory(false) / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture)} МБ · {avatarBitmaps.Count} ав. / {photoThumbBitmaps.Count} фото / {chatCache.Count} чат.",
                $"{(GC.GetTotalMemory(false) / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture)} MB · {avatarBitmaps.Count} av. / {photoThumbBitmaps.Count} ph. / {chatCache.Count} ch."),
            () =>
            {
                GC.Collect();
                RenderSettingsScreen();
                ShowToast("X360Gram", Loc.T("Сборка мусора выполнена", "Garbage collection complete"));
                return Task.CompletedTask;
            }));

        AddSection(Loc.T("О ПРИЛОЖЕНИИ", "ABOUT"));
        AddEntry(new MenuRowEntry(
            Loc.T("Проверить обновления", "Check for updates"),
            () => UpdateChecker.CurrentVersion,
            CheckForUpdatesAsync));

        AddSection(Loc.T("АККАУНТ", "ACCOUNT"));
        AddEntry(new MenuRowEntry(Loc.T("Выйти из аккаунта", "Log out"), () => Loc.T("Удалить сессию", "Delete session"), PerformLogoutAsync, isDanger: true));

        EnsureSelectedSettingVisible();
    }

    async Task<Bitmap?> DecodeBitmapFromFileAsync(string path, int targetWidth, CancellationToken ct = default)
    {
        await bitmapDecodeSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await Task.Run<Bitmap?>(() =>
            {
                ct.ThrowIfCancellationRequested();
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096);
                try
                {
                    Bitmap decoded = Bitmap.DecodeToWidth(fs, targetWidth, BitmapInterpolationMode.MediumQuality);
                    if (decoded is not null)
                        return decoded;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Fall back to direct decode below.
                }

                fs.Position = 0;
                return new Bitmap(fs);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DecodeBitmap] fail {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
        finally
        {
            bitmapDecodeSemaphore.Release();
        }
    }

    async Task LoadProfileAvatarAsync(long userId, long photoId)
    {
        try
        {
            string? path = await service.GetAvatarFilePathAsync(userId, photoId);
            if (string.IsNullOrEmpty(path))
                return;

            Bitmap? bmp = await DecodeBitmapFromFileAsync(path, 64);
            if (bmp is null)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                ImageBrush brush = CacheAvatarBitmap(userId, bmp);
                ApplyBrushToAvatar(profileAvatarBorder, profileAvatarInitials, brush);
            });
        }
        catch
        {
        }
    }

    string FormatCacheSize() => FormatBytes(service.GetDiskCacheSizeBytes());

    static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} {Loc.T("Б", "B")}";
        if (bytes < 1024 * 1024)
            return $"{(bytes / 1024.0).ToString("F0", CultureInfo.InvariantCulture)} {Loc.T("КБ", "KB")}";
        return $"{(bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture)} {Loc.T("МБ", "MB")}";
    }

    Task ClearCacheFromSettingsAsync()
    {
        service.ClearDiskCache();
        DisposeAllPhotoBitmaps();
        ClearChatHistoryCache();
        isMultiSelectMode = false;
        selectedMessageIds.Clear();
        revealedSpoilerMsgIds.Clear();
        RenderSettingsScreen();
        return Task.CompletedTask;
    }

    async Task PerformLogoutAsync()
    {
        StopVoicePlayback();
        avatarQueueTimer.Stop();
        reconnectCts?.Cancel();
        proxyReconnectCts?.Cancel();
        globalSearchCts?.Cancel();
        connectionWatchTimer.Stop();
        mediaPickerOverlay.Close();
        sharedMediaOverlay.Close();
        mediaPlayerOverlay.Close();
        fileBrowserOverlay.Close();
        chatWallpaperImage.Source = null;
        chatWallpaperBitmap?.Dispose();
        chatWallpaperBitmap = null;
        ClosePhotoViewer();
        ResetPhotoState();
        DisposeAllPhotoBitmaps();
        ResetAvatarBitmaps();
        ClearChatHistoryCache();
        isMultiSelectMode = false;
        selectedMessageIds.Clear();
        revealedSpoilerMsgIds.Clear();
        folderChatCache.Clear();
        folderSelectedChatIds.Clear();
        folderTabUis.Clear();
        renderedActiveFolderIndex = -1;

        await service.LogoutAsync();

        allChats.Clear();
        chats.Clear();
        folders.Clear();
        folderUnreadCounts.Clear();
        loadedMessages.Clear();
        outgoingReadIndicators.Clear();
        activeChatId = 0;
        activeChatIsChannel = false;
        activeChatCanSend = false;
        activeChatNotMember = false;
        activePinnedMessageId = 0;
        activeCommentThread = null;
        activeForumTopic = null;
        activeChatIsForum = false;
        pinnedBarLabel.Text = Loc.T("Закреплено", "Pinned");
        composeBar.IsVisible = false;
        joinChannelBar.IsVisible = false;
        selectedMessageIndex = -1;
        searchQuery = "";
        chatListGrid.Items = Array.Empty<object>();
        foldersPanel.Children.Clear();
        folderTabs.Clear();
        messagesPanel.Children.Clear();

        ShowAuth(service.HasCredentials() ? AuthStep.Method : AuthStep.ApiKeys);
    }

    Task CycleLanguageAsync()
    {
        service.Config.Language = Loc.NextLanguageKey(service.Config.Language);
        service.SaveConfig(service.Config, resetClient: false);
        ApplyLanguageLive();
        return Task.CompletedTask;
    }

    void ApplyLanguageLive()
    {
        Loc.Apply(service.Config.Language);
        ApplyLanguageToLayout();

        for (int i = 0; i < folders.Count; i++)
        {
            if (folders[i].IsAllChats)
                folders[i].Title = Loc.T("Все", "All");
            else if (folders[i].IsArchive)
                folders[i].Title = Loc.T("Архив", "Archive");
        }

        for (int i = 0; i < allChats.Count; i++)
        {
            ChatItem c = allChats[i];
            if ((c.IsGroup || c.IsChannel) && c.ParticipantsCount > 0)
            {
                c.Subtitle = TelegramService.FormatMembersSubtitle(c.ParticipantsCount, c.OnlineCount, c.IsChannel);
                if (c.Id == activeChatId)
                {
                    baseChatSubtitle = c.Subtitle;
                    if (!typingTimer.IsEnabled)
                        chatHeaderSubtitle.Text = c.Subtitle;
                }
            }
        }

        UpdateAuthProxyChip();
        UpdateStatusBadge();
        UpdateFooterLegend();

        if (currentScreen == ScreenMode.Auth)
        {
            int savedIdx = selectedAuthIndex;
            ShowAuth(authStep);
            if (savedIdx >= 0 && savedIdx < authEntries.Count)
            {
                selectedAuthIndex = savedIdx;
                if (authStep == AuthStep.QrCode)
                    HighlightMenuList(authEntries, selectedAuthIndex);
                else
                    RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
            }
        }
        else if (currentScreen == ScreenMode.Settings)
        {
            RenderSettingsScreen();
        }
        else
        {
            RenderFoldersBar(forceRebuild: true);
            if (IsInCommentThread && activeCommentThread is { } thread)
            {
                chatHeaderTitle.Text = Loc.T("Комментарии", "Comments");
                baseChatSubtitle = FormatCommentsHeaderSubtitle(thread.ChannelChat.Title, thread.TotalCount);
                chatHeaderSubtitle.Text = baseChatSubtitle;
                pinnedBarLabel.Text = thread.ChannelChat.Title;
            }
            if (loadedMessages.Count > 0)
                RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
        }
    }

    Task CycleThemeAsync()
    {
        service.Config.Theme = AppTheme.NextThemeKey(service.Config.Theme);
        service.SaveConfig(service.Config, resetClient: false);
        ApplyThemeLive();
        return Task.CompletedTask;
    }

    Task CycleFontScaleAsync()
    {
        service.Config.FontScale = AppTheme.NextFontScaleKey(service.Config.FontScale);
        service.SaveConfig(service.Config, resetClient: false);
        ApplyThemeLive();
        return Task.CompletedTask;
    }

    void ApplyThemeLive()
    {
        AppTheme.Apply(service.Config.Theme, service.Config.FontScale);
        Loc.Apply(service.Config.Language);
        ApplyThemeToLayout();
        chatTileTemplate.ApplyTheme();
        UpdatePanelFocus();
        UpdateStatusBadge();
        RenderFoldersBar(forceRebuild: true);
        if (currentScreen == ScreenMode.Settings)
            RenderSettingsScreen();
        if (loadedMessages.Count > 0)
            RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
    }

    void RenderMenuList(StackPanel container, List<MenuRowEntry> entries, int selectedIndex)
    {
        container.Children.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            MenuRowEntry entry = entries[i];
            Border row = BuildMenuRow(entry, i == selectedIndex);
            entry.RowBorder = row;
            container.Children.Add(row);
        }
    }

    Border BuildMenuRow(MenuRowEntry entry, bool selected)
    {
        ThemePalette p = AppTheme.Current;

        if (entry.IsAction)
        {
            IBrush bg = entry.IsDanger ? DangerBgBrush : (entry.IsPrimary ? p.ActionGreen : p.BgHeader);
            return new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(18, 11),
                Background = bg,
                BorderBrush = selected ? p.Accent : Brushes.Transparent,
                BorderThickness = new Thickness(2),
                Child = new TextBlock
                {
                    Text = entry.Label,
                    FontSize = AppTheme.Fs(16),
                    FontWeight = FontWeight.SemiBold,
                    Foreground = entry.IsDanger ? DangerTextBrush : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
        }

        string rawValue = entry.ValueGetter();
        string displayValue = string.IsNullOrEmpty(rawValue)
            ? entry.Placeholder
            : entry.IsSecret ? new string('•', Math.Min(rawValue.Length, 16)) : rawValue;

        var valueBlock = new TextBlock
        {
            Text = displayValue,
            FontSize = AppTheme.Fs(15),
            Foreground = entry.IsDanger
                ? DangerTextBrush
                : (string.IsNullOrEmpty(rawValue) ? p.TextMuted : Brushes.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = entry.IsReadOnlyInfo ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") };
        var labelBlock = new TextBlock
        {
            Text = entry.Label,
            FontSize = AppTheme.Fs(15),
            FontWeight = FontWeight.SemiBold,
            Foreground = entry.IsDanger ? DangerTextBrush : Brushes.Gainsboro,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(labelBlock, 0);
        rowGrid.Children.Add(labelBlock);

        if (entry.ToggleGetter is not null)
        {
            bool isOn = entry.ToggleGetter();
            var toggleTrack = new Border
            {
                Width = 44,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = isOn ? p.Accent : p.BorderSubtle,
                Padding = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Background = Brushes.White,
                    HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { valueBlock, toggleTrack },
            };
            Grid.SetColumn(rightStack, 1);
            rowGrid.Children.Add(rightStack);
        }
        else
        {
            Grid.SetColumn(valueBlock, 1);
            rowGrid.Children.Add(valueBlock);
        }

        IBrush bgRow = entry.IsDanger
            ? (selected ? new SolidColorBrush(Color.FromArgb(0x66, 0xC6, 0x28, 0x28)) : DangerBgBrush)
            : (selected ? p.FieldFocusedBg : p.FieldBg);

        return new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(16, 10),
            Background = bgRow,
            BorderBrush = selected ? (entry.IsDanger ? DangerTextBrush : p.Accent) : p.BorderSubtle,
            BorderThickness = new Thickness(selected ? 2 : 1),
            Child = rowGrid,
        };
    }

    void HighlightMenuList(List<MenuRowEntry> entries, int selectedIndex)
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < entries.Count; i++)
        {
            MenuRowEntry entry = entries[i];
            bool selected = i == selectedIndex;
            if (entry.IsAction)
            {
                entry.RowBorder.BorderBrush = selected ? p.Accent : Brushes.Transparent;
            }
            else if (entry.IsDanger)
            {
                entry.RowBorder.Background = selected
                    ? new SolidColorBrush(Color.FromArgb(0x66, 0xC6, 0x28, 0x28))
                    : DangerBgBrush;
                entry.RowBorder.BorderBrush = selected ? DangerTextBrush : p.BorderSubtle;
                entry.RowBorder.BorderThickness = new Thickness(selected ? 2 : 1);
            }
            else
            {
                entry.RowBorder.Background = selected ? p.FieldFocusedBg : p.FieldBg;
                entry.RowBorder.BorderBrush = selected ? p.Accent : p.BorderSubtle;
                entry.RowBorder.BorderThickness = new Thickness(selected ? 2 : 1);
            }
        }
    }

    void EnsureSelectedSettingVisible()
    {
        if (selectedSettingsIndex >= 0 && selectedSettingsIndex < settingsEntries.Count)
            settingsScroll.EnsureChildVisible(settingsEntries[selectedSettingsIndex].RowBorder, padding: 12);
    }

    // ==================== CHATS & FOLDERS ====================

    void OnChatSelectionChanged(object? sender, EventArgs e)
    {
        selectedChatIndex = chatListGrid.SelectedIndex;
        if (selectedChatIndex >= 0 && selectedChatIndex < chats.Count && string.IsNullOrWhiteSpace(searchQuery))
            folderSelectedChatIds[selectedFolderIndex] = chats[selectedChatIndex].Id;

        if (avatarLoadCts is not null && selectedChatIndex >= 0)
            ScheduleAvatarsForRange(selectedChatIndex, 6);
    }

    void ScheduleAvatarsForRange(int startIndex, int count)
    {
        pendingAvatarStartIndex = startIndex;
        pendingAvatarCount = count;
        avatarQueueTimer.Stop();
        avatarQueueTimer.Start();
    }

    void OnServiceSyncStateChanged(SyncPhase phase)
    {
        Dispatcher.UIThread.Post(UpdateStatusBadge);
    }

    void OnServiceChatMuteChanged(long chatId, bool isMuted)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ChatItem? chat = null;
            for (int i = 0; i < allChats.Count; i++)
            {
                if (allChats[i].Id == chatId)
                {
                    chat = allChats[i];
                    break;
                }
            }

            if (chat is null || chat.IsMuted == isMuted)
                return;

            chat.IsMuted = isMuted;
            chatTileTemplate.UpdateChatRow(chat);
            if (folders.Any(f => f.ExcludeMuted))
            {
                RebuildFolderCaches();
                UpdateFolderUnreadBadges();
            }
            service.SaveCachedDialogs(allChats, folders);
        });
    }

    static string FormatCommentsHeaderSubtitle(string channelTitle, int count) =>
        count > 0
            ? Loc.T($"{channelTitle} · {TelegramService.FormatCompactCount(count)} коммент.", $"{channelTitle} · {TelegramService.FormatCompactCount(count)} comments")
            : channelTitle;

    async Task OpenCommentsThreadAsync(MessageItem postMsg)
    {
        if (activeChatId == 0)
            return;

        ChatItem? channelChat = null;
        for (int i = 0; i < chats.Count; i++)
        {
            if (chats[i].Id == activeChatId)
            {
                channelChat = chats[i];
                break;
            }
        }
        if (channelChat is null)
        {
            for (int i = 0; i < allChats.Count; i++)
            {
                if (allChats[i].Id == activeChatId)
                {
                    channelChat = allChats[i];
                    break;
                }
            }
        }
        if (channelChat is null)
            return;

        if (!IsInCommentThread)
            SyncActiveChatToCache();

        var thread = new CommentThreadContext
        {
            ChannelId = channelChat.Id,
            ChannelChat = channelChat,
            PostMessage = postMsg,
            ReturnPostMessageId = postMsg.Id,
            TotalCount = postMsg.RepliesCount,
        };
        activeCommentThread = thread;
        int reqSeq = ++chatOpenRequestSeq;

        chatHeaderTitle.Text = Loc.T("Комментарии", "Comments");
        baseChatSubtitle = FormatCommentsHeaderSubtitle(channelChat.Title, postMsg.RepliesCount);
        chatHeaderSubtitle.Text = baseChatSubtitle;
        chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
        ApplyHeaderAvatar(channelChat);

        pinnedBarLabel.Text = channelChat.Title;
        string postSnippet = !string.IsNullOrWhiteSpace(postMsg.Text)
            ? postMsg.Text.Replace('\n', ' ')
            : (!string.IsNullOrWhiteSpace(postMsg.MediaBadge) ? postMsg.MediaBadge : Loc.T("Пост канала", "Channel post"));
        pinnedBarText.Text = postSnippet;
        pinnedBar.IsVisible = true;
        activePinnedMessageId = 0;

        activeChatIsGroup = true;
        activeChatIsChannel = false;
        activeChatCanSend = false;
        composeBar.IsVisible = false;
        outgoingReadIndicators.Clear();
        selectedMessageIndex = -1;
        focusOnReplyQuote = false;
        jumpReturnStack.Clear();
        oldestLoadedMessageId = 0;
        hasMoreHistory = false;
        hasNewerHistory = false;
        isLoadingOlderMessages = false;
        isLoadingNewerMessages = false;
        ClearJumpFlash();
        typingTimer.Stop();

        loadedMessages.Clear();
        loadingOlderBanner.IsVisible = false;
        ClearMessageVisualTree();
        ResetPhotoState(disposeBitmaps: true);
        photoLoadCts = new CancellationTokenSource();
        messagesPanel.Children.Add(loadingOlderBanner);
        messagesPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("Загрузка комментариев...", "Loading comments..."),
            FontSize = AppTheme.Fs(15),
            Foreground = AppTheme.Current.TextMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
        });
        messagesScroll.ScrollToBottom();
        SetFocusOnMessages(true);

        var (discChatId, discRootMsgId, totalCount, comments) = await service.GetPostCommentsAsync(channelChat.Id, (int)postMsg.Id, limit: HistoryPageSize);
        if (reqSeq != chatOpenRequestSeq || !ReferenceEquals(activeCommentThread, thread))
            return;

        thread.DiscussionChatId = discChatId;
        thread.DiscussionRootMsgId = discRootMsgId;
        thread.TotalCount = Math.Max(totalCount, comments.Count);

        activeChatId = discChatId != 0 ? discChatId : channelChat.Id;
        activeChatCanSend = discChatId != 0 && discRootMsgId != 0 && service.CanSendMessages(discChatId);
        composeBar.IsVisible = activeChatCanSend;

        baseChatSubtitle = FormatCommentsHeaderSubtitle(channelChat.Title, thread.TotalCount);
        chatHeaderSubtitle.Text = baseChatSubtitle;

        if (comments.Count > 0)
        {
            loadedMessages.AddRange(comments);
            selectedMessageIndex = loadedMessages.Count - 1;
            oldestLoadedMessageId = (int)comments[0].Id;
            hasMoreHistory = comments.Count > 0 && oldestLoadedMessageId > 1;
            RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
        }
        else
        {
            messagesPanel.Children.Clear();
            messagesPanel.Children.Add(loadingOlderBanner);
            var emptyStack = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 32, 0, 0),
            };
            emptyStack.Children.Add(new TextBlock
            {
                Text = Loc.T("Пока нет комментариев", "No comments yet"),
                FontSize = AppTheme.Fs(16),
                FontWeight = FontWeight.SemiBold,
                Foreground = AppTheme.Current.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            if (activeChatCanSend)
            {
                emptyStack.Children.Add(new TextBlock
                {
                    Text = Loc.T("Нажмите START, чтобы написать первый комментарий", "Press START to write the first comment"),
                    FontSize = AppTheme.Fs(14),
                    Foreground = AppTheme.Current.TextMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }
            messagesPanel.Children.Add(emptyStack);
        }

        UpdateFooterLegend();
    }

    void CloseCommentThread()
    {
        if (activeCommentThread is not { } thread)
            return;

        activeCommentThread = null;
        activeForumTopic = null;
        activeChatIsForum = false;
        pinnedBarLabel.Text = Loc.T("Закреплено", "Pinned");
        ++chatOpenRequestSeq;

        ChatItem channelChat = thread.ChannelChat;
        activeChatId = thread.ChannelId;
        activeChatIsGroup = channelChat.IsGroup;
        activeChatIsChannel = channelChat.IsChannel;
        activeChatCanSend = channelChat.CanSendMessages;
        composeBar.IsVisible = activeChatCanSend;
        outgoingReadIndicators.Clear();
        baseChatSubtitle = channelChat.Subtitle;
        chatHeaderTitle.Text = channelChat.Title;
        chatHeaderSubtitle.Text = channelChat.Subtitle;
        chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
        ApplyHeaderAvatar(channelChat);
        ClearJumpFlash();
        ClearMessageVisualTree();
        ResetPhotoState(disposeBitmaps: true);
        photoLoadCts = new CancellationTokenSource();
        typingTimer.Stop();
        focusOnReplyQuote = false;
        jumpReturnStack.Clear();
        hasNewerHistory = false;
        isLoadingOlderMessages = false;
        isLoadingNewerMessages = false;
        loadingOlderBanner.IsVisible = false;

        if (chatCache.TryGetValue(thread.ChannelId, out CachedChatState? cached) && cached.Messages.Count > 0)
        {
            loadedMessages.Clear();
            loadedMessages.AddRange(cached.Messages);
            oldestLoadedMessageId = cached.OldestLoadedMessageId;
            hasMoreHistory = cached.HasMoreHistory;
            ApplyPinnedBarState(cached.PinnedMessageId, cached.PinnedText);

            int postIdx = FindLoadedMessageIndexById(thread.ReturnPostMessageId);
            selectedMessageIndex = postIdx >= 0 ? postIdx : loadedMessages.Count - 1;
            RebuildMessageViews(preserveScroll: false, scrollToBottom: false);
            if (selectedMessageIndex >= 0 && selectedMessageIndex < messageBubbleBorders.Count)
                messagesScroll.EnsureChildVisible(messageBubbleBorders[selectedMessageIndex], padding: 48);

            SetFocusOnMessages(true);
            UpdateFooterLegend();
        }
        else
        {
            int chatIdx = chats.FindIndex(c => c.Id == thread.ChannelId);
            if (chatIdx >= 0)
            {
                chatListGrid.SelectedIndex = chatIdx;
                selectedChatIndex = chatIdx;
            }
            _ = OpenSelectedChatAsync();
        }
    }

    async Task SendCommentAndRefreshAsync(CommentThreadContext thread, string text, MessageItem? replyTo)
    {
        statusText.Text = Loc.T("Отправка...", "Sending...");
        int replyId = replyTo is not null ? (int)replyTo.Id : thread.DiscussionRootMsgId;
        MessageItem? sent = await service.SendMessageAsync(thread.DiscussionChatId, text, replyId);
        if (sent is not null)
        {
            if (replyTo is not null)
            {
                sent.ReplySender = replyTo.Sender;
                sent.ReplySnippet = !string.IsNullOrWhiteSpace(replyTo.Text) ? replyTo.Text.Replace('\n', ' ') : replyTo.MediaBadge;
            }
            else
            {
                sent.ReplyToMsgId = 0;
            }

            thread.PostMessage.RepliesCount++;
            thread.TotalCount++;

            if (ReferenceEquals(activeCommentThread, thread))
            {
                baseChatSubtitle = FormatCommentsHeaderSubtitle(thread.ChannelChat.Title, thread.TotalCount);
                chatHeaderSubtitle.Text = baseChatSubtitle;

                if (!loadedMessages.Any(m => m.Id == sent.Id))
                {
                    if (loadedMessages.Count == 0)
                    {
                        loadedMessages.Add(sent);
                        selectedMessageIndex = 0;
                        RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
                    }
                    else
                    {
                        loadedMessages.Add(sent);
                        selectedMessageIndex = loadedMessages.Count - 1;
                        AppendSingleMessage(sent, scrollToBottom: true);
                    }
                }
            }

            UpdateStatusBadge();
            UpdateFooterLegend();
        }
        else
        {
            string err = string.IsNullOrWhiteSpace(service.LastError)
                ? Loc.T("Не удалось отправить комментарий", "Failed to send comment")
                : service.LastError;
            statusText.Text = err;
            ShowToast(Loc.T("Ошибка", "Error"), err);
        }
    }

    Control BuildInlineButtonsPreview(List<List<InlineButtonItem>> rows)
    {
        ThemePalette p = AppTheme.Current;
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        foreach (List<InlineButtonItem> row in rows)
        {
            var grid = new Grid();
            for (int c = 0; c < row.Count; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));

            for (int c = 0; c < row.Count; c++)
            {
                var btn = new Border
                {
                    Background = p.ReplyBg,
                    BorderBrush = p.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5),
                    Margin = new Thickness(c > 0 ? 4 : 0, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = row[c].Text,
                        FontSize = AppTheme.Fs(12),
                        FontWeight = FontWeight.SemiBold,
                        Foreground = p.Accent,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                };
                Grid.SetColumn(btn, c);
                grid.Children.Add(btn);
            }
            stack.Children.Add(grid);
        }
        return stack;
    }

    void OpenInlineButtonsModal(MessageItem msg)
    {
        if (msg.InlineButtons is not { Count: > 0 } rows)
            return;

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = Loc.T("Кнопки сообщения", "Message buttons");
        actionModalSubtitle.Text = string.IsNullOrWhiteSpace(msg.Text) ? msg.Sender : msg.Text.Replace('\n', ' ');

        foreach (List<InlineButtonItem> row in rows)
        {
            foreach (InlineButtonItem btn in row)
            {
                InlineButtonItem captured = btn;
                string hint = captured.Kind switch
                {
                    InlineButtonKind.Url => Loc.T("Ссылка", "Link"),
                    InlineButtonKind.Copy => Loc.T("Текст", "Copy"),
                    InlineButtonKind.SwitchInline => "Inline",
                    _ => "",
                };

                actionEntries.Add(new MenuRowEntry(captured.Text, () => hint, async () =>
                {
                    CloseActionModal();
                    switch (captured.Kind)
                    {
                        case InlineButtonKind.Callback when captured.CallbackData is not null:
                            {
                                var res = await service.ClickInlineCallbackAsync(activeChatId, (int)msg.Id, captured.CallbackData);
                                string toastText = !string.IsNullOrWhiteSpace(res.Message)
                                    ? res.Message
                                    : (res.Ok ? Loc.T("Готово", "Done") : Loc.T("Ошибка нажатия кнопки", "Button request failed"));
                                ShowToast(res.IsAlert ? Loc.T("Ответ бота", "Bot alert") : (res.Ok ? "X360Gram" : Loc.T("Ошибка", "Error")), toastText);
                                break;
                            }
                        case InlineButtonKind.Url:
                            ShowToast(Loc.T("Ссылка", "Link"), string.IsNullOrWhiteSpace(captured.UrlOrText) ? captured.Text : captured.UrlOrText);
                            break;
                        case InlineButtonKind.Copy:
                            ShowToast(Loc.T("Текст", "Copy"), string.IsNullOrWhiteSpace(captured.UrlOrText) ? captured.Text : captured.UrlOrText);
                            break;
                        default:
                            ShowToast(Loc.T("Кнопка", "Button"), Loc.T("Этот тип кнопки пока не поддерживается на Xbox 360", "This button type is not supported on Xbox 360 yet"));
                            break;
                    }
                }));
            }
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    Control BuildPollControl(PollData poll)
    {
        ThemePalette p = AppTheme.Current;
        bool showResults = poll.HasVoted || poll.IsClosed;
        string typeLabel = poll.IsQuiz ? Loc.T("Викторина", "Quiz") : poll.IsClosed ? Loc.T("Опрос завершён", "Final results") : Loc.T("Опрос", "Poll");
        string votersLabel = poll.TotalVoters > 0
            ? Loc.T($"{typeLabel} · {TelegramService.FormatCompactCount(poll.TotalVoters)} голос.", $"{typeLabel} · {TelegramService.FormatCompactCount(poll.TotalVoters)} votes")
            : typeLabel;

        var panel = new StackPanel { Spacing = 6, MinWidth = 310, MaxWidth = 480 };
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(poll.Question) ? Loc.T("Опрос", "Poll") : poll.Question,
            FontSize = AppTheme.Fs(16),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = votersLabel,
            FontSize = AppTheme.Fs(12),
            Foreground = p.TextMuted,
        });

        for (int i = 0; i < poll.Options.Count; i++)
        {
            PollOptionItem opt = poll.Options[i];
            int pct = showResults && poll.TotalVoters > 0
                ? (int)Math.Round(opt.Voters * 100.0 / poll.TotalVoters, MidpointRounding.AwayFromZero)
                : 0;

            var headerDock = new DockPanel { LastChildFill = true };
            if (showResults)
            {
                var pctText = new TextBlock
                {
                    Text = opt.Chosen ? $"{pct}% *" : $"{pct}%",
                    FontSize = AppTheme.Fs(13),
                    FontWeight = FontWeight.Bold,
                    Foreground = opt.Chosen ? p.Accent : Brushes.Gainsboro,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                DockPanel.SetDock(pctText, Dock.Right);
                headerDock.Children.Add(pctText);
            }

            headerDock.Children.Add(new TextBlock
            {
                Text = opt.Text,
                FontSize = AppTheme.Fs(14),
                Foreground = opt.Chosen ? Brushes.White : Brushes.Gainsboro,
                TextWrapping = TextWrapping.Wrap,
            });

            var optStack = new StackPanel { Spacing = 3 };
            optStack.Children.Add(headerDock);

            if (showResults)
            {
                var track = new Border
                {
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Background = p.FieldBg,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    ClipToBounds = true,
                    Child = new Border
                    {
                        Height = 5,
                        CornerRadius = new CornerRadius(2.5),
                        Width = Math.Round(2.8 * Math.Clamp(pct, 0, 100)),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Background = opt.Correct ? OnlineDotBrush : (opt.Chosen ? p.Accent : p.TextMuted),
                    },
                };
                optStack.Children.Add(track);
            }

            panel.Children.Add(new Border
            {
                Background = p.ReplyBg,
                BorderBrush = opt.Chosen ? p.Accent : Brushes.Transparent,
                BorderThickness = new Thickness(opt.Chosen ? 1.5 : 0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6),
                Child = optStack,
            });
        }

        if (!poll.IsClosed)
        {
            panel.Children.Add(new TextBlock
            {
                Text = poll.HasVoted ? Loc.T("A — изменить / отменить голос", "A — change / retract vote") : Loc.T("A — проголосовать", "A — vote"),
                FontSize = AppTheme.Fs(12),
                Foreground = p.Accent,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        return panel;
    }

    void OpenPollVoteModal(MessageItem msg)
    {
        if (msg.Poll is null || msg.Poll.IsClosed)
            return;

        PollData poll = msg.Poll;
        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = string.IsNullOrWhiteSpace(poll.Question) ? Loc.T("Опрос", "Poll") : poll.Question;
        actionModalSubtitle.Text = poll.TotalVoters > 0
            ? Loc.T($"Всего голосов: {TelegramService.FormatCompactCount(poll.TotalVoters)}", $"Total votes: {TelegramService.FormatCompactCount(poll.TotalVoters)}")
            : Loc.T("Выберите вариант ответа", "Select an option");

        foreach (PollOptionItem opt in poll.Options)
        {
            string optKey = opt.Option;
            string label = opt.Chosen ? Loc.T($"{opt.Text}  (выбран)", $"{opt.Text}  (selected)") : opt.Text;
            actionEntries.Add(new MenuRowEntry(label, opt.Chosen, async () =>
            {
                CloseActionModal();
                PollData? updated = await service.VotePollAsync(activeChatId, (int)msg.Id, new[] { optKey });
                if (updated is not null)
                {
                    MergePollUpdate(poll, updated);
                    SyncActiveChatToCache();
                    UpdateSingleMessageView(loadedMessages.IndexOf(msg));
                    ShowToast("X360Gram", Loc.T("Голос учтён", "Vote recorded"));
                }
                else if (!string.IsNullOrWhiteSpace(service.LastError))
                {
                    ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                }
            }));
        }

        if (poll.HasVoted && !poll.IsQuiz)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Отменить голос", "Retract vote"), false, async () =>
            {
                CloseActionModal();
                PollData? updated = await service.VotePollAsync(activeChatId, (int)msg.Id, Array.Empty<string>());
                if (updated is not null)
                {
                    MergePollUpdate(poll, updated);
                    SyncActiveChatToCache();
                    UpdateSingleMessageView(loadedMessages.IndexOf(msg));
                    ShowToast("X360Gram", Loc.T("Голос отменён", "Vote retracted"));
                }
                else if (!string.IsNullOrWhiteSpace(service.LastError))
                {
                    ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                }
            }, isDanger: true));
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    static void MergePollUpdate(PollData target, PollData update)
    {
        if (update.TotalVoters > 0 || update.Options.Count > 0)
            target.TotalVoters = update.TotalVoters;
        if (update.IsClosed)
            target.IsClosed = true;
        if (!string.IsNullOrWhiteSpace(update.Question))
            target.Question = update.Question;

        foreach (PollOptionItem uo in update.Options)
        {
            PollOptionItem? existing = target.Options.Find(o => o.Option == uo.Option);
            if (existing is not null)
            {
                existing.Voters = uo.Voters;
                existing.Chosen = uo.Chosen;
                existing.Correct = uo.Correct;
                if (!string.IsNullOrWhiteSpace(uo.Text))
                    existing.Text = uo.Text;
            }
            else if (!string.IsNullOrWhiteSpace(uo.Text))
            {
                target.Options.Add(uo);
            }
        }
    }

    void OpenReactionPicker(MessageItem msg)
    {
        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = Loc.T("Выберите реакцию", "Choose a reaction");
        actionModalSubtitle.Text = string.IsNullOrWhiteSpace(msg.Text) ? msg.MediaBadge : msg.Text.Replace('\n', ' ');

        foreach (var (emoticon, displayName) in TelegramService.GetQuickReactions())
        {
            string em = emoticon;
            bool chosen = msg.Reactions is not null && msg.Reactions.Exists(r => r.Emoticon == em && r.IsChosen);
            actionEntries.Add(new MenuRowEntry(displayName, chosen, async () =>
            {
                CloseActionModal();
                bool ok = await service.SendReactionAsync(activeChatId, (int)msg.Id, chosen ? null : em);
                if (ok)
                {
                    ApplyLocalReaction(msg, chosen ? null : em);
                    SyncActiveChatToCache();
                    UpdateSingleMessageView(loadedMessages.IndexOf(msg));
                }
                else if (!string.IsNullOrWhiteSpace(service.LastError))
                {
                    ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                }
            }));
        }

        if (msg.Reactions is not null && msg.Reactions.Exists(r => r.IsChosen))
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Убрать реакцию", "Remove reaction"), false, async () =>
            {
                CloseActionModal();
                bool ok = await service.SendReactionAsync(activeChatId, (int)msg.Id, null);
                if (ok)
                {
                    ApplyLocalReaction(msg, null);
                    SyncActiveChatToCache();
                    UpdateSingleMessageView(loadedMessages.IndexOf(msg));
                }
            }, isDanger: true));
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    static void ApplyLocalReaction(MessageItem msg, string? emoticon)
    {
        msg.Reactions ??= new List<ReactionItem>();
        for (int i = msg.Reactions.Count - 1; i >= 0; i--)
        {
            ReactionItem r = msg.Reactions[i];
            if (r.IsChosen)
            {
                r.IsChosen = false;
                r.Count--;
                if (r.Count <= 0)
                    msg.Reactions.RemoveAt(i);
            }
        }

        if (!string.IsNullOrEmpty(emoticon))
        {
            ReactionItem? existing = msg.Reactions.Find(r => r.Emoticon == emoticon);
            if (existing is not null)
            {
                existing.IsChosen = true;
                existing.Count++;
            }
            else
            {
                msg.Reactions.Add(new ReactionItem
                {
                    Emoticon = emoticon,
                    Label = TelegramService.FormatReactionLabel(emoticon),
                    Count = 1,
                    IsChosen = true,
                });
            }
            msg.Reactions.Sort((a, b) => b.Count.CompareTo(a.Count));
        }
    }

    void OnServiceMessageReactionsUpdated(long chatId, int messageId, List<ReactionItem> reactions)
    {
        if (chatId != activeChatId)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (chatId != activeChatId)
                return;
            int idx = FindLoadedMessageIndexById(messageId);
            if (idx < 0)
                return;
            loadedMessages[idx].Reactions = reactions.Count > 0 ? reactions : null;
            SyncActiveChatToCache();
            UpdateSingleMessageView(idx);
        });
    }

    void OnServicePollUpdated(long pollId, PollData update)
    {
        Dispatcher.UIThread.Post(() =>
        {
            int lastChangedIdx = -1;
            for (int i = 0; i < loadedMessages.Count; i++)
            {
                PollData? pd = loadedMessages[i].Poll;
                if (pd is not null && pd.PollId == pollId)
                {
                    MergePollUpdate(pd, update);
                    lastChangedIdx = i;
                    UpdateSingleMessageView(i);
                }
            }
            if (lastChangedIdx >= 0)
                SyncActiveChatToCache();
        });
    }

    void OnServiceConnectionLost(string reason)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (currentScreen == ScreenMode.Chats && service.HasCredentials() && service.HasSessionFile())
                StartReconnectLoop();
        });
    }

    void StartReconnectLoop()
    {
        if (isReconnecting || isProxyReconnecting || currentScreen == ScreenMode.Auth || !service.HasCredentials() || !service.HasSessionFile())
            return;

        reconnectCts?.Cancel();
        reconnectCts?.Dispose();
        reconnectCts = new CancellationTokenSource();
        CancellationToken ct = reconnectCts.Token;
        _ = RunReconnectLoopAsync(ct);
    }

    async Task RunReconnectLoopAsync(CancellationToken ct)
    {
        isReconnecting = true;
        int[] delaysSec = { 3, 5, 8, 12, 15 };
        int attempt = 0;

        try
        {
            while (!ct.IsCancellationRequested && currentScreen != ScreenMode.Auth)
            {
                UpdateStatusBadge();
                bool ok = await service.ReconnectAsync(ct);
                if (ct.IsCancellationRequested)
                    return;

                if (ok)
                {
                    await LoadChatsAsync(preserveSelection: true, force: true);
                    if (activeChatId != 0)
                        await OpenSelectedChatAsync(forceRefresh: true);
                    return;
                }

                if (service.IsAuthFailure)
                {
                    ShowAuth(service.HasCredentials() ? AuthStep.Method : AuthStep.ApiKeys, service.LastError);
                    return;
                }

                int delay = delaysSec[Math.Min(attempt, delaysSec.Length - 1)];
                attempt++;
                await Task.Delay(TimeSpan.FromSeconds(delay), ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            isReconnecting = false;
        }
    }

    void LoadCachedDialogsIntoUi()
    {
        DialogsCacheSnapshot? snap = service.LoadCachedDialogs();
        if (snap is null || snap.Chats.Count == 0)
            return;

        allChats.Clear();
        allChats.AddRange(snap.Chats);
        folders.Clear();
        if (snap.Folders.Count > 0)
            folders.AddRange(snap.Folders);
        else
            folders.Add(new ChatFolder { Id = 0, Title = Loc.T("Все", "All"), IsAllChats = true });

        selectedFolderIndex = 0;
        RebuildFolderCaches();
        RenderFoldersBar(forceRebuild: true);
        _ = ApplyActiveFolderAsync(openFirstChat: false);
        UpdateStatusBadge();
    }

    async Task LoadChatsAsync(bool preserveSelection = false, bool force = false)
    {
        if (isBusy && !force)
            return;

        int reqSeq = ++loadChatsSeq;
        isBusy = true;
        long previousActiveChatId = preserveSelection ? activeChatId : 0;
        UpdateStatusBadge();

        try
        {
            List<ChatItem> loaded = await service.GetChatsAsync();
            if (reqSeq != loadChatsSeq)
                return;

            if (service.State == LoginState.Connected)
            {
                allChats.Clear();
                allChats.AddRange(loaded);

                List<ChatFolder> loadedFolders = await service.GetFoldersAsync();
                if (reqSeq != loadChatsSeq)
                    return;

                if (allChats.Any(c => c.IsArchived))
                    loadedFolders.Add(new ChatFolder { Id = -1, Title = Loc.T("Архив", "Archive"), IsArchive = true });

                folders.Clear();
                folders.AddRange(loadedFolders);
                if (folders.Count == 0)
                    folders.Add(new ChatFolder { Id = 0, Title = Loc.T("Все", "All"), IsAllChats = true });

                if (selectedFolderIndex >= folders.Count)
                    selectedFolderIndex = 0;

                service.SaveCachedDialogs(allChats, folders);
                _ = service.EnforceCacheSizeLimitAsync();
                RebuildFolderCaches();
                RenderFoldersBar(forceRebuild: true);
                await ApplyActiveFolderAsync(openFirstChat: !preserveSelection || previousActiveChatId == 0);

                if (preserveSelection && previousActiveChatId != 0)
                {
                    int idx = chats.FindIndex(c => c.Id == previousActiveChatId);
                    if (idx >= 0)
                    {
                        chatListGrid.SelectedIndex = idx;
                        selectedChatIndex = idx;
                        if (string.IsNullOrWhiteSpace(searchQuery))
                            folderSelectedChatIds[selectedFolderIndex] = previousActiveChatId;
                    }
                }

                UpdateStatusBadge();
                UpdatePanelFocus();
            }
            else if (!service.IsAuthFailure && service.HasSessionFile()
                && service.State != LoginState.NotConfigured
                && service.State != LoginState.NeedCode
                && service.State != LoginState.NeedPassword)
            {
                // Transient network / proxy failure: keep cached chats visible and show connecting state.
                UpdateStatusBadge();
                StartReconnectLoop();
            }
            else
            {
                chats.Clear();
                folders.Clear();
                folderChatCache.Clear();
                folderSelectedChatIds.Clear();
                folderUnreadCounts.Clear();
                chatListGrid.Items = Array.Empty<object>();
                RenderFoldersBar(forceRebuild: true);
                ShowAuth(service.HasCredentials() ? AuthStep.Method : AuthStep.ApiKeys, service.LastError);
            }
        }
        finally
        {
            if (reqSeq == loadChatsSeq)
                isBusy = false;
        }
    }

    static bool IsChatPinnedInFolder(ChatFolder folder, long chatId, bool chatIsPinned) =>
        folder.PinnedPeerIds.Contains(chatId)
        || ((folder.IsAllChats || folder.IsArchive) && chatIsPinned);

    bool IsChatPinnedInActiveFolder(long chatId)
    {
        if (folders.Count > 0 && selectedFolderIndex >= 0 && selectedFolderIndex < folders.Count)
        {
            ChatFolder f = folders[selectedFolderIndex];
            if (f.PinnedPeerIds.Contains(chatId))
                return true;
            if (!f.IsAllChats && !f.IsArchive)
                return false;
        }

        for (int i = 0; i < chats.Count; i++)
        {
            if (chats[i].Id == chatId)
                return chats[i].IsPinned;
        }
        for (int i = 0; i < allChats.Count; i++)
        {
            if (allChats[i].Id == chatId)
                return allChats[i].IsPinned;
        }
        return false;
    }

    void SyncSystemFolderPins()
    {
        for (int i = 0; i < folders.Count; i++)
        {
            ChatFolder folder = folders[i];
            if (!folder.IsAllChats && !folder.IsArchive)
                continue;

            var validPinned = new HashSet<long>();
            for (int j = 0; j < allChats.Count; j++)
            {
                ChatItem c = allChats[j];
                if (c.IsPinned && c.IsArchived == folder.IsArchive)
                    validPinned.Add(c.Id);
            }

            for (int p = folder.PinnedPeerIds.Count - 1; p >= 0; p--)
            {
                if (!validPinned.Contains(folder.PinnedPeerIds[p]))
                    folder.PinnedPeerIds.RemoveAt(p);
            }

            for (int j = 0; j < allChats.Count; j++)
            {
                ChatItem c = allChats[j];
                if (c.IsPinned && c.IsArchived == folder.IsArchive && !folder.PinnedPeerIds.Contains(c.Id))
                    folder.PinnedPeerIds.Add(c.Id);
            }
        }
    }

    void RebuildFolderCaches()
    {
        SyncSystemFolderPins();
        folderChatCache.Clear();
        folderUnreadCounts.Clear();

        for (int i = 0; i < folders.Count; i++)
        {
            ChatFolder folder = folders[i];
            var entry = new FolderCacheEntry();
            int unreadCount = 0;

            if (folder.PinnedPeerIds.Count > 0)
            {
                var pinnedOrder = new Dictionary<long, int>(folder.PinnedPeerIds.Count);
                for (int p = 0; p < folder.PinnedPeerIds.Count; p++)
                    pinnedOrder.TryAdd(folder.PinnedPeerIds[p], p);

                var pinned = new List<(int Order, ChatItem Chat)>();
                var unpinned = new List<ChatItem>();

                for (int j = 0; j < allChats.Count; j++)
                {
                    ChatItem chat = allChats[j];
                    if (!folder.Matches(chat))
                        continue;
                    if (chat.HasUnread)
                        unreadCount++;
                    if (pinnedOrder.TryGetValue(chat.Id, out int order))
                        pinned.Add((order, chat));
                    else
                        unpinned.Add(chat);
                }

                if (pinned.Count > 1)
                    pinned.Sort((a, b) => a.Order.CompareTo(b.Order));

                for (int k = 0; k < pinned.Count; k++)
                {
                    entry.Chats.Add(pinned[k].Chat);
                    entry.GridItems.Add(pinned[k].Chat);
                }
                for (int k = 0; k < unpinned.Count; k++)
                {
                    entry.Chats.Add(unpinned[k]);
                    entry.GridItems.Add(unpinned[k]);
                }
            }
            else
            {
                for (int j = 0; j < allChats.Count; j++)
                {
                    ChatItem chat = allChats[j];
                    if (!folder.Matches(chat))
                        continue;
                    if (chat.HasUnread)
                        unreadCount++;
                    entry.Chats.Add(chat);
                    entry.GridItems.Add(chat);
                }
            }

            entry.UnreadCount = unreadCount;
            folderChatCache[i] = entry;
            folderUnreadCounts[i] = unreadCount;
        }
    }

    void RebuildFolderUnreadCounts()
    {
        if (folderChatCache.Count == folders.Count)
        {
            for (int i = 0; i < folders.Count; i++)
            {
                FolderCacheEntry entry = folderChatCache[i];
                int count = 0;
                for (int j = 0; j < entry.Chats.Count; j++)
                {
                    if (entry.Chats[j].HasUnread)
                        count++;
                }
                entry.UnreadCount = count;
                folderUnreadCounts[i] = count;
            }
            return;
        }

        folderUnreadCounts.Clear();
        for (int i = 0; i < folders.Count; i++)
        {
            ChatFolder folder = folders[i];
            int count = 0;
            for (int j = 0; j < allChats.Count; j++)
            {
                ChatItem chat = allChats[j];
                if (chat.HasUnread && folder.Matches(chat))
                    count++;
            }
            folderUnreadCounts[i] = count;
        }
    }

    void UpdateFolderUnreadBadges()
    {
        if (folderTabUis.Count != folders.Count)
        {
            RenderFoldersBar(forceRebuild: true);
            return;
        }

        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < folderTabUis.Count; i++)
        {
            FolderTabUi ui = folderTabUis[i];
            int unreadCount = folderUnreadCounts.GetValueOrDefault(i);
            bool active = i == selectedFolderIndex;
            bool show = unreadCount > 0;
            if (ui.Badge.IsVisible != show)
                ui.Badge.IsVisible = show;
            if (show)
            {
                string txt = unreadCount > 99 ? "99+" : unreadCount.ToString();
                if (ui.BadgeText.Text != txt)
                    ui.BadgeText.Text = txt;
                ui.Badge.Background = active ? p.Accent : MutedFolderBadgeBrush;
            }
        }
    }

    async Task ApplyActiveFolderAsync(bool openFirstChat)
    {
        avatarLoadCts?.Cancel();
        avatarLoadCts?.Dispose();
        avatarLoadCts = new CancellationTokenSource();

        if (folders.Count > 0 && folderChatCache.Count != folders.Count)
            RebuildFolderCaches();

        chats.Clear();
        int targetSelectedIdx = 0;
        List<object> gridItems;

        if (folders.Count > 0 && folderChatCache.TryGetValue(selectedFolderIndex, out FolderCacheEntry? entry))
        {
            if (string.IsNullOrWhiteSpace(searchQuery))
            {
                chats.AddRange(entry.Chats);
                gridItems = new List<object>(entry.GridItems);
                chatListGrid.EmptyText = Loc.T("В этой папке нет чатов", "No chats in this folder");
                if (folderSelectedChatIds.TryGetValue(selectedFolderIndex, out long rememberedId) && rememberedId != 0)
                {
                    int found = chats.FindIndex(c => c.Id == rememberedId);
                    if (found >= 0)
                        targetSelectedIdx = found;
                }
            }
            else
            {
                string q = searchQuery.Trim();
                string qNoAt = q.StartsWith('@') ? q.TrimStart('@') : "";
                gridItems = new List<object>();
                for (int i = 0; i < entry.Chats.Count; i++)
                {
                    ChatItem c = entry.Chats[i];
                    bool matches = c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || c.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || (qNoAt.Length > 0 && (c.Title.Contains(qNoAt, StringComparison.OrdinalIgnoreCase)
                            || c.Subtitle.Contains(qNoAt, StringComparison.OrdinalIgnoreCase)));
                    if (matches)
                    {
                        chats.Add(c);
                        gridItems.Add(c);
                    }
                }
                chatListGrid.EmptyText = q.Length >= 3
                    ? Loc.T("Поиск...", "Searching...")
                    : Loc.T("Ничего не найдено", "Nothing found");
            }
        }
        else
        {
            gridItems = new List<object>();
            chatListGrid.EmptyText = string.IsNullOrWhiteSpace(searchQuery)
                ? Loc.T("В этой папке нет чатов", "No chats in this folder")
                : (searchQuery.Trim().Length >= 3 ? Loc.T("Поиск...", "Searching...") : Loc.T("Ничего не найдено", "Nothing found"));
        }

        searchBadge.IsVisible = !string.IsNullOrWhiteSpace(searchQuery);
        if (searchBadge.IsVisible)
            searchBadgeText.Text = Loc.T($"Поиск: {searchQuery}", $"Search: {searchQuery}");

        selectedChatIndex = chats.Count > 0 ? Math.Clamp(targetSelectedIdx, 0, chats.Count - 1) : 0;
        RenderFoldersBar(forceRebuild: false);
        chatListGrid.ShowItems(gridItems, selectedChatIndex, 0);
        chatListGrid.InvalidateArrange();
        chatListGrid.InvalidateVisual();
        chatTileTemplate.RefreshPinnedBadges();

        UpdateStatusBadge();
        UpdateFooterLegend();
        ScheduleAvatarsForRange(selectedChatIndex, 10);
        if (!focusOnMessages)
            RestoreFocus();

        if (openFirstChat)
        {
            if (chats.Count > 0)
            {
                await OpenSelectedChatAsync();
            }
            else
            {
                activeChatId = 0;
                activeChatIsGroup = false;
                activeChatIsChannel = false;
                activeChatCanSend = false;
                activeChatNotMember = false;
                activePinnedMessageId = 0;
                composeBar.IsVisible = false;
                joinChannelBar.IsVisible = false;
                outgoingReadIndicators.Clear();
                selectedMessageIndex = -1;
                loadedMessages.Clear();
                ClearMessageVisualTree();
                ResetPhotoState(disposeBitmaps: true);
                oldestLoadedMessageId = 0;
                hasMoreHistory = false;
                chatHeaderTitle.Text = string.IsNullOrWhiteSpace(searchQuery) ? Loc.T("В этой папке нет чатов", "No chats in this folder") : Loc.T("Ничего не найдено", "Nothing found");
                chatHeaderSubtitle.Text = "";
                SetHeaderAvatarFallback("", "#2B5278");
            }
        }
    }

    void RenderFoldersBar(bool forceRebuild = false)
    {
        if (!forceRebuild && folderTabUis.Count == folders.Count)
        {
            UpdateFoldersBarSelection();
            UpdateFolderUnreadBadges();
            return;
        }

        ThemePalette p = AppTheme.Current;
        foldersPanel.Children.Clear();
        folderTabs.Clear();
        folderTabUis.Clear();

        for (int i = 0; i < folders.Count; i++)
        {
            ChatFolder folder = folders[i];
            bool active = i == selectedFolderIndex;
            int unreadCount = folderUnreadCounts.GetValueOrDefault(i);

            var titleBlock = new TextBlock
            {
                Text = folder.Title,
                FontSize = AppTheme.Fs(14),
                FontWeight = active ? FontWeight.Bold : FontWeight.SemiBold,
                Foreground = active ? Brushes.White : p.TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var badgeText = new TextBlock
            {
                Text = unreadCount > 99 ? "99+" : unreadCount.ToString(),
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
            };

            var badge = new Border
            {
                Background = active ? p.Accent : MutedFolderBadgeBrush,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = unreadCount > 0,
                Child = badgeText,
            };

            var pillContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleBlock, badge },
            };

            var underline = new Border
            {
                Height = 2,
                CornerRadius = new CornerRadius(1),
                Background = active ? p.Accent : Brushes.Transparent,
                Margin = new Thickness(0, 3, 0, 0),
            };

            var tab = new Border
            {
                Background = active ? p.BgSelectedUnfocused : Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 4, 12, 3),
                Child = new StackPanel { Children = { pillContent, underline } },
            };

            folderTabs.Add(tab);
            folderTabUis.Add(new FolderTabUi
            {
                Tab = tab,
                Title = titleBlock,
                Badge = badge,
                BadgeText = badgeText,
                Underline = underline,
            });
            foldersPanel.Children.Add(tab);
        }

        renderedActiveFolderIndex = selectedFolderIndex;
        if (selectedFolderIndex >= 0 && selectedFolderIndex < folderTabs.Count)
            foldersScroll.EnsureChildVisible(folderTabs[selectedFolderIndex], padding: 32);
    }

    void UpdateFoldersBarSelection()
    {
        ThemePalette p = AppTheme.Current;

        void ApplyStyle(int idx, bool active)
        {
            if (idx < 0 || idx >= folderTabUis.Count)
                return;
            FolderTabUi ui = folderTabUis[idx];
            ui.Tab.Background = active ? p.BgSelectedUnfocused : Brushes.Transparent;
            ui.Title.FontWeight = active ? FontWeight.Bold : FontWeight.SemiBold;
            ui.Title.Foreground = active ? Brushes.White : p.TextMuted;
            ui.Badge.Background = active ? p.Accent : MutedFolderBadgeBrush;
            ui.Underline.Background = active ? p.Accent : Brushes.Transparent;
        }

        if (renderedActiveFolderIndex != selectedFolderIndex)
        {
            ApplyStyle(renderedActiveFolderIndex, active: false);
            ApplyStyle(selectedFolderIndex, active: true);
            renderedActiveFolderIndex = selectedFolderIndex;
        }

        if (selectedFolderIndex >= 0 && selectedFolderIndex < folderTabs.Count)
            foldersScroll.EnsureChildVisible(folderTabs[selectedFolderIndex], padding: 32);
    }

    void SwitchFolder(int delta)
    {
        if (folders.Count <= 1)
            return;

        if (string.IsNullOrWhiteSpace(searchQuery) && selectedChatIndex >= 0 && selectedChatIndex < chats.Count)
            folderSelectedChatIds[selectedFolderIndex] = chats[selectedChatIndex].Id;

        selectedFolderIndex = (selectedFolderIndex + delta + folders.Count) % folders.Count;
        if (focusOnMessages)
            SetFocusOnMessages(false);
        _ = ApplyActiveFolderAsync(openFirstChat: false);
    }

    void OpenSearchPrompt()
    {
        if (service.State != LoginState.Connected)
            return;

        if (focusOnMessages && activeChatId != 0)
        {
            if (IsInCommentThread)
                return;
            _ = PromptTextAsync(
                Loc.T("Поиск в чате", "Search in chat"),
                Loc.T("Введите слово или фразу для поиска по сообщениям", "Enter a word or phrase to search messages"),
                "",
                query =>
                {
                    if (!string.IsNullOrWhiteSpace(query))
                        _ = RunInChatSearchAsync(activeChatId, query.Trim());
                });
            return;
        }

        _ = PromptTextAsync(
            Loc.T("Поиск чатов и @username", "Search chats & @username"),
            Loc.T("Введите название или @username (пусто — сброс)", "Enter name or @username (empty to clear)"),
            searchQuery,
            query =>
            {
                searchQuery = query.Trim();
                globalSearchResults.Clear();
                globalSearchCts?.Cancel();
                SetFocusOnMessages(false);
                _ = ApplyActiveFolderAsync(openFirstChat: true);
                if (searchQuery.Length >= 3)
                {
                    globalSearchCts = new CancellationTokenSource();
                    _ = RunGlobalSearchAsync(searchQuery, globalSearchCts.Token);
                }
            });
    }

    async Task RunGlobalSearchAsync(string query, CancellationToken ct)
    {
        try
        {
            List<ChatItem> found = await service.SearchGlobalChatsAsync(query, limit: 15, ct);
            if (ct.IsCancellationRequested || searchQuery != query)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested || searchQuery != query)
                    return;

                globalSearchResults.Clear();
                var displayedIds = new HashSet<long>(chats.Select(c => c.Id));
                var knownById = new Dictionary<long, ChatItem>(allChats.Count);
                for (int i = 0; i < allChats.Count; i++)
                    knownById.TryAdd(allChats[i].Id, allChats[i]);

                foreach (ChatItem item in found)
                {
                    if (!displayedIds.Add(item.Id))
                        continue;
                    globalSearchResults.Add(knownById.TryGetValue(item.Id, out ChatItem? localMatch) ? localMatch : item);
                }

                if (globalSearchResults.Count == 0)
                {
                    if (chats.Count == 0)
                        chatListGrid.EmptyText = Loc.T("Ничего не найдено", "Nothing found");
                    return;
                }

                bool wasEmpty = chats.Count == 0;
                chats.AddRange(globalSearchResults);
                int targetIdx = wasEmpty ? 0 : Math.Clamp(chatListGrid.SelectedIndex, 0, chats.Count - 1);
                selectedChatIndex = targetIdx;
                chatListGrid.EmptyText = Loc.T("Ничего не найдено", "Nothing found");
                chatListGrid.ShowItems(chats.Cast<object>().ToList(), targetIdx, 0);
                chatListGrid.InvalidateArrange();
                chatListGrid.InvalidateVisual();
                chatTileTemplate.RefreshPinnedBadges();
                UpdateFooterLegend();
                if (!focusOnMessages)
                    RestoreFocus();
                if (avatarLoadCts is not null)
                    ScheduleAvatarsForRange(0, Math.Min(chats.Count, 12));
                if (wasEmpty && chats.Count > 0 && activeChatId == 0)
                    _ = OpenSelectedChatAsync();
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    async Task RunInChatSearchAsync(long chatId, string query)
    {
        ShowToast(Loc.T("Поиск", "Search"), Loc.T($"Ищем «{query}»...", $"Searching \"{query}\"..."));
        List<MessageItem> found = await service.SearchMessagesInChatAsync(chatId, query, limit: 25);
        if (activeChatId != chatId)
            return;

        if (found.Count == 0)
        {
            ShowToast(Loc.T("Поиск в чате", "Search in chat"), Loc.T("Ничего не найдено", "Nothing found"));
            return;
        }

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = Loc.T($"Поиск: {query}", $"Search: {query}");
        actionModalSubtitle.Text = Loc.T($"Найдено сообщений: {found.Count}", $"Messages found: {found.Count}");

        foreach (MessageItem m in found)
        {
            string snippet = !string.IsNullOrWhiteSpace(m.Text) ? m.Text.Replace('\n', ' ') : m.MediaBadge;
            if (snippet.Length > 72)
                snippet = snippet[..72] + "...";
            long targetId = m.Id;
            string label = string.IsNullOrWhiteSpace(m.Sender) ? snippet : $"{m.Sender}: {snippet}";
            actionEntries.Add(new MenuRowEntry(label, () => m.Time, () =>
            {
                CloseActionModal();
                _ = JumpToMessageAsync(targetId);
                return Task.CompletedTask;
            }));
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void ClearJumpFlash()
    {
        jumpFlashTimer.Stop();
        if (jumpFlashBorder is not null)
        {
            if (jumpFlashRestoreBg is not null)
                jumpFlashBorder.Background = jumpFlashRestoreBg;
            jumpFlashBorder = null;
            jumpFlashRestoreBg = null;
        }
    }

    void TriggerJumpFlash(int msgIndex)
    {
        ClearJumpFlash();
        if (msgIndex < 0 || msgIndex >= messageBubbleBorders.Count || msgIndex >= messageBubbleIsSticker.Count)
            return;
        if (messageBubbleIsSticker[msgIndex])
            return;

        Border bubble = messageBubbleBorders[msgIndex];
        jumpFlashBorder = bubble;
        jumpFlashRestoreBg = bubble.Background;
        bubble.Background = AppTheme.Current.BgSelectedUnfocused;
        jumpFlashTimer.Start();
    }

    long GetChatLastMessageId(long chatId)
    {
        long maxId = 0;
        for (int i = 0; i < allChats.Count; i++)
        {
            if (allChats[i].Id == chatId)
            {
                maxId = Math.Max(maxId, allChats[i].LastMessageId);
                break;
            }
        }
        if (chatCache.TryGetValue(chatId, out CachedChatState? cached) && cached.Messages.Count > 0)
            maxId = Math.Max(maxId, cached.Messages[^1].Id);
        return maxId;
    }

    void PushJumpReturn(long originId, long targetMsgId)
    {
        if (originId <= 0 || originId == targetMsgId)
            return;
        if (jumpReturnStack.Count > 0 && jumpReturnStack.Peek() == originId)
            return;
        if (jumpReturnStack.Count >= 16)
        {
            var items = jumpReturnStack.ToArray();
            jumpReturnStack.Clear();
            for (int i = Math.Min(items.Length - 1, 14); i >= 0; i--)
                jumpReturnStack.Push(items[i]);
        }
        jumpReturnStack.Push(originId);
    }

    async Task JumpToMessageAsync(long targetMsgId, long returnToMsgId = 0, bool recordReturn = true)
    {
        if (activeChatId == 0 || targetMsgId <= 0)
            return;

        focusOnReplyQuote = false;
        if (recordReturn)
        {
            long originId = returnToMsgId > 0
                ? returnToMsgId
                : (selectedMessageIndex >= 0 && selectedMessageIndex < loadedMessages.Count ? loadedMessages[selectedMessageIndex].Id : 0);
            PushJumpReturn(originId, targetMsgId);
        }

        int existingIdx = FindLoadedMessageIndexById(targetMsgId);
        if (existingIdx >= 0)
        {
            selectedMessageIndex = existingIdx;
            SetFocusOnMessages(true);
            if (existingIdx < messageBubbleBorders.Count)
                messagesScroll.EnsureChildVisible(messageBubbleBorders[existingIdx], padding: 48);
            TriggerJumpFlash(existingIdx);
            UpdateFooterLegend();
            return;
        }

        if (IsInCommentThread)
        {
            ShowToast(Loc.T("Переход", "Jump"), Loc.T("Сообщение не найдено", "Message not found"));
            UpdateFooterLegend();
            return;
        }

        long chatId = activeChatId;
        if (chatCache.TryGetValue(chatId, out CachedChatState? liveCached) && liveCached.Messages.Count > 0)
        {
            int cacheIdx = -1;
            for (int i = 0; i < liveCached.Messages.Count; i++)
            {
                MessageItem cm = liveCached.Messages[i];
                if (cm.Id == targetMsgId || (cm.AlbumItems is not null && cm.AlbumItems.Any(a => a.Id == targetMsgId)))
                {
                    cacheIdx = i;
                    break;
                }
            }

            if (cacheIdx >= 0)
            {
                loadedMessages.Clear();
                loadedMessages.AddRange(liveCached.Messages);
                oldestLoadedMessageId = liveCached.OldestLoadedMessageId;
                hasMoreHistory = liveCached.HasMoreHistory;
                hasNewerHistory = false;
                selectedMessageIndex = cacheIdx;
                RebuildMessageViews(preserveScroll: false, scrollToBottom: false);
                SetFocusOnMessages(true);
                if (selectedMessageIndex >= 0 && selectedMessageIndex < messageBubbleBorders.Count)
                    messagesScroll.EnsureChildVisible(messageBubbleBorders[selectedMessageIndex], padding: 48);
                TriggerJumpFlash(selectedMessageIndex);
                UpdateFooterLegend();
                return;
            }
        }

        ShowToast(Loc.T("Переход", "Jump"), Loc.T("Загрузка сообщения...", "Loading message..."));
        List<MessageItem> around = await service.GetMessagesAroundAsync(chatId, (int)targetMsgId, halfWindow: 12);
        if (activeChatId != chatId || around.Count == 0)
        {
            ShowToast(Loc.T("Переход", "Jump"), Loc.T("Сообщение не найдено", "Message not found"));
            UpdateFooterLegend();
            return;
        }

        loadedMessages.Clear();
        loadedMessages.AddRange(around);
        oldestLoadedMessageId = (int)loadedMessages[0].Id;
        hasMoreHistory = true;
        long latestKnownId = GetChatLastMessageId(chatId);
        hasNewerHistory = latestKnownId > 0 && loadedMessages[^1].Id < latestKnownId;
        if (!hasNewerHistory)
            SyncActiveChatToCache();

        int newIdx = FindLoadedMessageIndexById(targetMsgId);
        selectedMessageIndex = newIdx >= 0 ? newIdx : loadedMessages.Count - 1;
        RebuildMessageViews(preserveScroll: false, scrollToBottom: false);
        SetFocusOnMessages(true);
        if (selectedMessageIndex >= 0 && selectedMessageIndex < messageBubbleBorders.Count)
            messagesScroll.EnsureChildVisible(messageBubbleBorders[selectedMessageIndex], padding: 48);
        TriggerJumpFlash(selectedMessageIndex);
        UpdateFooterLegend();
    }

    int FindLoadedMessageIndexById(long messageId)
    {
        for (int i = 0; i < loadedMessages.Count; i++)
        {
            MessageItem m = loadedMessages[i];
            if (m.Id == messageId)
                return i;
            if (m.AlbumItems is not null)
            {
                for (int j = 0; j < m.AlbumItems.Count; j++)
                {
                    if (m.AlbumItems[j].Id == messageId)
                        return i;
                }
            }
        }
        return -1;
    }

    void UpdateStatusBadge()
    {
        if (currentScreen == ScreenMode.Settings)
            UpdateSettingsConnectionStatus();

        ThemePalette p = AppTheme.Current;
        if (currentScreen == ScreenMode.Chats)
        {
            switch (service.SyncState)
            {
                case SyncPhase.Connecting:
                    statusText.Text = Loc.T("Соединение...", "Connecting...");
                    statusText.Foreground = p.Accent;
                    return;
                case SyncPhase.Offline:
                    statusText.Text = Loc.T("Соединение...", "Connecting...");
                    statusText.Foreground = p.Accent;
                    return;
                case SyncPhase.Updating:
                    statusText.Text = Loc.T("Обновление...", "Updating...");
                    statusText.Foreground = p.Accent;
                    return;
                case SyncPhase.Connected:
                    statusText.Text = string.IsNullOrWhiteSpace(service.AccountName) ? Loc.T("В сети", "Online") : service.AccountName;
                    statusText.Foreground = p.TextMuted;
                    return;
            }
        }

        statusText.Foreground = p.TextMuted;
        switch (service.State)
        {
            case LoginState.Connected:
                statusText.Text = string.IsNullOrWhiteSpace(service.AccountName) ? Loc.T("В сети", "Online") : service.AccountName;
                break;
            case LoginState.Connecting:
                statusText.Text = Loc.T("Соединение...", "Connecting...");
                statusText.Foreground = p.Accent;
                break;
            case LoginState.NeedCode:
                statusText.Text = Loc.T("Ожидание кода", "Waiting for code");
                break;
            case LoginState.NeedPassword:
                statusText.Text = Loc.T("Пароль 2FA", "2FA Password");
                break;
            case LoginState.Error:
                statusText.Text = Loc.T("Соединение...", "Connecting...");
                statusText.Foreground = p.Accent;
                break;
            default:
                statusText.Text = Loc.T("Не выполнен вход", "Not signed in");
                break;
        }
    }

    static NotificationPosition ResolveNotificationPosition(string? key) => key switch
    {
        "topLeft" => NotificationPosition.TopLeft,
        "bottomLeft" => NotificationPosition.BottomLeft,
        "bottomRight" => NotificationPosition.BottomRight,
        _ => NotificationPosition.TopRight,
    };

    static string NotificationPositionLabel(string? key) => key switch
    {
        "topLeft" => Loc.T("Слева сверху", "Top-left"),
        "bottomLeft" => Loc.T("Слева снизу", "Bottom-left"),
        "bottomRight" => Loc.T("Справа снизу", "Bottom-right"),
        _ => Loc.T("Справа сверху", "Top-right"),
    };

    void ApplySystemNotificationPosition()
    {
        if (!Guide.IsAvailable)
            return;

        try
        {
            Guide.NotificationPosition = ResolveNotificationPosition(service.Config.NotificationPosition);
        }
        catch
        {
        }
    }

    void ShowToast(string title, string body, long peerId = 0, string? initials = null, string? accentHex = null)
    {
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
            return;

        string cleanTitle = (title ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        string cleanBody = (body ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

        if (Guide.IsAvailable)
        {
            string notificationText =
                string.IsNullOrWhiteSpace(cleanTitle) || string.Equals(cleanTitle, "X360Gram", StringComparison.OrdinalIgnoreCase)
                    ? cleanBody
                    : (string.IsNullOrWhiteSpace(cleanBody) ? cleanTitle : $"{cleanTitle}: {cleanBody}");

            if (notificationText.Length > 96)
                notificationText = notificationText[..93] + "...";

            try
            {
                Guide.NotificationPosition = ResolveNotificationPosition(service.Config.NotificationPosition);
                if (peerId != 0)
                    Guide.ShowNotification(notificationText, NotificationIcon.Message);
                else
                    Guide.ShowNotification(notificationText);
                return;
            }
            catch
            {
            }
        }

        if (peerId != 0)
        {
            if (avatarBrushes.TryGetValue(peerId, out ImageBrush? brush))
            {
                toastAvatarBorder.Background = brush;
                toastAvatarInitials.IsVisible = false;
            }
            else
            {
                toastAvatarBorder.Background = ParseBrush(accentHex ?? "#2B5278", "#2B5278");
                toastAvatarInitials.Text = string.IsNullOrWhiteSpace(initials) ? "?" : initials;
                toastAvatarInitials.IsVisible = true;
            }
            toastAvatarBorder.IsVisible = true;
            toastAccentBar.IsVisible = false;
        }
        else
        {
            toastAvatarBorder.IsVisible = false;
            toastAccentBar.IsVisible = true;
        }

        toastTitleText.Text = string.IsNullOrWhiteSpace(cleanTitle) ? "X360Gram" : cleanTitle;
        toastBodyText.Text = cleanBody;
        toastOverlay.IsVisible = true;
        toastTimer.Stop();
        toastTimer.Start();
    }

    // ==================== MESSAGE ACTIONS, FORWARD & PROFILE ====================

    void OpenChatActionMenu()
    {
        int idx = chatListGrid.SelectedIndex;
        if (idx < 0 || idx >= chats.Count)
        {
            _ = LoadChatsAsync(preserveSelection: true);
            return;
        }

        ChatItem chat = chats[idx];
        actionEntries.Clear();
        selectedActionIndex = 0;

        actionModalTitle.Text = chat.Title;
        actionModalSubtitle.Text = string.IsNullOrWhiteSpace(chat.Subtitle) ? Loc.T("Действия с чатом", "Chat actions") : chat.Subtitle;

        if (chat.HasUnread && chat.LastMessageId > 0)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Прочитать всё", "Mark as read"), true, async () =>
            {
                CloseActionModal();
                bool ok = await service.MarkChatAllReadAsync(chat.Id, (int)chat.LastMessageId);
                if (ok)
                {
                    chat.Unread = 0;
                    chat.HasUnread = false;
                    chatTileTemplate.UpdateChatRow(chat);
                    RebuildFolderUnreadCounts();
                    UpdateFolderUnreadBadges();
                    ShowToast("X360Gram", Loc.T("Отмечено прочитанным", "Marked as read"));
                }
                else
                {
                    ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                }
            }));
        }

        if (chat.IsForum)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Топики форума", "Forum topics"), true, () =>
            {
                CloseActionModal();
                _ = OpenForumTopicsPickerAsync(chat);
                return Task.CompletedTask;
            }));
        }

        if (chat.IsNotMember && (chat.IsChannel || chat.IsGroup))
        {
            actionEntries.Add(new MenuRowEntry(
                chat.IsChannel ? Loc.T("Вступить в канал", "Join channel") : Loc.T("Вступить в группу", "Join group"),
                true,
                async () =>
                {
                    CloseActionModal();
                    await JoinChatAndRefreshAsync(chat);
                }));
        }

        if (chat.CanSendMessages)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Прикрепить файл / медиа", "Attach file / media"), false, async () =>
            {
                CloseActionModal();
                await OpenSelectedChatAsync();
                OpenFileAttachBrowser(replyTo: null);
            }));
        }

        actionEntries.Add(new MenuRowEntry(chat.IsMuted ? Loc.T("Включить звук", "Unmute") : Loc.T("Без звука", "Mute"), false, async () =>
        {
            CloseActionModal();
            bool nextMuted = !chat.IsMuted;
            bool ok = await service.SetChatMutedAsync(chat.Id, nextMuted);
            if (ok)
            {
                chat.IsMuted = nextMuted;
                chatTileTemplate.UpdateChatRow(chat);
                if (folders.Any(f => f.ExcludeMuted))
                {
                    RebuildFolderCaches();
                    UpdateFolderUnreadBadges();
                }
                service.SaveCachedDialogs(allChats, folders);
                ShowToast("X360Gram", nextMuted ? Loc.T("Уведомления отключены", "Notifications muted") : Loc.T("Уведомления включены", "Notifications unmuted"));
            }
            else
            {
                ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
            }
        }));

        ChatFolder? activeFolder = folders.Count > 0 && selectedFolderIndex >= 0 && selectedFolderIndex < folders.Count
            ? folders[selectedFolderIndex]
            : null;
        bool isPinnedHere = activeFolder is not null
            ? IsChatPinnedInFolder(activeFolder, chat.Id, chat.IsPinned)
            : chat.IsPinned;

        actionEntries.Add(new MenuRowEntry(isPinnedHere ? Loc.T("Открепить чат", "Unpin chat") : Loc.T("Закрепить чат", "Pin chat"), false, async () =>
        {
            CloseActionModal();
            bool nextPinned = !isPinnedHere;
            bool isSystemFolder = activeFolder is null || activeFolder.IsAllChats || activeFolder.IsArchive;
            bool ok = isSystemFolder
                ? await service.ToggleChatPinnedAsync(chat.Id, nextPinned)
                : await service.ToggleFolderChatPinnedAsync(activeFolder!.Id, chat.Id, nextPinned);

            if (ok)
            {
                if (isSystemFolder)
                {
                    chat.IsPinned = nextPinned;
                    if (activeFolder is not null)
                    {
                        activeFolder.PinnedPeerIds.Remove(chat.Id);
                        if (nextPinned)
                            activeFolder.PinnedPeerIds.Insert(0, chat.Id);
                    }
                    if (nextPinned)
                    {
                        int cur = allChats.IndexOf(chat);
                        if (cur > 0)
                        {
                            allChats.RemoveAt(cur);
                            allChats.Insert(0, chat);
                        }
                    }
                }
                else if (activeFolder is not null)
                {
                    activeFolder.PinnedPeerIds.Remove(chat.Id);
                    if (nextPinned)
                        activeFolder.PinnedPeerIds.Insert(0, chat.Id);
                }

                RebuildFolderCaches();
                await ApplyActiveFolderAsync(openFirstChat: false);
                chatTileTemplate.RefreshPinnedBadges();
                service.SaveCachedDialogs(allChats, folders);
                ShowToast("X360Gram", nextPinned ? Loc.T("Чат закреплён", "Chat pinned") : Loc.T("Чат откреплён", "Chat unpinned"));
            }
            else
            {
                ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
            }
        }));

        actionEntries.Add(new MenuRowEntry(chat.IsArchived ? Loc.T("Вернуть из архива", "Unarchive") : Loc.T("В архив", "Archive"), false, async () =>
        {
            CloseActionModal();
            bool nextArchived = !chat.IsArchived;
            bool ok = await service.SetChatArchivedAsync(chat.Id, nextArchived);
            if (ok)
            {
                chat.IsArchived = nextArchived;
                if (nextArchived && !folders.Any(f => f.IsArchive))
                    folders.Add(new ChatFolder { Id = -1, Title = Loc.T("Архив", "Archive"), IsArchive = true });
                RebuildFolderCaches();
                RenderFoldersBar(forceRebuild: true);
                await ApplyActiveFolderAsync(openFirstChat: true);
                ShowToast("X360Gram", nextArchived ? Loc.T("Перемещено в архив", "Moved to archive") : Loc.T("Возвращено из архива", "Unarchived"));
            }
            else
            {
                ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
            }
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("Общие медиа", "Shared media"), false, () =>
        {
            CloseActionModal();
            sharedMediaOverlay.Open(chat.Id, chat.Title, RestoreFocus);
            UpdateFooterLegend();
            FocusHelper.Focus(this);
            return Task.CompletedTask;
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("Инфо о чате", "Chat info"), false, () =>
        {
            CloseActionModal();
            _ = OpenPeerProfileAsync(chat.Id);
            return Task.CompletedTask;
        }));

        if ((chat.IsChannel || chat.IsGroup) && !chat.IsNotMember)
        {
            actionEntries.Add(new MenuRowEntry(
                chat.IsChannel ? Loc.T("Покинуть канал", "Leave channel") : Loc.T("Покинуть группу", "Leave group"),
                false,
                () =>
                {
                    CloseActionModal();
                    PromptLeaveChat(chat);
                    return Task.CompletedTask;
                },
                isDanger: true));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Обновить список", "Refresh list"), false, () =>
        {
            CloseActionModal();
            _ = LoadChatsAsync(preserveSelection: true);
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void OpenMessageActionMenu()
    {
        if (selectedMessageIndex < 0 || selectedMessageIndex >= loadedMessages.Count || activeChatId == 0)
            return;

        MessageItem msg = loadedMessages[selectedMessageIndex];
        actionEntries.Clear();
        selectedActionIndex = 0;

        actionModalTitle.Text = Loc.T("Действия с сообщением", "Message actions");
        string preview = !string.IsNullOrWhiteSpace(msg.Text) ? msg.Text : msg.MediaBadge;
        actionModalSubtitle.Text = string.IsNullOrWhiteSpace(msg.Sender) ? preview : $"{msg.Sender}: {preview}";

        if (jumpToBottomPill.IsVisible)
        {
            actionEntries.Add(new MenuRowEntry(
                unreadBelowCount > 0
                    ? Loc.T($"↓ В самый низ ({unreadBelowCount})", $"↓ Jump to bottom ({unreadBelowCount})")
                    : Loc.T("↓ В самый низ", "↓ Jump to bottom"),
                true,
                () =>
                {
                    CloseActionModal();
                    _ = JumpToBottomAsync();
                    return Task.CompletedTask;
                }));
        }

        if (activeChatIsForum && chats.FirstOrDefault(c => c.Id == activeChatId) is { } forumChat)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Топики форума", "Forum topics"), false, () =>
            {
                CloseActionModal();
                _ = OpenForumTopicsPickerAsync(forumChat);
                return Task.CompletedTask;
            }));
        }

        if (activeChatIsChannel && (msg.HasComments || msg.RepliesCount > 0))
        {
            string commentsLabel = msg.RepliesCount > 0
                ? Loc.T($"Комментарии ({TelegramService.FormatCompactCount(msg.RepliesCount)})", $"Comments ({TelegramService.FormatCompactCount(msg.RepliesCount)})")
                : Loc.T("Комментарии", "Comments");
            actionEntries.Add(new MenuRowEntry(commentsLabel, !activeChatCanSend, () =>
            {
                CloseActionModal();
                _ = OpenCommentsThreadAsync(msg);
                return Task.CompletedTask;
            }));
        }

        if (msg.InlineButtons is { Count: > 0 })
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Кнопки сообщения", "Message buttons"), true, () =>
            {
                CloseActionModal();
                OpenInlineButtonsModal(msg);
                return Task.CompletedTask;
            }));
        }

        if (msg.Poll is { IsClosed: false })
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Проголосовать", "Vote"), true, () =>
            {
                CloseActionModal();
                OpenPollVoteModal(msg);
                return Task.CompletedTask;
            }));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Реакция", "Reaction"), false, () =>
        {
            OpenReactionPicker(msg);
            return Task.CompletedTask;
        }));

        if (activeChatCanSend)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Ответить", "Reply"), true, () =>
            {
                CloseActionModal();
                OpenComposer(replyTo: msg);
                return Task.CompletedTask;
            }));
            actionEntries.Add(new MenuRowEntry(Loc.T("Ответить стикером / GIF / эмодзи", "Reply with sticker / GIF / emoji"), false, () =>
            {
                CloseActionModal();
                OpenMediaPicker(replyTo: msg);
                return Task.CompletedTask;
            }));
            actionEntries.Add(new MenuRowEntry(Loc.T("Ответить файлом / медиа", "Reply with file / media"), false, () =>
            {
                CloseActionModal();
                OpenFileAttachBrowser(replyTo: msg);
                return Task.CompletedTask;
            }));
        }

        if ((msg.MediaKind == MediaKind.Voice || msg.MediaKind == MediaKind.Audio)
            && msg.DocumentId != 0
            && activeVoiceDocId == msg.DocumentId
            && inlineVoicePlayer is not null)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Перемотать -5 сек", "Seek -5s"), false, () =>
            {
                CloseActionModal();
                SeekInlineVoice(-5.0);
                return Task.CompletedTask;
            }));
            actionEntries.Add(new MenuRowEntry(Loc.T("Перемотать +5 сек", "Seek +5s"), false, () =>
            {
                CloseActionModal();
                SeekInlineVoice(5.0);
                return Task.CompletedTask;
            }));
            actionEntries.Add(new MenuRowEntry(Loc.T("Остановить аудио", "Stop audio"), false, () =>
            {
                CloseActionModal();
                StopVoicePlayback();
                return Task.CompletedTask;
            }));
        }

        if (msg.ReplyToMsgId > 0)
        {
            int replyTargetId = msg.ReplyToMsgId;
            actionEntries.Add(new MenuRowEntry(Loc.T("Перейти к ответу", "Go to replied message"), false, () =>
            {
                CloseActionModal();
                _ = JumpToMessageAsync(replyTargetId);
                return Task.CompletedTask;
            }));
        }

        if (activePinnedMessageId > 0)
        {
            int pinnedTargetId = activePinnedMessageId;
            actionEntries.Add(new MenuRowEntry(Loc.T("К закреплённому", "Go to pinned"), false, () =>
            {
                CloseActionModal();
                _ = JumpToMessageAsync(pinnedTargetId);
                return Task.CompletedTask;
            }));
        }

        if (HasUnrevealedSpoiler(msg))
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Показать спойлер", "Reveal spoiler"), true, () =>
            {
                CloseActionModal();
                revealedSpoilerMsgIds.Add(msg.Id);
                UpdateSingleMessageView(loadedMessages.IndexOf(msg));
                return Task.CompletedTask;
            }));
        }

        List<string> usernames = ExtractMessageUsernames(msg);
        for (int i = 0; i < usernames.Count && i < 3; i++)
        {
            string uName = usernames[i];
            actionEntries.Add(new MenuRowEntry(Loc.T($"Открыть @{uName}", $"Open @{uName}"), false, () =>
            {
                CloseActionModal();
                _ = OpenChatByUsernameAsync(uName);
                return Task.CompletedTask;
            }));
        }

        if (HasSaveableMedia(msg))
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Сохранить на диск...", "Save to disk..."), false, () =>
            {
                CloseActionModal();
                StartSaveMediaFlow(msg);
                return Task.CompletedTask;
            }));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Выбрать несколько", "Select messages"), false, () =>
        {
            CloseActionModal();
            EnterMultiSelectMode(msg);
            return Task.CompletedTask;
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("В Избранное", "Save to Saved Messages"), false, async () =>
        {
            CloseActionModal();
            bool ok = await service.ForwardMessageAsync(activeChatId, (int)msg.Id, 0);
            ShowToast(ok ? "X360Gram" : Loc.T("Ошибка", "Error"), ok ? Loc.T("Сохранено в Избранное", "Saved to Saved Messages") : service.LastError);
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("Переслать в чат...", "Forward to chat..."), false, () =>
        {
            OpenForwardPicker(msg);
            return Task.CompletedTask;
        }));

        if (activeChatIsGroup && !msg.IsOutgoing && msg.SenderId != 0)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T($"Профиль: {msg.Sender}", $"Profile: {msg.Sender}"), false, () =>
            {
                CloseActionModal();
                _ = OpenPeerProfileAsync(msg.SenderId);
                return Task.CompletedTask;
            }));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Инфо о чате", "Chat info"), false, () =>
        {
            CloseActionModal();
            _ = OpenPeerProfileAsync(activeCommentThread?.ChannelId ?? activeChatId);
            return Task.CompletedTask;
        }));

        if (activeChatCanSend && msg.IsOutgoing && !string.IsNullOrWhiteSpace(msg.Text))
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Редактировать", "Edit"), false, () =>
            {
                CloseActionModal();
                _ = PromptTextAsync(Loc.T("Редактировать сообщение", "Edit message"), Loc.T("Измените текст", "Edit text"), msg.Text, async newText =>
                {
                    if (string.IsNullOrWhiteSpace(newText) || newText == msg.Text)
                        return;
                    bool ok = await service.EditMessageAsync(activeChatId, (int)msg.Id, newText);
                    if (ok)
                    {
                        msg.Text = TextSanitizer.Clean(newText);
                        msg.IsEdited = true;
                        SyncActiveChatToCache(persistToDisk: true);
                        UpdateSingleMessageView(loadedMessages.IndexOf(msg));
                        ShowToast("X360Gram", Loc.T("Сообщение изменено", "Message edited"));
                    }
                    else
                    {
                        ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                    }
                });
                return Task.CompletedTask;
            }));
        }

        if (msg.IsOutgoing)
        {
            actionEntries.Add(new MenuRowEntry(Loc.T("Удалить сообщение", "Delete message"), false, async () =>
            {
                CloseActionModal();
                bool ok = await service.DeleteMessageAsync(activeChatId, (int)msg.Id);
                if (ok)
                {
                    loadedMessages.Remove(msg);
                    if (selectedMessageIndex >= loadedMessages.Count)
                        selectedMessageIndex = loadedMessages.Count - 1;
                    SyncActiveChatToCache(persistToDisk: true);
                    RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
                    UpdateFooterLegend();
                    ShowToast("X360Gram", Loc.T("Сообщение удалено", "Message deleted"));
                }
                else
                {
                    ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                }
            }, isDanger: true));
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void OpenForwardPicker(MessageItem msg)
    {
        actionEntries.Clear();
        selectedActionIndex = 0;

        actionModalTitle.Text = Loc.T("Переслать в чат", "Forward to chat");
        actionModalSubtitle.Text = !string.IsNullOrWhiteSpace(msg.Text) ? msg.Text : msg.MediaBadge;

        actionEntries.Add(new MenuRowEntry(Loc.T("Избранное", "Saved Messages"), true, async () =>
        {
            CloseActionModal();
            bool ok = await service.ForwardMessageAsync(activeChatId, (int)msg.Id, 0);
            ShowToast(ok ? "X360Gram" : Loc.T("Ошибка", "Error"), ok ? Loc.T("Переслано в Избранное", "Forwarded to Saved Messages") : service.LastError);
        }));

        int limit = Math.Min(allChats.Count, 24);
        for (int i = 0; i < limit; i++)
        {
            ChatItem target = allChats[i];
            if (!target.CanSendMessages)
                continue;
            actionEntries.Add(new MenuRowEntry(target.Title, () => target.Subtitle, async () =>
            {
                CloseActionModal();
                bool ok = await service.ForwardMessageAsync(activeChatId, (int)msg.Id, target.Id);
                ShowToast(ok ? "X360Gram" : Loc.T("Ошибка", "Error"), ok ? Loc.T($"Переслано: {target.Title}", $"Forwarded to: {target.Title}") : service.LastError);
            }));
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void CloseActionModal()
    {
        actionOverlay.IsVisible = false;
        UpdateFooterLegend();
        RestoreFocus();
    }

    async Task OpenPeerProfileAsync(long peerId)
    {
        if (peerId == 0)
            return;

        ChatItem? existingChat = null;
        for (int i = 0; i < allChats.Count; i++)
        {
            if (allChats[i].Id == peerId)
            {
                existingChat = allChats[i];
                break;
            }
        }

        peerTitleText.Text = existingChat?.Title ?? Loc.T("Загрузка...", "Loading...");
        peerSubtitleText.Text = existingChat?.Subtitle ?? "";
        peerMetaText.Text = "";
        peerBioBorder.IsVisible = false;
        peerAvatarBorder.Background = ParseBrush(existingChat?.AccentHex ?? "#2B5278", "#2B5278");
        peerAvatarInitials.Text = existingChat?.Initials ?? "?";
        peerAvatarInitials.IsVisible = true;

        profileEntries.Clear();
        selectedProfileIndex = 0;
        profileOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);

        if (avatarBrushes.TryGetValue(peerId, out ImageBrush? cachedBrush))
            ApplyBrushToAvatar(peerAvatarBorder, peerAvatarInitials, cachedBrush);

        PeerProfileInfo? info = await service.GetPeerProfileAsync(peerId, existingChat?.IsMuted ?? false);
        if (!profileOverlay.IsVisible)
            return;

        if (info is null)
        {
            peerTitleText.Text = existingChat?.Title ?? Loc.T("Профиль недоступен", "Profile unavailable");
            peerSubtitleText.Text = service.LastError;
            profileEntries.Add(new MenuRowEntry(Loc.T("Закрыть", "Close"), false, () =>
            {
                CloseProfileModal();
                return Task.CompletedTask;
            }));
            RenderMenuList(peerActionsPanel, profileEntries, selectedProfileIndex);
            return;
        }

        peerTitleText.Text = info.Title;
        peerSubtitleText.Text = info.Subtitle;

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(info.Username))
            metaParts.Add($"@{info.Username}");
        if (!string.IsNullOrWhiteSpace(info.Phone))
            metaParts.Add($"+{info.Phone.TrimStart('+')}");
        peerMetaText.Text = string.Join("   ·   ", metaParts);

        if (!string.IsNullOrWhiteSpace(info.Bio))
        {
            peerBioText.Text = info.Bio;
            peerBioBorder.IsVisible = true;
        }

        if (info.HasPhoto && !avatarBitmaps.ContainsKey(peerId))
            _ = LoadPeerModalAvatarAsync(peerId, info.PhotoId);

        if (info.IsUser && peerId != activeChatId)
        {
            profileEntries.Add(new MenuRowEntry(Loc.T("Написать в ЛС", "Send message"), true, () =>
            {
                CloseProfileModal();
                _ = OpenDirectChatAndComposeAsync(peerId);
                return Task.CompletedTask;
            }));
        }
        else if (peerId == activeChatId && activeChatCanSend)
        {
            profileEntries.Add(new MenuRowEntry(Loc.T("Написать сообщение", "Write message"), true, () =>
            {
                CloseProfileModal();
                OpenComposer(replyTo: null);
                return Task.CompletedTask;
            }));
        }

        bool isMuted = info.IsMuted;
        profileEntries.Add(new MenuRowEntry(Loc.T("Уведомления", "Notifications"), () => isMuted ? Loc.T("Без звука", "Muted") : Loc.T("Включены", "On"), async () =>
        {
            bool nextMuted = !isMuted;
            bool ok = await service.SetChatMutedAsync(peerId, nextMuted);
            if (ok)
            {
                isMuted = nextMuted;
                if (existingChat is not null)
                {
                    existingChat.IsMuted = nextMuted;
                    chatTileTemplate.UpdateChatRow(existingChat);
                    if (folders.Any(f => f.ExcludeMuted))
                    {
                        RebuildFolderCaches();
                        UpdateFolderUnreadBadges();
                    }
                    service.SaveCachedDialogs(allChats, folders);
                }
                RenderMenuList(peerActionsPanel, profileEntries, selectedProfileIndex);
                ShowToast("X360Gram", nextMuted ? Loc.T("Уведомления отключены", "Notifications muted") : Loc.T("Уведомления включены", "Notifications unmuted"));
            }
        }));

        profileEntries.Add(new MenuRowEntry(Loc.T("Общие медиа", "Shared media"), false, () =>
        {
            CloseProfileModal();
            sharedMediaOverlay.Open(peerId, info.Title, RestoreFocus);
            UpdateFooterLegend();
            FocusHelper.Focus(this);
            return Task.CompletedTask;
        }));

        if (existingChat is not null && (existingChat.IsChannel || existingChat.IsGroup))
        {
            if (existingChat.IsNotMember)
            {
                profileEntries.Add(new MenuRowEntry(
                    existingChat.IsChannel ? Loc.T("Вступить в канал", "Join channel") : Loc.T("Вступить в группу", "Join group"),
                    true,
                    async () =>
                    {
                        CloseProfileModal();
                        await JoinChatAndRefreshAsync(existingChat);
                    }));
            }
            else
            {
                profileEntries.Add(new MenuRowEntry(
                    existingChat.IsChannel ? Loc.T("Покинуть канал", "Leave channel") : Loc.T("Покинуть группу", "Leave group"),
                    false,
                    () =>
                    {
                        CloseProfileModal();
                        PromptLeaveChat(existingChat);
                        return Task.CompletedTask;
                    },
                    isDanger: true));
            }
        }

        profileEntries.Add(new MenuRowEntry(Loc.T("Закрыть", "Close"), false, () =>
        {
            CloseProfileModal();
            return Task.CompletedTask;
        }));

        RenderMenuList(peerActionsPanel, profileEntries, selectedProfileIndex);
    }

    async Task LoadPeerModalAvatarAsync(long peerId, long photoId)
    {
        try
        {
            string? path = await service.GetAvatarFilePathAsync(peerId, photoId);
            if (string.IsNullOrEmpty(path) || !profileOverlay.IsVisible)
                return;

            Bitmap? bmp = await DecodeBitmapFromFileAsync(path, 64);
            if (bmp is null)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                ImageBrush brush = CacheAvatarBitmap(peerId, bmp);
                if (profileOverlay.IsVisible)
                    ApplyBrushToAvatar(peerAvatarBorder, peerAvatarInitials, brush);
            });
        }
        catch
        {
        }
    }

    async Task OpenDirectChatAndComposeAsync(long userId)
    {
        ChatItem? existing = null;
        for (int i = 0; i < allChats.Count; i++)
        {
            if (allChats[i].Id == userId)
            {
                existing = allChats[i];
                break;
            }
        }

        if (existing is null)
        {
            existing = service.CreateDirectChatItem(userId);
            if (existing is null)
                return;
            allChats.Insert(0, existing);
        }

        selectedFolderIndex = 0;
        searchQuery = "";
        RebuildFolderCaches();
        await ApplyActiveFolderAsync(openFirstChat: false);

        int idx = chats.IndexOf(existing);
        if (idx >= 0)
        {
            chatListGrid.SelectedIndex = idx;
            await OpenSelectedChatAsync();
            SetFocusOnMessages(true);
            OpenComposer(replyTo: null);
        }
    }

    void CloseProfileModal()
    {
        profileOverlay.IsVisible = false;
        UpdateFooterLegend();
        RestoreFocus();
    }

    async Task LoadPinnedBannerAsync(long chatId, bool forceRefresh = false)
    {
        var (pinnedId, text) = await service.GetPinnedMessageAsync(chatId, forceRefresh);
        if (chatCache.TryGetValue(chatId, out CachedChatState? cached))
        {
            cached.PinnedMessageId = pinnedId;
            cached.PinnedText = text;
        }
        if (activeChatId != chatId)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (activeChatId != chatId)
                return;
            activePinnedMessageId = pinnedId;
            if (!string.IsNullOrWhiteSpace(text))
            {
                pinnedBarText.Text = text;
                pinnedBar.IsVisible = true;
            }
            else
            {
                pinnedBar.IsVisible = false;
            }
            if (loadedMessages.Count > 0)
                service.SaveCachedChatMessagesBackground(chatId, loadedMessages, pinnedId, text, loadedMessages[^1].Id);
        });
    }

    // ==================== CHAT HISTORY CACHE ====================

    void TouchChatCacheOrder(long chatId)
    {
        chatCacheOrder.Remove(chatId);
        chatCacheOrder.AddLast(chatId);
    }

    CachedChatState StoreChatCache(long chatId, List<MessageItem> messages, int oldestId, bool hasMore, int pinnedId, string pinnedText, bool isFromDiskOnly, DateTime fetchedUtc)
    {
        long topId = messages.Count > 0 ? messages[^1].Id : 0;
        if (!chatCache.TryGetValue(chatId, out CachedChatState? state))
        {
            state = new CachedChatState { ChatId = chatId };
            chatCache[chatId] = state;
        }
        int start = Math.Max(0, messages.Count - MaxCachedMessagesPerChat);
        var capped = messages.GetRange(start, messages.Count - start);
        state.Messages = capped;
        state.OldestLoadedMessageId = capped.Count > 0 ? (int)capped[0].Id : oldestId;
        state.HasMoreHistory = start > 0 || hasMore;
        if (pinnedId != 0 || !string.IsNullOrWhiteSpace(pinnedText) || !isFromDiskOnly)
        {
            state.PinnedMessageId = pinnedId;
            state.PinnedText = pinnedText;
        }
        state.LastSyncedTopMsgId = topId;
        state.LastFetchedUtc = fetchedUtc;
        state.IsFromDiskOnly = isFromDiskOnly;

        TouchChatCacheOrder(chatId);
        TrimChatHistoryCache(MaxCachedChatHistories);
        return state;
    }

    void SyncActiveChatToCache(bool persistToDisk = false)
    {
        if (IsInCommentThread || activeForumTopic is not null || hasNewerHistory || activeChatId == 0 || loadedMessages.Count == 0)
            return;

        string pinnedText = pinnedBar.IsVisible ? pinnedBarText.Text ?? "" : "";
        if (!chatCache.TryGetValue(activeChatId, out CachedChatState? state))
        {
            state = new CachedChatState { ChatId = activeChatId };
            chatCache[activeChatId] = state;
        }
        int start = Math.Max(0, loadedMessages.Count - MaxCachedMessagesPerChat);
        var capped = loadedMessages.GetRange(start, loadedMessages.Count - start);
        state.Messages = capped;
        state.OldestLoadedMessageId = capped.Count > 0 ? (int)capped[0].Id : oldestLoadedMessageId;
        state.HasMoreHistory = start > 0 || hasMoreHistory;
        state.PinnedMessageId = activePinnedMessageId;
        state.PinnedText = pinnedText;
        state.LastSyncedTopMsgId = loadedMessages[^1].Id;
        TouchChatCacheOrder(activeChatId);
        TrimChatHistoryCache(MaxCachedChatHistories);

        if (persistToDisk)
            service.SaveCachedChatMessagesBackground(activeChatId, loadedMessages, activePinnedMessageId, pinnedText, state.LastSyncedTopMsgId);
    }

    void TrimChatHistoryCache(int maxEntries)
    {
        LinkedListNode<long>? node = chatCacheOrder.First;
        while (node is not null && chatCacheOrder.Count > maxEntries)
        {
            LinkedListNode<long>? next = node.Next;
            if (node.Value != activeChatId)
            {
                chatCacheOrder.Remove(node);
                chatCache.Remove(node.Value);
            }
            node = next;
        }
    }

    void ClearChatHistoryCache()
    {
        chatCache.Clear();
        chatCacheOrder.Clear();
    }

    static bool AreMessageItemsEquivalent(MessageItem a, MessageItem b) =>
        a.Id == b.Id
        && a.Text == b.Text
        && a.ReplySender == b.ReplySender
        && a.ReplySnippet == b.ReplySnippet
        && a.IsEdited == b.IsEdited
        && a.IsRead == b.IsRead
        && a.Views == b.Views
        && a.RepliesCount == b.RepliesCount
        && (a.Reactions?.Count ?? 0) == (b.Reactions?.Count ?? 0)
        && ((a.Reactions?.Count ?? 0) == 0 || a.Reactions![0].Label == b.Reactions![0].Label)
        && (a.Poll?.TotalVoters ?? 0) == (b.Poll?.TotalVoters ?? 0)
        && (a.AlbumItems?.Count ?? 0) == (b.AlbumItems?.Count ?? 0);

    static bool AreMessageTailsEquivalent(List<MessageItem> current, List<MessageItem> fresh)
    {
        if (fresh.Count == 0)
            return current.Count == 0;
        if (current.Count < fresh.Count)
            return false;

        int offset = current.Count - fresh.Count;
        for (int i = 0; i < fresh.Count; i++)
        {
            if (!AreMessageItemsEquivalent(current[offset + i], fresh[i]))
                return false;
        }
        return true;
    }

    static List<MessageItem>? GetPurelyAppendedMessages(List<MessageItem> current, List<MessageItem> fresh)
    {
        if (current.Count == 0 || fresh.Count == 0)
            return null;

        long currentLastId = current[^1].Id;
        int matchInFresh = fresh.FindIndex(m => m.Id == currentLastId);
        if (matchInFresh < 0 || matchInFresh >= fresh.Count - 1)
            return null;

        int overlapCount = matchInFresh + 1;
        if (overlapCount > current.Count)
            return null;

        int currentStart = current.Count - overlapCount;
        for (int i = 0; i < overlapCount; i++)
        {
            if (!AreMessageItemsEquivalent(current[currentStart + i], fresh[i]))
                return null;
        }

        var appended = new List<MessageItem>(fresh.Count - overlapCount);
        for (int i = overlapCount; i < fresh.Count; i++)
            appended.Add(fresh[i]);
        return appended;
    }

    void ApplyPinnedBarState(int pinnedId, string pinnedText)
    {
        activePinnedMessageId = pinnedId;
        if (!string.IsNullOrWhiteSpace(pinnedText))
        {
            pinnedBarText.Text = pinnedText;
            pinnedBar.IsVisible = true;
        }
        else
        {
            pinnedBar.IsVisible = false;
        }
    }

    // ==================== MESSAGES & MEDIA ====================

    ForumTopicItem? activeForumTopic;
    bool activeChatIsForum;

    async Task OpenForumTopicsPickerAsync(ChatItem chat)
    {
        ShowToast(Loc.T("Форум", "Forum"), Loc.T("Загрузка топиков...", "Loading topics..."));
        List<ForumTopicItem> topics = await service.GetForumTopicsAsync(chat.Id);

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = chat.Title;
        actionModalSubtitle.Text = Loc.T($"Топики форума ({topics.Count})", $"Forum topics ({topics.Count})");

        actionEntries.Add(new MenuRowEntry(
            Loc.T("Все сообщения (общая лента)", "All messages (main feed)"),
            activeForumTopic is null,
            async () =>
            {
                CloseActionModal();
                activeForumTopic = null;
                await OpenSelectedChatAsync(forceRefresh: true);
                SetFocusOnMessages(true);
            }));

        for (int i = 0; i < topics.Count; i++)
        {
            ForumTopicItem topic = topics[i];
            string title = (topic.IsPinned ? "\U0001F4CC " : "") + (topic.IsClosed ? "\U0001F512 " : "") + topic.Title;
            string meta = topic.UnreadCount > 0 ? $"{topic.UnreadCount}" : topic.Time;
            actionEntries.Add(new MenuRowEntry(title, () => meta, async () =>
            {
                CloseActionModal();
                await OpenForumTopicAsync(chat, topic);
            }));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Закрыть", "Close"), false, () =>
        {
            CloseActionModal();
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    async Task OpenForumTopicAsync(ChatItem chat, ForumTopicItem topic)
    {
        if (activeChatId != chat.Id)
        {
            int idx = chats.FindIndex(c => c.Id == chat.Id);
            if (idx >= 0)
            {
                chatListGrid.SelectedIndex = idx;
                selectedChatIndex = idx;
            }
            activeChatId = chat.Id;
        }

        activeForumTopic = topic;
        activeChatIsForum = true;
        activeChatIsGroup = true;
        activeChatIsChannel = false;
        activeChatCanSend = chat.CanSendMessages && !topic.IsClosed;
        composeBar.IsVisible = activeChatCanSend;
        joinChannelBar.IsVisible = false;
        baseChatSubtitle = Loc.T($"Форум · {topic.Title}", $"Forum · {topic.Title}");
        chatHeaderTitle.Text = topic.Title;
        chatHeaderSubtitle.Text = chat.Title;
        chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
        pinnedBar.IsVisible = false;

        int reqSeq = ++chatOpenRequestSeq;
        loadedMessages.Clear();
        ClearMessageVisualTree();
        ResetPhotoState(disposeBitmaps: true);
        photoLoadCts = new CancellationTokenSource();
        messagesPanel.Children.Add(loadingOlderBanner);
        messagesPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("Загрузка топика...", "Loading topic..."),
            FontSize = AppTheme.Fs(15),
            Foreground = AppTheme.Current.TextMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
        });

        List<MessageItem> msgs = await service.GetTopicMessagesAsync(chat.Id, topic.Id, 0, HistoryPageSize);
        if (reqSeq != chatOpenRequestSeq || !ReferenceEquals(activeForumTopic, topic))
            return;

        loadedMessages.AddRange(msgs);
        if (msgs.Count > 0)
        {
            selectedMessageIndex = msgs.Count - 1;
            oldestLoadedMessageId = (int)msgs[0].Id;
            hasMoreHistory = msgs.Count >= HistoryPageSize && oldestLoadedMessageId > 1;
        }
        else
        {
            selectedMessageIndex = -1;
            oldestLoadedMessageId = 0;
            hasMoreHistory = false;
        }

        hasNewerHistory = false;
        RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
        SetFocusOnMessages(true);
    }

    bool isMultiSelectMode;
    readonly HashSet<long> selectedMessageIds = new();

    void EnterMultiSelectMode(MessageItem initialMsg)
    {
        isMultiSelectMode = true;
        selectedMessageIds.Clear();
        selectedMessageIds.Add(initialMsg.Id);
        RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
        UpdateFooterLegend();
    }

    void ExitMultiSelectMode()
    {
        if (!isMultiSelectMode)
            return;
        isMultiSelectMode = false;
        selectedMessageIds.Clear();
        RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
        UpdateFooterLegend();
    }

    void OpenMultiSelectActionsModal()
    {
        int count = selectedMessageIds.Count;
        if (count == 0)
        {
            ExitMultiSelectMode();
            return;
        }

        int[] ids = selectedMessageIds.Select(id => (int)id).OrderBy(id => id).ToArray();
        int[] deletableIds = loadedMessages
            .Where(m => selectedMessageIds.Contains(m.Id) && m.IsOutgoing)
            .Select(m => (int)m.Id)
            .ToArray();

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = Loc.T($"Выбрано сообщений: {count}", $"Selected messages: {count}");
        actionModalSubtitle.Text = Loc.T("Пакетное действие", "Batch action");

        actionEntries.Add(new MenuRowEntry(
            Loc.T($"Переслать ({count})...", $"Forward ({count})..."),
            true,
            () =>
            {
                OpenBatchForwardPicker(ids);
                return Task.CompletedTask;
            }));

        actionEntries.Add(new MenuRowEntry(
            Loc.T($"В Избранное ({count})", $"Save to Saved Messages ({count})"),
            false,
            async () =>
            {
                CloseActionModal();
                bool ok = await service.ForwardMessagesAsync(activeChatId, ids, 0);
                ExitMultiSelectMode();
                ShowToast(ok ? "X360Gram" : Loc.T("Ошибка", "Error"), ok ? Loc.T($"Сохранено: {count}", $"Saved: {count}") : service.LastError);
            }));

        if (deletableIds.Length > 0)
        {
            actionEntries.Add(new MenuRowEntry(
                Loc.T($"Удалить свои ({deletableIds.Length})", $"Delete mine ({deletableIds.Length})"),
                false,
                async () =>
                {
                    CloseActionModal();
                    bool ok = await service.DeleteMessagesAsync(activeChatId, deletableIds);
                    if (ok)
                    {
                        var delSet = new HashSet<long>(deletableIds.Select(i => (long)i));
                        loadedMessages.RemoveAll(m => delSet.Contains(m.Id));
                        if (selectedMessageIndex >= loadedMessages.Count)
                            selectedMessageIndex = Math.Max(0, loadedMessages.Count - 1);
                        isMultiSelectMode = false;
                        selectedMessageIds.Clear();
                        RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
                        SyncActiveChatToCache(persistToDisk: true);
                        UpdateFooterLegend();
                        ShowToast("X360Gram", Loc.T($"Удалено: {deletableIds.Length}", $"Deleted: {deletableIds.Length}"));
                    }
                    else
                    {
                        ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                    }
                },
                isDanger: true));
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Выйти из выбора", "Exit selection"), false, () =>
        {
            CloseActionModal();
            ExitMultiSelectMode();
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void OpenBatchForwardPicker(int[] ids)
    {
        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = Loc.T($"Переслать ({ids.Length})", $"Forward ({ids.Length})");
        actionModalSubtitle.Text = Loc.T("Выберите чат", "Choose target chat");

        actionEntries.Add(new MenuRowEntry(Loc.T("Избранное", "Saved Messages"), true, async () =>
        {
            CloseActionModal();
            bool ok = await service.ForwardMessagesAsync(activeChatId, ids, 0);
            ExitMultiSelectMode();
            ShowToast(ok ? "X360Gram" : Loc.T("Ошибка", "Error"), ok ? Loc.T("Переслано", "Forwarded") : service.LastError);
        }));

        int maxTargets = Math.Min(allChats.Count, 25);
        for (int i = 0; i < maxTargets; i++)
        {
            ChatItem target = allChats[i];
            if (!target.CanSendMessages)
                continue;
            actionEntries.Add(new MenuRowEntry(target.Title, false, async () =>
            {
                CloseActionModal();
                bool ok = await service.ForwardMessagesAsync(activeChatId, ids, target.Id);
                ExitMultiSelectMode();
                ShowToast(ok ? "X360Gram" : Loc.T("Ошибка", "Error"), ok ? Loc.T($"Переслано в {target.Title}", $"Forwarded to {target.Title}") : service.LastError);
            }));
        }

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    bool activeChatNotMember;

    async Task JoinChatAndRefreshAsync(ChatItem chat)
    {
        bool ok = await service.JoinChatAsync(chat.Id);
        if (!ok)
        {
            ShowToast(Loc.T("Ошибка", "Error"), string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Не удалось вступить", "Failed to join") : service.LastError);
            return;
        }

        chat.IsNotMember = false;
        chat.CanSendMessages = service.CanSendMessages(chat.Id);
        if (!allChats.Any(c => c.Id == chat.Id))
        {
            allChats.Insert(0, chat);
            RebuildFolderCaches();
            UpdateFolderUnreadBadges();
            service.SaveCachedDialogs(allChats, folders);
        }

        if (activeChatId == chat.Id)
        {
            activeChatNotMember = false;
            activeChatCanSend = chat.CanSendMessages;
            joinChannelBar.IsVisible = false;
            composeBar.IsVisible = activeChatCanSend;
        }

        ShowToast("X360Gram", chat.IsChannel ? Loc.T("Вы вступили в канал", "Joined channel") : Loc.T("Вы вступили в группу", "Joined group"));
        UpdateFooterLegend();
    }

    void PromptLeaveChat(ChatItem chat)
    {
        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = chat.IsChannel ? Loc.T("Покинуть канал?", "Leave channel?") : Loc.T("Покинуть группу?", "Leave group?");
        actionModalSubtitle.Text = chat.Title;

        actionEntries.Add(new MenuRowEntry(
            Loc.T("Да, покинуть", "Yes, leave"),
            false,
            async () =>
            {
                CloseActionModal();
                bool ok = await service.LeaveChatAsync(chat.Id);
                if (!ok)
                {
                    ShowToast(Loc.T("Ошибка", "Error"), service.LastError);
                    return;
                }

                allChats.RemoveAll(c => c.Id == chat.Id);
                chatCache.Remove(chat.Id);
                if (activeChatId == chat.Id)
                    activeChatId = 0;
                RebuildFolderCaches();
                RenderFoldersBar(forceRebuild: false);
                await ApplyActiveFolderAsync(openFirstChat: true);
                service.SaveCachedDialogs(allChats, folders);
                ShowToast("X360Gram", chat.IsChannel ? Loc.T("Вы покинули канал", "Left channel") : Loc.T("Вы покинули группу", "Left group"));
            },
            isDanger: true));

        actionEntries.Add(new MenuRowEntry(Loc.T("Отмена", "Cancel"), true, () =>
        {
            CloseActionModal();
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    async Task OpenSelectedChatAsync(bool forceRefresh = false)
    {
        int idx = chatListGrid.SelectedIndex;
        if (idx < 0 || idx >= chats.Count)
            return;

        selectedChatIndex = idx;
        ChatItem chat = chats[idx];

        if (!IsInCommentThread && !forceRefresh && activeChatId == chat.Id && loadedMessages.Count > 0)
        {
            if (service.State == LoginState.Connected && chatCache.TryGetValue(chat.Id, out CachedChatState? sameCached))
            {
                bool stale = sameCached.IsFromDiskOnly
                    || (DateTime.UtcNow - sameCached.LastFetchedUtc).TotalSeconds > 20
                    || (chat.LastMessageId > 0 && chat.LastMessageId > sameCached.LastSyncedTopMsgId);
                if (stale)
                    _ = RefreshChatInBackgroundAsync(chat, ++chatOpenRequestSeq);
            }
            return;
        }

        if (IsInCommentThread)
        {
            activeCommentThread = null;
            pinnedBarLabel.Text = Loc.T("Закреплено", "Pinned");
        }
        else
        {
            SyncActiveChatToCache();
        }
        int reqSeq = ++chatOpenRequestSeq;

        activeChatId = chat.Id;
        unreadBelowCount = 0;
        jumpToBottomPill.IsVisible = false;
        activeChatIsGroup = chat.IsGroup;
        activeChatIsChannel = chat.IsChannel;
        activeChatCanSend = chat.CanSendMessages;
        activeChatNotMember = chat.IsNotMember;
        activeChatIsForum = chat.IsForum;
        activeForumTopic = null;
        isMultiSelectMode = false;
        selectedMessageIds.Clear();
        composeBar.IsVisible = activeChatCanSend && !activeChatNotMember;
        joinChannelBar.IsVisible = activeChatNotMember && (chat.IsChannel || chat.IsGroup);
        if (joinChannelBar.IsVisible)
            joinChannelText.Text = chat.IsChannel
                ? Loc.T("Вступить в канал", "Join channel")
                : Loc.T("Вступить в группу", "Join group");
        outgoingReadIndicators.Clear();
        baseChatSubtitle = chat.Subtitle;
        selectedMessageIndex = -1;
        focusOnReplyQuote = false;
        jumpReturnStack.Clear();
        oldestLoadedMessageId = 0;
        hasMoreHistory = false;
        hasNewerHistory = false;
        isLoadingOlderMessages = false;
        isLoadingNewerMessages = false;
        ClearJumpFlash();
        typingTimer.Stop();
        activePinnedMessageId = 0;
        pinnedBar.IsVisible = false;

        ClearMessageVisualTree();
        ResetPhotoState(disposeBitmaps: true);
        photoLoadCts = new CancellationTokenSource();
        service.TrimChatMediaHandles();

        chatHeaderTitle.Text = chat.Title;
        chatHeaderSubtitle.Text = chat.Subtitle;
        chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
        ApplyHeaderAvatar(chat);

        if (chat.HasPhoto && !avatarBitmaps.ContainsKey(chat.Id) && avatarLoadCts is not null)
            _ = LoadAvatarAsync(chat, chat.PhotoId, avatarLoadCts.Token);

        loadedMessages.Clear();
        loadingOlderBanner.IsVisible = false;

        // 1. RAM cache hit: render instantaneously (0 ms, no flicker).
        if (chatCache.TryGetValue(chat.Id, out CachedChatState? cached) && cached.Messages.Count > 0)
        {
            TouchChatCacheOrder(chat.Id);
            loadedMessages.AddRange(cached.Messages);
            selectedMessageIndex = loadedMessages.Count - 1;
            oldestLoadedMessageId = cached.OldestLoadedMessageId;
            hasMoreHistory = cached.HasMoreHistory;
            ApplyPinnedBarState(cached.PinnedMessageId, cached.PinnedText);

            RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
            UpdateFooterLegend();

            if (chat.HasUnread)
                _ = MarkChatReadAsync(chat, (int)loadedMessages[^1].Id);

            bool isStale = forceRefresh
                || cached.IsFromDiskOnly
                || (DateTime.UtcNow - cached.LastFetchedUtc).TotalSeconds > 20
                || (chat.LastMessageId > 0 && chat.LastMessageId > cached.LastSyncedTopMsgId);
            if (service.State == LoginState.Connected && isStale)
                _ = RefreshChatInBackgroundAsync(chat, reqSeq);

            bool pinnedStale = forceRefresh
                || cached.IsFromDiskOnly
                || (DateTime.UtcNow - cached.LastFetchedUtc).TotalSeconds > 120;
            if (pinnedStale)
                _ = LoadPinnedBannerAsync(chat.Id, forceRefresh);

            if ((chat.IsGroup || chat.IsChannel) && chat.ParticipantsCount == 0)
                _ = LoadChatMemberCountAsync(chat);
            return;
        }

        // 2. Disk cache hit: show saved snapshot immediately, refresh in background.
        ChatHistoryCacheSnapshot? diskSnap = await service.LoadCachedChatMessagesAsync(chat.Id);
        if (reqSeq != chatOpenRequestSeq || activeChatId != chat.Id)
            return;

        if (diskSnap is { Messages.Count: > 0 })
        {
            int diskOldest = (int)diskSnap.Messages[0].Id;
            bool diskHasMore = diskSnap.Messages.Count > 0 && diskOldest > 1;
            StoreChatCache(chat.Id, diskSnap.Messages, diskOldest, diskHasMore, diskSnap.PinnedMessageId, diskSnap.PinnedText, isFromDiskOnly: true, fetchedUtc: DateTime.MinValue);

            loadedMessages.AddRange(diskSnap.Messages);
            selectedMessageIndex = loadedMessages.Count - 1;
            oldestLoadedMessageId = diskOldest;
            hasMoreHistory = diskHasMore;
            ApplyPinnedBarState(diskSnap.PinnedMessageId, diskSnap.PinnedText);

            RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
            UpdateFooterLegend();

            if (service.State == LoginState.Connected)
            {
                _ = RefreshChatInBackgroundAsync(chat, reqSeq);
                _ = LoadPinnedBannerAsync(chat.Id, forceRefresh);
            }
            if ((chat.IsGroup || chat.IsChannel) && chat.ParticipantsCount == 0)
                _ = LoadChatMemberCountAsync(chat);
            return;
        }

        // 3. Full miss: show loading placeholder and fetch from Telegram.
        messagesPanel.Children.Clear();
        messagesPanel.Children.Add(loadingOlderBanner);
        messagesPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("Загрузка сообщений...", "Loading messages..."),
            FontSize = AppTheme.Fs(15),
            Foreground = AppTheme.Current.TextMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
        });
        messagesScroll.ScrollToBottom();

        List<MessageItem> messages = await service.GetMessagesAsync(chat.Id, offsetId: 0, limit: HistoryPageSize);
        if (reqSeq != chatOpenRequestSeq || activeChatId != chat.Id)
            return;

        loadedMessages.AddRange(messages);
        if (messages.Count > 0)
        {
            selectedMessageIndex = loadedMessages.Count - 1;
            oldestLoadedMessageId = (int)messages[0].Id;
            hasMoreHistory = messages.Count > 0 && oldestLoadedMessageId > 1;
            StoreChatCache(chat.Id, messages, oldestLoadedMessageId, hasMoreHistory, activePinnedMessageId, "", isFromDiskOnly: false, fetchedUtc: DateTime.UtcNow);
            service.SaveCachedChatMessagesBackground(chat.Id, messages, activePinnedMessageId, "", messages[^1].Id);

            if (chat.HasUnread)
            {
                int newestId = (int)messages[^1].Id;
                _ = MarkChatReadAsync(chat, newestId);
            }
        }

        RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
        UpdateFooterLegend();
        _ = LoadPinnedBannerAsync(chat.Id, forceRefresh);
        if (chat.IsGroup || chat.IsChannel)
            _ = LoadChatMemberCountAsync(chat);
    }

    async Task RefreshChatInBackgroundAsync(ChatItem chat, int reqSeq)
    {
        List<MessageItem> fresh = await service.GetMessagesAsync(chat.Id, offsetId: 0, limit: HistoryPageSize);
        if (fresh.Count == 0)
            return;

        int existingPinnedId = 0;
        string existingPinnedText = "";
        if (chatCache.TryGetValue(chat.Id, out CachedChatState? existing))
        {
            existingPinnedId = existing.PinnedMessageId;
            existingPinnedText = existing.PinnedText;
        }

        int freshOldest = (int)fresh[0].Id;
        bool freshHasMore = fresh.Count > 0 && freshOldest > 1;
        StoreChatCache(chat.Id, fresh, freshOldest, freshHasMore, existingPinnedId, existingPinnedText, isFromDiskOnly: false, fetchedUtc: DateTime.UtcNow);
        service.SaveCachedChatMessagesBackground(chat.Id, fresh, existingPinnedId, existingPinnedText, fresh[^1].Id);

        if (activeChatId != chat.Id || reqSeq != chatOpenRequestSeq)
            return;

        if (chat.HasUnread)
            _ = MarkChatReadAsync(chat, (int)fresh[^1].Id);

        RetryMissingVisibleMedia();

        if (AreMessageTailsEquivalent(loadedMessages, fresh))
            return;

        bool wasAtBottom = selectedMessageIndex >= loadedMessages.Count - 1;
        List<MessageItem>? appended = GetPurelyAppendedMessages(loadedMessages, fresh);
        if (appended is { Count: > 0 })
        {
            for (int i = 0; i < appended.Count; i++)
            {
                loadedMessages.Add(appended[i]);
                if (wasAtBottom)
                    selectedMessageIndex = loadedMessages.Count - 1;
                AppendSingleMessage(appended[i], scrollToBottom: wasAtBottom);
            }
            SyncActiveChatToCache();
            UpdateFooterLegend();
            return;
        }

        loadedMessages.Clear();
        loadedMessages.AddRange(fresh);
        oldestLoadedMessageId = freshOldest;
        hasMoreHistory = freshHasMore;
        selectedMessageIndex = wasAtBottom
            ? loadedMessages.Count - 1
            : Math.Clamp(selectedMessageIndex, 0, Math.Max(0, loadedMessages.Count - 1));
        RebuildMessageViews(preserveScroll: !wasAtBottom, scrollToBottom: wasAtBottom);
        UpdateFooterLegend();
    }

    async Task LoadChatMemberCountAsync(ChatItem chat)
    {
        (int members, int online) = await service.GetChatMemberCountAsync(chat.Id);
        if (members <= 0)
            return;

        string formatted = TelegramService.FormatMembersSubtitle(members, online, chat.IsChannel);
        Dispatcher.UIThread.Post(() =>
        {
            chat.ParticipantsCount = members;
            chat.OnlineCount = online;
            chat.Subtitle = formatted;
            if (activeChatId == chat.Id)
            {
                baseChatSubtitle = formatted;
                if (!typingTimer.IsEnabled)
                {
                    chatHeaderSubtitle.Text = formatted;
                    chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
                }
            }
        });
    }

    async Task MarkChatReadAsync(ChatItem chat, int maxMessageId)
    {
        await service.MarkAsReadAsync(chat.Id, maxMessageId);
        chat.Unread = 0;
        chat.HasUnread = false;
        Dispatcher.UIThread.Post(() =>
        {
            chatTileTemplate.UpdateChatRow(chat);
            RebuildFolderUnreadCounts();
            UpdateFolderUnreadBadges();
        });
    }

    void TryLoadOlderMessages()
    {
        if (isLoadingOlderMessages || !hasMoreHistory || oldestLoadedMessageId <= 0 || activeChatId == 0)
            return;

        _ = LoadOlderMessagesAsync(activeChatId);
    }

    async Task LoadOlderMessagesAsync(long chatId)
    {
        if (isLoadingOlderMessages || !hasMoreHistory || oldestLoadedMessageId <= 0)
            return;

        isLoadingOlderMessages = true;
        loadingOlderBanner.IsVisible = true;

        int fetchOffsetId = oldestLoadedMessageId;
        CommentThreadContext? thread = activeCommentThread;
        ForumTopicItem? topic = activeForumTopic;
        List<MessageItem> older = thread is not null
            ? await service.GetPostCommentsPageAsync(thread.ChannelId, (int)thread.PostMessage.Id, thread.DiscussionChatId, thread.DiscussionRootMsgId, fetchOffsetId, HistoryPageSize)
            : (topic is not null
                ? await service.GetTopicMessagesAsync(chatId, topic.Id, fetchOffsetId, HistoryPageSize)
                : await service.GetMessagesAsync(chatId, offsetId: fetchOffsetId, limit: HistoryPageSize));

        loadingOlderBanner.IsVisible = false;
        if (activeChatId != chatId || !ReferenceEquals(activeCommentThread, thread) || !ReferenceEquals(activeForumTopic, topic))
        {
            isLoadingOlderMessages = false;
            return;
        }

        long currentOldestId = loadedMessages.Count > 0 ? loadedMessages[0].Id : long.MaxValue;
        var filtered = new List<MessageItem>(older.Count);
        for (int i = 0; i < older.Count; i++)
        {
            if (older[i].Id < currentOldestId)
                filtered.Add(older[i]);
        }

        if (filtered.Count == 0)
        {
            hasMoreHistory = false;
        }
        else
        {
            int prevAnchorIdx = (focusOnMessages && selectedMessageIndex >= 0 && selectedMessageIndex < loadedMessages.Count)
                ? selectedMessageIndex
                : 0;

            loadedMessages.InsertRange(0, filtered);
            if (selectedMessageIndex >= 0)
                selectedMessageIndex += filtered.Count;
            oldestLoadedMessageId = (int)loadedMessages[0].Id;
            hasMoreHistory = oldestLoadedMessageId > 1;

            if (thread is null && loadedMessages.Count > MaxLoadedMessages)
            {
                if (!hasNewerHistory)
                    SyncActiveChatToCache();
                loadedMessages.RemoveRange(MaxLoadedMessages, loadedMessages.Count - MaxLoadedMessages);
                selectedMessageIndex = Math.Clamp(selectedMessageIndex, 0, loadedMessages.Count - 1);
                hasNewerHistory = true;
                RebuildMessageViews(preserveScroll: false, scrollToBottom: false);
                int anchorIdx = Math.Clamp(prevAnchorIdx + filtered.Count, 0, messageBubbleBorders.Count - 1);
                if (anchorIdx >= 0)
                    messagesScroll.ScrollChildToTop(messageBubbleBorders[anchorIdx], padding: 28);
                LoadVisibleMediaAround(anchorIdx, radius: 12);
            }
            else
            {
                SyncActiveChatToCache();
                RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
                LoadVisibleMediaAround(Math.Clamp(prevAnchorIdx + filtered.Count, 0, Math.Max(0, loadedMessages.Count - 1)), radius: 12);
            }
            UpdateFooterLegend();
        }

        isLoadingOlderMessages = false;
    }

    void TryLoadNewerMessages()
    {
        if (isLoadingNewerMessages || !hasNewerHistory || IsInCommentThread || activeChatId == 0 || loadedMessages.Count == 0)
            return;

        _ = LoadNewerMessagesAsync(activeChatId);
    }

    async Task LoadNewerMessagesAsync(long chatId)
    {
        if (isLoadingNewerMessages || !hasNewerHistory || IsInCommentThread || loadedMessages.Count == 0)
            return;

        isLoadingNewerMessages = true;
        long afterId = loadedMessages[^1].Id;
        List<MessageItem> newer = await service.GetMessagesNewerAsync(chatId, (int)afterId, HistoryPageSize);

        if (activeChatId != chatId || IsInCommentThread)
        {
            isLoadingNewerMessages = false;
            return;
        }

        int prevCount = loadedMessages.Count;
        int prevAnchorIdx = (focusOnMessages && selectedMessageIndex >= 0 && selectedMessageIndex < prevCount)
            ? selectedMessageIndex
            : Math.Max(0, prevCount - 1);

        var toAppend = new List<MessageItem>(newer.Count);
        long lastId = loadedMessages[^1].Id;
        for (int i = 0; i < newer.Count; i++)
        {
            MessageItem m = newer[i];
            if (m.Id <= lastId)
                continue;
            toAppend.Add(m);
            lastId = m.Id;
        }

        if (toAppend.Count > 0)
        {
            loadedMessages.AddRange(toAppend);
            if (loadedMessages.Count > MaxLoadedMessages)
            {
                int trimCount = loadedMessages.Count - MaxLoadedMessages;
                loadedMessages.RemoveRange(0, trimCount);
                selectedMessageIndex = Math.Clamp(selectedMessageIndex - trimCount, 0, loadedMessages.Count - 1);
                oldestLoadedMessageId = (int)loadedMessages[0].Id;
                hasMoreHistory = oldestLoadedMessageId > 1;
                RebuildMessageViews(preserveScroll: false, scrollToBottom: false);
                int newAnchor = Math.Clamp(prevAnchorIdx - trimCount, 0, messageBubbleBorders.Count - 1);
                if (newAnchor >= 0)
                    messagesScroll.EnsureChildVisible(messageBubbleBorders[newAnchor], padding: 28);
            }
            else
            {
                for (int i = 0; i < toAppend.Count; i++)
                    AppendSingleMessage(toAppend[i], scrollToBottom: false);
            }
        }

        long latestKnownId = GetChatLastMessageId(chatId);
        if (toAppend.Count == 0 || (latestKnownId > 0 && loadedMessages[^1].Id >= latestKnownId))
        {
            hasNewerHistory = false;
            SyncActiveChatToCache();
        }

        UpdateFooterLegend();
        isLoadingNewerMessages = false;
    }

    void AppendSingleMessage(MessageItem msg, bool scrollToBottom)
    {
        DateTime msgDate = msg.LocalDate == default ? DateTime.Today : msg.LocalDate.Date;
        MessageItem? prev = loadedMessages.Count >= 2 ? loadedMessages[^2] : null;
        DateTime? prevDate = prev is null ? null : (prev.LocalDate == default ? DateTime.Today : prev.LocalDate.Date);

        if (prevDate != msgDate)
        {
            messagesPanel.Children.Add(BuildDateSeparator(msgDate));
            prev = null;
        }

        bool groupedWithPrev = prev is not null
            && prev.IsOutgoing == msg.IsOutgoing
            && prev.SenderId == msg.SenderId
            && (msg.LocalDate - prev.LocalDate).TotalMinutes <= 5;

        bool showSenderAvatar = activeChatIsGroup && !msg.IsOutgoing;
        currentBuildMsgIndex = loadedMessages.Count - 1;
        messagePanelChildIndices.Add(messagesPanel.Children.Count);
        Control row = BuildMessageRow(msg, groupedWithPrev, showSenderAvatar);
        messagesPanel.Children.Add(row);

        HighlightSelectedMessage();
        UpdateVoiceProgress();
        LoadVisibleMediaAround(currentBuildMsgIndex);

        if (scrollToBottom)
            messagesScroll.ScrollToBottom();
        UpdateJumpToBottomIndicator();
    }

    void UpdateSingleMessageView(int msgIndex)
    {
        if (msgIndex < 0
            || msgIndex >= loadedMessages.Count
            || msgIndex >= messagePanelChildIndices.Count
            || msgIndex >= messageBubbleBorders.Count)
        {
            RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
            return;
        }

        int panelIdx = messagePanelChildIndices[msgIndex];
        if (panelIdx < 0 || panelIdx >= messagesPanel.Children.Count)
        {
            RebuildMessageViews(preserveScroll: true, scrollToBottom: false);
            return;
        }

        MessageItem msg = loadedMessages[msgIndex];
        DateTime msgDate = msg.LocalDate == default ? DateTime.Today : msg.LocalDate.Date;
        MessageItem? prev = msgIndex > 0 ? loadedMessages[msgIndex - 1] : null;
        bool prevSameDate = prev is not null && (prev.LocalDate == default ? DateTime.Today : prev.LocalDate.Date) == msgDate;
        bool groupedWithPrev = prev is not null
            && prevSameDate
            && prev.IsOutgoing == msg.IsOutgoing
            && prev.SenderId == msg.SenderId
            && (msg.LocalDate - prev.LocalDate).TotalMinutes <= 5;

        MessageItem? next = msgIndex + 1 < loadedMessages.Count ? loadedMessages[msgIndex + 1] : null;
        bool nextSameDate = next is not null && (next.LocalDate == default ? DateTime.Today : next.LocalDate.Date) == msgDate;
        bool groupedWithNext = next is not null
            && nextSameDate
            && next.IsOutgoing == msg.IsOutgoing
            && next.SenderId == msg.SenderId
            && (next.LocalDate - msg.LocalDate).TotalMinutes <= 5;

        bool showSenderAvatar = activeChatIsGroup && !msg.IsOutgoing && !groupedWithNext;
        currentBuildMsgIndex = msgIndex;
        Control row = BuildMessageRow(msg, groupedWithPrev, showSenderAvatar, replaceAtIndex: msgIndex);
        messagesPanel.Children[panelIdx] = row;

        if (highlightedMessageIndex == msgIndex)
            highlightedMessageIndex = -1;
        if (highlightedReplyIndex == msgIndex)
        {
            highlightedReplyIndex = -1;
            highlightedReplyFocused = false;
        }
        HighlightSelectedMessage();
        UpdateVoiceProgress();
        LoadVisibleMediaAround(msgIndex);
    }

    void RebuildMessageViews(bool preserveScroll, bool scrollToBottom)
    {
        if (preserveScroll)
            messagesScroll.PreserveScrollAfterPrepend();

        ClearJumpFlash();
        photoTargets.Clear();
        docThumbTargets.Clear();
        pendingMediaLoads.Clear();
        senderAvatarTargets.Clear();
        voiceBubbleUis.Clear();
        outgoingReadIndicators.Clear();
        messageBubbleBorders.Clear();
        messageReplyBorders.Clear();
        messageBubbleIsSticker.Clear();
        messagePanelChildIndices.Clear();
        highlightedMessageIndex = -1;
        highlightedReplyIndex = -1;
        highlightedReplyFocused = false;
        messagesPanel.Children.Clear();
        messagesPanel.Children.Add(loadingOlderBanner);

        DateTime? lastDate = null;
        MessageItem? prev = null;

        for (int i = 0; i < loadedMessages.Count; i++)
        {
            MessageItem msg = loadedMessages[i];
            DateTime msgDate = msg.LocalDate == default ? DateTime.Today : msg.LocalDate.Date;

            if (lastDate != msgDate)
            {
                messagesPanel.Children.Add(BuildDateSeparator(msgDate));
                lastDate = msgDate;
                prev = null;
            }

            bool groupedWithPrev = prev is not null
                && prev.IsOutgoing == msg.IsOutgoing
                && prev.SenderId == msg.SenderId
                && (msg.LocalDate - prev.LocalDate).TotalMinutes <= 5;

            MessageItem? next = i + 1 < loadedMessages.Count ? loadedMessages[i + 1] : null;
            bool nextSameDate = next is not null && (next.LocalDate == default ? DateTime.Today : next.LocalDate.Date) == msgDate;
            bool groupedWithNext = next is not null
                && nextSameDate
                && next.IsOutgoing == msg.IsOutgoing
                && next.SenderId == msg.SenderId
                && (next.LocalDate - msg.LocalDate).TotalMinutes <= 5;

            bool showSenderAvatar = activeChatIsGroup && !msg.IsOutgoing && !groupedWithNext;
            currentBuildMsgIndex = i;
            messagePanelChildIndices.Add(messagesPanel.Children.Count);
            Control row = BuildMessageRow(msg, groupedWithPrev, showSenderAvatar);
            messagesPanel.Children.Add(row);
            prev = msg;
        }

        HighlightSelectedMessage();
        UpdateVoiceProgress();
        LoadVisibleMediaAround(selectedMessageIndex >= 0 ? selectedMessageIndex : loadedMessages.Count - 1);

        if (scrollToBottom)
            messagesScroll.ScrollToBottom();
        UpdateJumpToBottomIndicator();
    }

    int unreadBelowCount;

    void UpdateJumpToBottomIndicator()
    {
        if (activeChatId == 0 || loadedMessages.Count == 0 || currentScreen != ScreenMode.Chats)
        {
            if (jumpToBottomPill.IsVisible)
                jumpToBottomPill.IsVisible = false;
            return;
        }

        bool scrolledUp = hasNewerHistory
            || (messagesScroll.MaxOffset - messagesScroll.Offset > 140)
            || (selectedMessageIndex >= 0 && selectedMessageIndex < loadedMessages.Count - 2);

        if (!scrolledUp)
            unreadBelowCount = 0;

        if (jumpToBottomPill.IsVisible != scrolledUp)
            jumpToBottomPill.IsVisible = scrolledUp;

        if (scrolledUp)
        {
            string label = unreadBelowCount > 0
                ? Loc.T($"↓ Вниз ({unreadBelowCount})", $"↓ Bottom ({unreadBelowCount})")
                : Loc.T("↓ Вниз", "↓ Bottom");
            if (jumpToBottomText.Text != label)
                jumpToBottomText.Text = label;
        }
    }

    async Task JumpToBottomAsync()
    {
        if (activeChatId == 0)
            return;

        jumpReturnStack.Clear();
        unreadBelowCount = 0;
        focusOnReplyQuote = false;

        if (hasNewerHistory)
        {
            if (IsInCommentThread && activeCommentThread is { } thread)
            {
                await OpenCommentsThreadAsync(thread.PostMessage);
                return;
            }
            await OpenSelectedChatAsync(forceRefresh: true);
            return;
        }

        if (loadedMessages.Count > 0)
        {
            selectedMessageIndex = loadedMessages.Count - 1;
            HighlightSelectedMessage();
            messagesScroll.ScrollToBottom();
            if (!IsInCommentThread && chats.FirstOrDefault(c => c.Id == activeChatId) is { HasUnread: true } chat)
                _ = MarkChatReadAsync(chat, (int)loadedMessages[^1].Id);
        }

        UpdateJumpToBottomIndicator();
        UpdateFooterLegend();
    }

    void LoadVisibleMediaAround(int centerIndex, int radius = 12)
    {
        if (photoLoadCts is null || pendingMediaLoads.Count == 0 || loadedMessages.Count == 0)
            return;

        int center = Math.Clamp(centerIndex, 0, loadedMessages.Count - 1);
        int minIdx = center - radius;
        int maxIdx = center + radius;
        List<PendingMediaRequest>? toStart = null;

        for (int i = pendingMediaLoads.Count - 1; i >= 0; i--)
        {
            PendingMediaRequest req = pendingMediaLoads[i];
            if (req.MsgIndex >= minIdx && req.MsgIndex <= maxIdx)
            {
                toStart ??= new List<PendingMediaRequest>();
                toStart.Add(req);
                pendingMediaLoads.RemoveAt(i);
            }
        }

        if (toStart is null)
            return;

        long reqChatId = activeCommentThread?.DiscussionChatId ?? activeChatId;
        toStart.Sort((a, b) => Math.Abs(a.MsgIndex - center).CompareTo(Math.Abs(b.MsgIndex - center)));
        CancellationToken ct = photoLoadCts.Token;
        for (int i = 0; i < toStart.Count; i++)
        {
            PendingMediaRequest req = toStart[i];
            if (req.IsDocument)
                _ = LoadDocumentThumbAsync(req.MediaId, req.TargetWidth, reqChatId, req.MessageId, ct);
            else
                _ = LoadMessagePhotoThumbAsync(req.MediaId, ct);
        }
    }

    int EstimateViewportCenterIndex()
    {
        if (loadedMessages.Count == 0)
            return 0;
        if (messagesScroll.MaxOffset <= 1.0)
            return selectedMessageIndex >= 0 ? Math.Clamp(selectedMessageIndex, 0, loadedMessages.Count - 1) : loadedMessages.Count - 1;
        double ratio = Math.Clamp(messagesScroll.Offset / Math.Max(1.0, messagesScroll.MaxOffset), 0, 1);
        return (int)Math.Round(ratio * (loadedMessages.Count - 1));
    }

    void HighlightSelectedMessage()
    {
        int nextIdx = focusOnMessages && selectedMessageIndex >= 0 && selectedMessageIndex < messageBubbleBorders.Count
            ? selectedMessageIndex
            : -1;
        bool nextReplyFocused = focusOnReplyQuote
            && nextIdx >= 0
            && nextIdx < messageReplyBorders.Count
            && messageReplyBorders[nextIdx] is not null;

        if (focusOnReplyQuote && !nextReplyFocused)
            focusOnReplyQuote = false;

        if (nextIdx == highlightedMessageIndex && nextReplyFocused == highlightedReplyFocused)
            return;

        if (highlightedMessageIndex >= 0 && highlightedMessageIndex < messageBubbleBorders.Count)
            messageBubbleBorders[highlightedMessageIndex].BorderBrush = Brushes.Transparent;

        if (highlightedReplyIndex >= 0 && highlightedReplyIndex < messageReplyBorders.Count && messageReplyBorders[highlightedReplyIndex] is { } prevReply)
        {
            prevReply.BorderBrush = Brushes.Transparent;
            prevReply.Background = AppTheme.Current.ReplyBg;
        }

        if (nextIdx >= 0)
        {
            if (nextReplyFocused && messageReplyBorders[nextIdx] is { } nextReply)
            {
                messageBubbleBorders[nextIdx].BorderBrush = AppTheme.Current.BorderSubtle;
                nextReply.BorderBrush = AppTheme.Current.Accent;
                nextReply.Background = AppTheme.Current.BgSelectedUnfocused;
                highlightedReplyIndex = nextIdx;
            }
            else
            {
                messageBubbleBorders[nextIdx].BorderBrush = AppTheme.Current.Accent;
                highlightedReplyIndex = -1;
            }
        }
        else
        {
            highlightedReplyIndex = -1;
        }

        highlightedMessageIndex = nextIdx;
        highlightedReplyFocused = nextReplyFocused;
    }

    static Control BuildDateSeparator(DateTime date)
    {
        string text = Loc.FormatDateSeparator(date);

        return new Border
        {
            Background = AppTheme.Current.DatePillBg,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(13, 3),
            Margin = new Thickness(0, 12, 0, 7),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = AppTheme.Fs(12),
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.Gainsboro,
            },
        };
    }

    Control BuildMessageRow(MessageItem msg, bool grouped, bool showSenderAvatar, int replaceAtIndex = -1)
    {
        ThemePalette p = AppTheme.Current;
        bool hasReply = msg.ReplyToMsgId > 0 || !string.IsNullOrWhiteSpace(msg.ReplySnippet);
        bool isPureSticker = msg.MediaKind == MediaKind.Sticker && string.IsNullOrWhiteSpace(msg.Text) && !hasReply;
        var content = new StackPanel { Spacing = 5 };

        if (!msg.IsOutgoing && !grouped && !isPureSticker && activeChatIsGroup && !string.IsNullOrWhiteSpace(msg.Sender))
        {
            content.Children.Add(new TextBlock
            {
                Text = msg.Sender,
                FontSize = AppTheme.Fs(13),
                FontWeight = FontWeight.SemiBold,
                Foreground = AppTheme.GetSenderBrush(msg.SenderId),
            });
        }

        if (!string.IsNullOrWhiteSpace(msg.ForwardedFrom) && !isPureSticker)
        {
            content.Children.Add(new TextBlock
            {
                Text = Loc.T($"Переслано от {msg.ForwardedFrom}", $"Forwarded from {msg.ForwardedFrom}"),
                FontSize = AppTheme.Fs(12),
                FontStyle = FontStyle.Italic,
                Foreground = p.Accent,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        Border? jumpableReplyBorder = null;
        if (hasReply)
        {
            var replyContent = new StackPanel { Spacing = 1 };
            if (!string.IsNullOrWhiteSpace(msg.ReplySender))
            {
                replyContent.Children.Add(new TextBlock
                {
                    Text = msg.ReplySender,
                    FontSize = AppTheme.Fs(12),
                    FontWeight = FontWeight.SemiBold,
                    Foreground = p.Accent,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            replyContent.Children.Add(new TextBlock
            {
                Text = msg.ReplySnippet,
                FontSize = AppTheme.Fs(13),
                Foreground = Brushes.Gainsboro,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });

            var replyGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var bar = new Border
            {
                Width = 3,
                Background = p.Accent,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 2, 9, 2),
            };
            Grid.SetColumn(bar, 0);
            Grid.SetColumn(replyContent, 1);
            replyGrid.Children.Add(bar);
            replyGrid.Children.Add(replyContent);

            var replyBorder = new Border
            {
                Background = p.ReplyBg,
                BorderBrush = Brushes.Transparent,
                BorderThickness = ReplyBorderThickness,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 520,
                Child = replyGrid,
            };
            if (msg.ReplyToMsgId > 0)
                jumpableReplyBorder = replyBorder;
            content.Children.Add(replyBorder);
        }

        Control? mediaControl = BuildMediaControl(msg);
        if (mediaControl is not null)
            content.Children.Add(mediaControl);

        TextBlock? messageTextBlock = null;
        bool isJumboEmoji = false;
        if (!string.IsNullOrWhiteSpace(msg.Text))
        {
            isJumboEmoji = mediaControl is null
                && !hasReply
                && string.IsNullOrWhiteSpace(msg.ForwardedFrom)
                && IsJumboEmojiMessage(msg.Text);
            messageTextBlock = BuildFormattedMessageTextBlock(msg, isJumboEmoji);
        }

        var timeText = new TextBlock
        {
            Text = msg.Time,
            FontSize = AppTheme.Fs(11),
            Foreground = p.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        if (activeChatIsChannel && msg.Views > 0)
        {
            metaRow.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Width = 14,
                Height = 10,
                Data = EyeIconGeometry,
                Stroke = p.TextMuted,
                StrokeThickness = 1.2,
                VerticalAlignment = VerticalAlignment.Center,
            });
            metaRow.Children.Add(new TextBlock
            {
                Text = TelegramService.FormatCompactCount(msg.Views),
                FontSize = AppTheme.Fs(11),
                Foreground = p.TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        if (msg.IsEdited)
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = Loc.T("ред.", "edited"),
                FontSize = AppTheme.Fs(11),
                FontStyle = FontStyle.Italic,
                Foreground = p.TextMuted,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        metaRow.Children.Add(timeText);

        if (msg.IsOutgoing && !activeChatIsChannel)
        {
            var checkPath = new Avalonia.Controls.Shapes.Path
            {
                Width = 16,
                Height = 10,
                Data = msg.IsRead ? DoubleCheckGeometry : SingleCheckGeometry,
                Stroke = msg.IsRead ? p.Accent : OutgoingUnreadCheckBrush,
                StrokeThickness = 1.5,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
            };
            outgoingReadIndicators[msg.Id] = checkPath;
            metaRow.Children.Add(checkPath);
        }

        bool useInlineMeta = !isPureSticker
            && !isJumboEmoji
            && mediaControl is null
            && !hasReply
            && string.IsNullOrWhiteSpace(msg.ForwardedFrom)
            && msg.Reactions is null
            && msg.InlineButtons is null
            && !(activeChatIsChannel && (msg.HasComments || msg.RepliesCount > 0))
            && messageTextBlock is not null
            && !msg.Text.Contains('\n')
            && msg.Text.Length <= 34;

        if (useInlineMeta && messageTextBlock is not null)
        {
            metaRow.VerticalAlignment = VerticalAlignment.Bottom;
            metaRow.Margin = new Thickness(0, 0, 0, 1);
            content.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { messageTextBlock, metaRow },
            });
        }
        else
        {
            if (messageTextBlock is not null)
                content.Children.Add(messageTextBlock);
            content.Children.Add(metaRow);
        }

        if (msg.Reactions is { Count: > 0 } reactions)
        {
            var reactionsWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            foreach (ReactionItem r in reactions)
            {
                reactionsWrap.Children.Add(new Border
                {
                    Background = r.IsChosen ? p.BgSelected : p.ReplyBg,
                    BorderBrush = r.IsChosen ? p.Accent : p.BorderSubtle,
                    BorderThickness = ReactionBorderThickness,
                    CornerRadius = ReactionCornerRadius,
                    Padding = ReactionPadding,
                    Margin = ReactionMargin,
                    Child = new TextBlock
                    {
                        Text = $"{r.Label} {TelegramService.FormatCompactCount(r.Count)}",
                        FontSize = AppTheme.Fs(11),
                        FontWeight = r.IsChosen ? FontWeight.Bold : FontWeight.SemiBold,
                        Foreground = r.IsChosen ? Brushes.White : Brushes.Gainsboro,
                    },
                });
            }
            content.Children.Add(reactionsWrap);
        }

        if (msg.InlineButtons is { Count: > 0 } inlineRows)
            content.Children.Add(BuildInlineButtonsPreview(inlineRows));

        if (activeChatIsChannel && (msg.HasComments || msg.RepliesCount > 0))
        {
            string btnHint = GetPostCommentsButtonHint(msg);
            string cText = msg.RepliesCount > 0
                ? Loc.T($"Комментарии ({TelegramService.FormatCompactCount(msg.RepliesCount)})  ·  {btnHint}", $"Comments ({TelegramService.FormatCompactCount(msg.RepliesCount)})  ·  {btnHint}")
                : Loc.T($"Комментарии  ·  {btnHint}", $"Comments  ·  {btnHint}");
            content.Children.Add(new Border
            {
                BorderBrush = p.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 5, 0, 0),
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = cText,
                    FontSize = AppTheme.Fs(12),
                    FontWeight = FontWeight.SemiBold,
                    Foreground = p.Accent,
                },
            });
        }

        CornerRadius radius = msg.IsOutgoing
            ? (grouped ? BubbleOutGroupedRadius : BubbleOutRadius)
            : (grouped ? BubbleInGroupedRadius : BubbleInRadius);

        var bubble = new Border
        {
            MaxWidth = 650,
            Background = isPureSticker ? Brushes.Transparent : (msg.IsOutgoing ? p.BgOutgoing : p.BgIncoming),
            BorderBrush = isMultiSelectMode && selectedMessageIds.Contains(msg.Id) ? p.Accent : Brushes.Transparent,
            BorderThickness = BubbleBorderThickness,
            CornerRadius = radius,
            Padding = isPureSticker ? BubblePaddingSticker : BubblePaddingRegular,
            Margin = grouped ? BubbleMarginGrouped : BubbleMarginRegular,
            HorizontalAlignment = msg.IsOutgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = content,
        };

        if (isMultiSelectMode)
        {
            bool isChecked = selectedMessageIds.Contains(msg.Id);
            var badge = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = isChecked ? p.Accent : p.ReplyBg,
                BorderBrush = isChecked ? p.Accent : p.TextMuted,
                BorderThickness = new Thickness(1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = msg.IsOutgoing ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = isChecked ? "\u2713" : "",
                    FontSize = 13,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var multiRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = msg.IsOutgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            if (msg.IsOutgoing)
            {
                multiRow.Children.Add(bubble);
                multiRow.Children.Add(badge);
            }
            else
            {
                multiRow.Children.Add(badge);
                multiRow.Children.Add(bubble);
            }
            bubble.HorizontalAlignment = HorizontalAlignment.Left;

            if (replaceAtIndex >= 0 && replaceAtIndex < messageBubbleBorders.Count)
            {
                messageBubbleBorders[replaceAtIndex] = bubble;
                messageBubbleIsSticker[replaceAtIndex] = isPureSticker;
                if (replaceAtIndex < messageReplyBorders.Count)
                    messageReplyBorders[replaceAtIndex] = jumpableReplyBorder;
            }
            else
            {
                messageBubbleBorders.Add(bubble);
                messageReplyBorders.Add(jumpableReplyBorder);
                messageBubbleIsSticker.Add(isPureSticker);
            }
            return multiRow;
        }

        if (replaceAtIndex >= 0 && replaceAtIndex < messageBubbleBorders.Count)
        {
            messageBubbleBorders[replaceAtIndex] = bubble;
            messageBubbleIsSticker[replaceAtIndex] = isPureSticker;
            if (replaceAtIndex < messageReplyBorders.Count)
                messageReplyBorders[replaceAtIndex] = jumpableReplyBorder;
        }
        else
        {
            messageBubbleBorders.Add(bubble);
            messageReplyBorders.Add(jumpableReplyBorder);
            messageBubbleIsSticker.Add(isPureSticker);
        }

        if (!activeChatIsGroup || msg.IsOutgoing)
            return bubble;

        var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*") };
        if (showSenderAvatar)
        {
            var initials = new TextBlock
            {
                Text = msg.SenderInitials,
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var avatar = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = ParseBrush(msg.SenderAccentHex, "#2B5278"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 8, 0),
                Child = initials,
            };

            if (avatarBrushes.TryGetValue(msg.SenderId, out ImageBrush? cachedBrush))
            {
                ApplyBrushToAvatar(avatar, initials, cachedBrush);
            }
            else if (msg.SenderHasPhoto && msg.SenderId != 0 && avatarLoadCts is not null)
            {
                if (!senderAvatarTargets.TryGetValue(msg.SenderId, out var list))
                {
                    list = new List<(Border, TextBlock)>();
                    senderAvatarTargets[msg.SenderId] = list;
                }
                list.Add((avatar, initials));
                _ = LoadSenderAvatarAsync(msg.SenderId, msg.SenderPhotoId, avatarLoadCts.Token);
            }

            Grid.SetColumn(avatar, 0);
            rowGrid.Children.Add(avatar);
        }

        Grid.SetColumn(bubble, 1);
        rowGrid.Children.Add(bubble);
        return rowGrid;
    }

    static bool AlbumHasVideo(List<MessageItem> album)
    {
        for (int i = 0; i < album.Count; i++)
        {
            if (album[i].MediaKind == MediaKind.Video || album[i].MediaKind == MediaKind.Gif)
                return true;
        }
        return false;
    }

    Control? BuildMediaControl(MessageItem msg)
    {
        ThemePalette p = AppTheme.Current;

        if (msg.AlbumItems is { Count: >= 2 } album)
        {
            bool hasVideo = AlbumHasVideo(album);
            int previewCount = Math.Min(4, album.Count);
            bool anyCached = false;
            for (int ai = 0; ai < previewCount; ai++)
            {
                MessageItem a = album[ai];
                if (a.MediaKind == MediaKind.Photo && photoThumbBitmaps.ContainsKey(a.PhotoMediaId))
                {
                    anyCached = true;
                    break;
                }
                if ((a.MediaKind == MediaKind.Video || a.MediaKind == MediaKind.Gif) && photoThumbBitmaps.ContainsKey(-a.DocumentId))
                {
                    anyCached = true;
                    break;
                }
            }

            if (!hasVideo && !service.Config.AutoLoadPhotos && !anyCached)
            {
                return new Border
                {
                    Background = p.ReplyBg,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 10),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = Loc.T($"Альбом ({album.Count} фото)  ·  A — открыть", $"Album ({album.Count} photos)  ·  A — open"),
                        FontSize = AppTheme.Fs(14),
                        FontWeight = FontWeight.SemiBold,
                        Foreground = p.Accent,
                    },
                };
            }

            int rows = previewCount > 2 ? 2 : 1;
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("194,194"),
                RowDefinitions = new RowDefinitions(rows == 2 ? "132,132" : "132"),
            };

            for (int ai = 0; ai < previewCount; ai++)
            {
                MessageItem item = album[ai];
                int col = ai % 2;
                int row = ai / 2;
                bool isVid = item.MediaKind == MediaKind.Video || item.MediaKind == MediaKind.Gif;

                var tileImg = new Image { Stretch = Stretch.UniformToFill };
                var tileStatus = new TextBlock
                {
                    Text = isVid
                        ? (item.HasDocumentThumb ? "..." : (item.MediaKind == MediaKind.Gif ? "GIF" : Loc.T("Видео", "Video")))
                        : "...",
                    FontSize = AppTheme.Fs(13),
                    Foreground = p.TextMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var tileInner = new Grid();
                tileInner.Children.Add(tileStatus);
                tileInner.Children.Add(tileImg);

                if (isVid)
                {
                    var playIcon = CreatePlayTriangle(14, Brushes.White);
                    playIcon.Margin = new Thickness(2, 0, 0, 0);
                    tileInner.Children.Add(new Border
                    {
                        Width = 36,
                        Height = 36,
                        CornerRadius = new CornerRadius(18),
                        Background = OverlayScrimBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = playIcon,
                    });
                    tileInner.Children.Add(new Border
                    {
                        Background = DurationPillBrush,
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 1),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(6, 0, 0, 6),
                        Child = new TextBlock
                        {
                            Text = item.MediaKind == MediaKind.Gif ? "GIF" : FormatDuration(item.MediaDuration),
                            FontSize = 11,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = Brushes.White,
                        },
                    });

                    long docCacheKey = -item.DocumentId;
                    if (photoThumbBitmaps.TryGetValue(docCacheKey, out Bitmap? cachedVidThumb))
                    {
                        tileImg.Source = cachedVidThumb;
                        tileStatus.IsVisible = false;
                    }
                    else if (item.HasDocumentThumb && photoLoadCts is not null)
                    {
                        AddDocThumbTarget(item.DocumentId, tileImg, tileStatus);
                        pendingMediaLoads.Add(new PendingMediaRequest(currentBuildMsgIndex, item.DocumentId, IsDocument: true, TargetWidth: 220, MessageId: (int)item.Id));
                    }
                }
                else
                {
                    if (!service.Config.AutoLoadPhotos && !photoThumbBitmaps.ContainsKey(item.PhotoMediaId))
                    {
                        tileStatus.Text = Loc.T("Фото", "Photo");
                    }
                    else if (photoThumbBitmaps.TryGetValue(item.PhotoMediaId, out Bitmap? cachedThumb))
                    {
                        tileImg.Source = cachedThumb;
                        tileStatus.IsVisible = false;
                    }
                    else if (photoLoadCts is not null)
                    {
                        AddPhotoTarget(item.PhotoMediaId, tileImg, tileStatus);
                        pendingMediaLoads.Add(new PendingMediaRequest(currentBuildMsgIndex, item.PhotoMediaId, IsDocument: false, TargetWidth: 260, MessageId: (int)item.Id));
                    }
                }

                if (ai == 3 && album.Count > 4)
                {
                    tileInner.Children.Add(new Border
                    {
                        Background = OverlayScrimBrush,
                        Child = new TextBlock
                        {
                            Text = $"+{album.Count - 4}",
                            FontSize = AppTheme.Fs(20),
                            FontWeight = FontWeight.Bold,
                            Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    });
                }

                var tileBorder = new Border
                {
                    Background = p.ReplyBg,
                    CornerRadius = new CornerRadius(6),
                    ClipToBounds = true,
                    Margin = new Thickness(col == 1 ? 4 : 0, row == 1 ? 4 : 0, 0, 0),
                    Child = tileInner,
                };

                Grid.SetColumn(tileBorder, col);
                Grid.SetRow(tileBorder, row);
                grid.Children.Add(tileBorder);
            }

            return grid;
        }

        switch (msg.MediaKind)
        {
            case MediaKind.Photo when msg.PhotoMediaId != 0:
                {
                    if (!service.Config.AutoLoadPhotos && !photoThumbBitmaps.ContainsKey(msg.PhotoMediaId))
                    {
                        return new Border
                        {
                            Background = p.ReplyBg,
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(14, 10),
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Child = new TextBlock
                            {
                                Text = Loc.T("Фото  ·  A — загрузить и открыть", "Photo  ·  A — load & open"),
                                FontSize = AppTheme.Fs(14),
                                FontWeight = FontWeight.SemiBold,
                                Foreground = p.Accent,
                            },
                        };
                    }

                    var img = new Image { Stretch = Stretch.Uniform, MaxWidth = 400, MaxHeight = 260 };
                    var statusLbl = new TextBlock
                    {
                        Text = Loc.T("Загрузка фото...", "Loading photo..."),
                        FontSize = AppTheme.Fs(13),
                        Foreground = p.TextMuted,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(26, 36),
                    };
                    var frameGrid = new Grid();
                    frameGrid.Children.Add(statusLbl);
                    frameGrid.Children.Add(img);

                    var frame = new Border
                    {
                        Background = p.ReplyBg,
                        CornerRadius = new CornerRadius(8),
                        ClipToBounds = true,
                        Child = frameGrid,
                    };

                    if (photoThumbBitmaps.TryGetValue(msg.PhotoMediaId, out Bitmap? cached))
                    {
                        img.Source = cached;
                        statusLbl.IsVisible = false;
                    }
                    else if (photoLoadCts is not null)
                    {
                        AddPhotoTarget(msg.PhotoMediaId, img, statusLbl);
                        pendingMediaLoads.Add(new PendingMediaRequest(currentBuildMsgIndex, msg.PhotoMediaId, IsDocument: false, TargetWidth: 260, MessageId: (int)msg.Id));
                    }
                    return frame;
                }

            case MediaKind.Sticker when msg.DocumentId != 0:
                {
                    var img = new Image { Stretch = Stretch.Uniform, Width = 172, Height = 172 };
                    var placeholder = new Border
                    {
                        Background = p.ReplyBg,
                        BorderBrush = p.BorderSubtle,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(12),
                        Padding = new Thickness(14, 10),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = !string.IsNullOrWhiteSpace(msg.MediaBadge) ? msg.MediaBadge : Loc.T("Стикер", "Sticker"),
                            FontSize = AppTheme.Fs(14),
                            Foreground = Brushes.Gainsboro,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    var holder = new Grid { Width = 172, Height = 172 };
                    holder.Children.Add(placeholder);
                    holder.Children.Add(img);

                    long cacheKey = -msg.DocumentId;
                    if (photoThumbBitmaps.TryGetValue(cacheKey, out Bitmap? cached))
                    {
                        img.Source = cached;
                        placeholder.IsVisible = false;
                    }
                    else if (photoLoadCts is not null)
                    {
                        AddDocThumbTarget(msg.DocumentId, img, placeholder);
                        pendingMediaLoads.Add(new PendingMediaRequest(currentBuildMsgIndex, msg.DocumentId, IsDocument: true, TargetWidth: 180, MessageId: (int)msg.Id));
                    }
                    return holder;
                }

            case MediaKind.Voice:
            case MediaKind.Audio:
                return BuildVoiceBubbleControl(msg);

            case MediaKind.Poll when msg.Poll is not null:
                return BuildPollControl(msg.Poll);

            case MediaKind.VideoNote when msg.DocumentId != 0:
                return BuildVideoPreviewControl(msg, isRound: true);

            case MediaKind.Video when msg.DocumentId != 0:
            case MediaKind.Gif when msg.DocumentId != 0:
                return BuildVideoPreviewControl(msg, isRound: false);

            default:
                if (string.IsNullOrWhiteSpace(msg.MediaBadge))
                    return null;
                return new Border
                {
                    Background = p.ReplyBg,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 5),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = msg.MediaBadge,
                        FontSize = AppTheme.Fs(13),
                        FontWeight = FontWeight.SemiBold,
                        Foreground = p.Accent,
                        TextWrapping = TextWrapping.Wrap,
                    },
                };
        }
    }

    Control BuildVoiceBubbleControl(MessageItem msg)
    {
        ThemePalette p = AppTheme.Current;

        var playIcon = CreatePlayTriangle(14, Brushes.White);
        playIcon.Margin = new Thickness(2, 0, 0, 0);
        var pauseIcon = CreatePauseBars(12, Brushes.White);
        pauseIcon.IsVisible = false;

        var playCircle = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = p.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { playIcon, pauseIcon } },
        };

        var waveformView = new WaveformView(msg.Waveform, 26)
        {
            VerticalAlignment = VerticalAlignment.Center,
        };

        var ui = new VoiceBubbleUi
        {
            DocumentId = msg.DocumentId,
            Waveform = waveformView,
            PlayIcon = playIcon,
            PauseIcon = pauseIcon,
        };

        if (msg.DocumentId != 0)
            voiceBubbleUis[msg.DocumentId] = ui;

        var rightCol = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                waveformView,
                new TextBlock
                {
                    Text = msg.MediaKind == MediaKind.Voice
                        ? Loc.T($"Голосовое · {FormatDuration(msg.MediaDuration)}", $"Voice · {FormatDuration(msg.MediaDuration)}")
                        : msg.MediaBadge,
                    FontSize = AppTheme.Fs(12),
                    Foreground = p.TextMuted,
                },
            },
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(playCircle, 0);
        Grid.SetColumn(rightCol, 1);
        rightCol.Margin = new Thickness(11, 0, 4, 0);
        grid.Children.Add(playCircle);
        grid.Children.Add(rightCol);
        return grid;
    }

    Control BuildVideoPreviewControl(MessageItem msg, bool isRound)
    {
        ThemePalette p = AppTheme.Current;
        double w = isRound ? 210 : 320;
        double h = isRound ? 210 : 196;

        var img = new Image { Stretch = Stretch.UniformToFill, Width = w, Height = h };
        var playCircle = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = OverlayScrimBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = CreatePlayTriangle(20, Brushes.White),
        };
        ((Control)playCircle.Child).Margin = new Thickness(3, 0, 0, 0);

        var pill = new Border
        {
            Background = DurationPillBrush,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2),
            HorizontalAlignment = isRound ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(isRound ? 0 : 10, 0, 0, 10),
            Child = new TextBlock
            {
                Text = msg.MediaKind == MediaKind.Gif ? "GIF" : FormatDuration(msg.MediaDuration),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White,
            },
        };

        var overlayGrid = new Grid { Width = w, Height = h };
        overlayGrid.Children.Add(img);
        overlayGrid.Children.Add(playCircle);
        overlayGrid.Children.Add(pill);

        long cacheKey = -msg.DocumentId;
        if (photoThumbBitmaps.TryGetValue(cacheKey, out Bitmap? cached))
        {
            img.Source = cached;
        }
        else if (msg.HasDocumentThumb && photoLoadCts is not null)
        {
            AddDocThumbTarget(msg.DocumentId, img, null);
            pendingMediaLoads.Add(new PendingMediaRequest(currentBuildMsgIndex, msg.DocumentId, IsDocument: true, TargetWidth: 220, MessageId: (int)msg.Id));
        }

        return new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(isRound ? w / 2 : 10),
            Background = p.ReplyBg,
            BorderBrush = isRound ? p.Accent : Brushes.Transparent,
            BorderThickness = new Thickness(isRound ? 2 : 0),
            ClipToBounds = true,
            Child = overlayGrid,
        };
    }

    static Control CreatePlayTriangle(double size, IBrush fill) => new Avalonia.Controls.Shapes.Path
    {
        Data = PlayTriangleGeometry,
        Fill = fill,
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    static Control CreatePauseBars(double height, IBrush fill) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 3,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new Border { Width = 3.5, Height = height, CornerRadius = new CornerRadius(1), Background = fill },
            new Border { Width = 3.5, Height = height, CornerRadius = new CornerRadius(1), Background = fill },
        },
    };

    static string FormatDuration(double seconds)
    {
        int total = Math.Max(0, (int)Math.Round(seconds));
        return $"{total / 60}:{total % 60:00}";
    }

    readonly HashSet<long> revealedSpoilerMsgIds = new();

    bool HasUnrevealedSpoiler(MessageItem msg)
    {
        if (msg.Entities is null || revealedSpoilerMsgIds.Contains(msg.Id))
            return false;
        for (int i = 0; i < msg.Entities.Count; i++)
        {
            if (msg.Entities[i].Kind == TextEntityKind.Spoiler)
                return true;
        }
        return false;
    }

    static List<string> ExtractMessageUsernames(MessageItem msg)
    {
        var result = new List<string>();
        if (msg.Entities is null || string.IsNullOrEmpty(msg.Text))
            return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < msg.Entities.Count; i++)
        {
            TextEntitySpan span = msg.Entities[i];
            if (span.Offset < 0 || span.Offset + span.Length > msg.Text.Length)
                continue;

            string candidate = "";
            if (span.Kind == TextEntityKind.Mention)
            {
                candidate = msg.Text.Substring(span.Offset, span.Length).TrimStart('@');
            }
            else if (span.Kind == TextEntityKind.Url || span.Kind == TextEntityKind.TextUrl)
            {
                string rawUrl = span.Kind == TextEntityKind.TextUrl
                    ? span.Url
                    : msg.Text.Substring(span.Offset, span.Length);
                candidate = ParseUsernameFromUrl(rawUrl);
            }

            if (candidate.Length >= 4 && candidate.Length <= 32 && seen.Add(candidate))
                result.Add(candidate);
        }

        return result;
    }

    static string ParseUsernameFromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";

        string u = url.Trim();
        int idx = u.IndexOf("t.me/", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return "";

        string rest = u[(idx + 5)..];
        if (rest.StartsWith("+", StringComparison.Ordinal) || rest.StartsWith("c/", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("joinchat/", StringComparison.OrdinalIgnoreCase))
            return "";

        int cut = rest.IndexOfAny(new[] { '/', '?', '#', ' ', '\n' });
        if (cut >= 0)
            rest = rest[..cut];
        rest = rest.TrimStart('@');
        for (int i = 0; i < rest.Length; i++)
        {
            char c = rest[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                return "";
        }
        return rest;
    }

    TextBlock BuildFormattedMessageTextBlock(MessageItem msg, bool isJumboEmoji)
    {
        var tb = new TextBlock
        {
            FontSize = isJumboEmoji ? AppTheme.Fs(32) : AppTheme.Fs(17),
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
        };

        if (isJumboEmoji || msg.Entities is null || msg.Entities.Count == 0 || string.IsNullOrEmpty(msg.Text))
        {
            tb.Text = msg.Text;
            return tb;
        }

        bool spoilersHidden = !revealedSpoilerMsgIds.Contains(msg.Id);
        int len = msg.Text.Length;
        var cuts = new SortedSet<int> { 0, len };
        for (int i = 0; i < msg.Entities.Count; i++)
        {
            TextEntitySpan sp = msg.Entities[i];
            int s = Math.Clamp(sp.Offset, 0, len);
            int e = Math.Clamp(sp.Offset + sp.Length, s, len);
            if (e > s)
            {
                cuts.Add(s);
                cuts.Add(e);
            }
        }

        var points = new List<int>(cuts);
        ThemePalette p = AppTheme.Current;
        IBrush codeBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xDC, 0xFE));
        IBrush spoilerBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x62, 0x70));

        tb.Inlines = new Avalonia.Controls.Documents.InlineCollection();
        for (int i = 0; i < points.Count - 1; i++)
        {
            int s = points[i];
            int e = points[i + 1];
            if (e <= s)
                continue;

            bool bold = false, italic = false, code = false, underline = false, strike = false, quote = false, spoiler = false, link = false;
            for (int j = 0; j < msg.Entities.Count; j++)
            {
                TextEntitySpan sp = msg.Entities[j];
                if (sp.Offset <= s && sp.Offset + sp.Length >= e)
                {
                    switch (sp.Kind)
                    {
                        case TextEntityKind.Bold: bold = true; break;
                        case TextEntityKind.Italic: italic = true; break;
                        case TextEntityKind.Code:
                        case TextEntityKind.Pre: code = true; break;
                        case TextEntityKind.Underline: underline = true; break;
                        case TextEntityKind.Strike: strike = true; break;
                        case TextEntityKind.Blockquote: quote = true; break;
                        case TextEntityKind.Spoiler: spoiler = true; break;
                        case TextEntityKind.Mention:
                        case TextEntityKind.Url:
                        case TextEntityKind.TextUrl: link = true; break;
                    }
                }
            }

            string slice = msg.Text.Substring(s, e - s);
            if (spoiler && spoilersHidden)
            {
                char[] chars = slice.ToCharArray();
                for (int c = 0; c < chars.Length; c++)
                {
                    if (!char.IsWhiteSpace(chars[c]))
                        chars[c] = '\u2588';
                }
                slice = new string(chars);
            }

            var run = new Avalonia.Controls.Documents.Run(slice);
            if (bold)
                run.FontWeight = FontWeight.Bold;
            if (italic || quote)
                run.FontStyle = FontStyle.Italic;
            if (underline || link)
                run.TextDecorations = TextDecorations.Underline;
            if (strike)
                run.TextDecorations = TextDecorations.Strikethrough;

            if (spoiler && spoilersHidden)
                run.Foreground = spoilerBrush;
            else if (code)
                run.Foreground = codeBrush;
            else if (link)
                run.Foreground = p.Accent;
            else if (quote)
                run.Foreground = p.TextMuted;

            tb.Inlines.Add(run);
        }

        return tb;
    }

    async Task OpenChatByUsernameAsync(string username)
    {
        ShowToast("X360Gram", Loc.T($"Открываем @{username}...", $"Opening @{username}..."));
        ChatItem? resolved = await service.ResolveUsernameAsync(username);
        if (resolved is null)
        {
            ShowToast(Loc.T("Ошибка", "Error"), Loc.T($"Не удалось найти @{username}", $"Could not resolve @{username}"));
            return;
        }

        int existingIdx = chats.FindIndex(c => c.Id == resolved.Id);
        if (existingIdx < 0)
        {
            chats.Insert(0, resolved);
            existingIdx = 0;
            chatListGrid.ShowItems(chats.Cast<object>().ToList(), 0, 0);
        }

        chatListGrid.SelectedIndex = existingIdx;
        selectedChatIndex = existingIdx;
        await OpenSelectedChatAsync();
        SetFocusOnMessages(true);
    }

    static bool IsJumboEmojiMessage(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 16)
            return false;

        int emojiCount = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c == '\uFE0F' || c == '\uFE0E' || c == '\u200D' || c == '\u20E3')
            {
                i++;
                continue;
            }
            if (char.IsLetterOrDigit(c) || char.IsPunctuation(c))
                return false;

            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                i += 2;
            else
                i++;

            emojiCount++;
            if (emojiCount > 3)
                return false;
        }

        return emojiCount >= 1;
    }

    void TrimMemoryBeforeMediaPlayback()
    {
        LinkedListNode<long>? node = avatarBitmapOrder.First;
        while (node is not null && avatarBitmapOrder.Count > 14)
        {
            LinkedListNode<long>? next = node.Next;
            long id = node.Value;
            if (!chatTileTemplate.IsPeerRealized(id) && !senderAvatarTargets.ContainsKey(id) && id != activeChatId && id != service.AccountUserId)
            {
                avatarBitmapOrder.Remove(node);
                avatarBrushes.Remove(id);
                if (avatarBitmaps.Remove(id, out Bitmap? bmp))
                    bmp.Dispose();
            }
            node = next;
        }

        LinkedListNode<long>? photoNode = photoThumbOrder.First;
        while (photoNode is not null && photoThumbOrder.Count > 2)
        {
            LinkedListNode<long>? next = photoNode.Next;
            long oldId = photoNode.Value;
            if (!((oldId > 0 && photoTargets.ContainsKey(oldId)) || (oldId < 0 && docThumbTargets.ContainsKey(-oldId))))
            {
                photoThumbOrder.Remove(photoNode);
                if (photoThumbBitmaps.Remove(oldId, out Bitmap? oldBmp))
                    oldBmp.Dispose();
            }
            photoNode = next;
        }

        TrimChatHistoryCache(3);
        GC.Collect(2, GCCollectionMode.Optimized, false);
    }

    static bool IsVideoSticker(MessageItem msg) =>
        msg.MediaKind == MediaKind.Sticker
        && msg.DocumentId != 0
        && string.Equals(msg.DocumentMime, "video/webm", StringComparison.OrdinalIgnoreCase);

    static bool HasDirectMediaOrButtonAction(MessageItem msg) =>
        msg.AlbumItems is { Count: >= 2 }
        || (msg.MediaKind == MediaKind.Photo && msg.PhotoMediaId != 0)
        || ((msg.MediaKind == MediaKind.Voice || msg.MediaKind == MediaKind.Audio) && msg.DocumentId != 0)
        || ((msg.MediaKind == MediaKind.VideoNote || msg.MediaKind == MediaKind.Video || msg.MediaKind == MediaKind.Gif) && msg.DocumentId != 0)
        || IsVideoSticker(msg)
        || (msg.MediaKind == MediaKind.Poll && msg.Poll is { IsClosed: false })
        || msg.InlineButtons is { Count: > 0 };

    void OpenAlbumPickerModal(MessageItem msg)
    {
        if (msg.AlbumItems is not { Count: >= 2 } album)
            return;

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = string.IsNullOrWhiteSpace(msg.MediaBadge)
            ? Loc.T("Медиа в посте", "Post media")
            : msg.MediaBadge;
        actionModalSubtitle.Text = !string.IsNullOrWhiteSpace(msg.Text)
            ? msg.Text.Replace('\n', ' ')
            : Loc.T("Выберите видео или фото", "Choose a video or photo");

        for (int i = 0; i < album.Count; i++)
        {
            MessageItem item = album[i];
            if (item.MediaKind == MediaKind.Video || item.MediaKind == MediaKind.Gif)
            {
                string label = item.MediaKind == MediaKind.Gif
                    ? $"GIF {i + 1}"
                    : Loc.T($"Видео {i + 1}", $"Video {i + 1}");
                string meta = item.MediaKind == MediaKind.Gif
                    ? (item.DocumentSize > 0 ? FormatBytes(item.DocumentSize) : "GIF")
                    : (item.DocumentSize > 0 ? $"{FormatDuration(item.MediaDuration)} · {FormatBytes(item.DocumentSize)}" : FormatDuration(item.MediaDuration));
                string captionFallback = msg.Text;
                actionEntries.Add(new MenuRowEntry(label, () => meta, () =>
                {
                    CloseActionModal();
                    _ = OpenVideoOverlayAsync(item, captionFallback);
                    return Task.CompletedTask;
                }));
            }
            else if (item.HasPhotoMedia && item.PhotoMediaId != 0)
            {
                string label = Loc.T($"Фото {i + 1}", $"Photo {i + 1}");
                string meta = Loc.T("Открыть", "Open");
                long targetPhotoId = item.PhotoMediaId;
                actionEntries.Add(new MenuRowEntry(label, () => meta, () =>
                {
                    CloseActionModal();
                    OpenPhotoViewer(targetPhotoId);
                    return Task.CompletedTask;
                }));
            }
        }

        actionEntries.Add(new MenuRowEntry(Loc.T("Закрыть", "Close"), false, () =>
        {
            CloseActionModal();
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionModalScroll.ScrollToTop();
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    string GetPostCommentsButtonHint(MessageItem msg)
    {
        if (activeChatCanSend)
            return "Y";
        return HasDirectMediaOrButtonAction(msg) ? "START" : "A";
    }

    void ActivateSelectedMessage()
    {
        if (selectedMessageIndex < 0 || selectedMessageIndex >= loadedMessages.Count)
        {
            if (activeChatCanSend)
                OpenComposer(replyTo: null);
            return;
        }

        MessageItem msg = loadedMessages[selectedMessageIndex];
        if (focusOnReplyQuote && msg.ReplyToMsgId > 0)
        {
            focusOnReplyQuote = false;
            HighlightSelectedMessage();
            UpdateFooterLegend();
            _ = JumpToMessageAsync(msg.ReplyToMsgId, returnToMsgId: msg.Id);
            return;
        }

        if (msg.AlbumItems is { Count: >= 2 } album)
        {
            if (AlbumHasVideo(album))
                OpenAlbumPickerModal(msg);
            else
                OpenPhotoViewer(msg.PhotoMediaId);
            return;
        }

        switch (msg.MediaKind)
        {
            case MediaKind.Photo when msg.PhotoMediaId != 0:
                OpenPhotoViewer(msg.PhotoMediaId);
                break;

            case MediaKind.Voice when msg.DocumentId != 0:
            case MediaKind.Audio when msg.DocumentId != 0:
                _ = ToggleVoicePlaybackAsync(msg);
                break;

            case MediaKind.VideoNote when msg.DocumentId != 0:
            case MediaKind.Video when msg.DocumentId != 0:
            case MediaKind.Gif when msg.DocumentId != 0:
                _ = OpenVideoOverlayAsync(msg);
                break;

            case MediaKind.Sticker when IsVideoSticker(msg):
                _ = OpenVideoOverlayAsync(msg);
                break;

            case MediaKind.Poll when msg.Poll is { IsClosed: false }:
                OpenPollVoteModal(msg);
                break;

            default:
                if (HasUnrevealedSpoiler(msg))
                {
                    revealedSpoilerMsgIds.Add(msg.Id);
                    UpdateSingleMessageView(selectedMessageIndex);
                    UpdateFooterLegend();
                }
                else if (msg.InlineButtons is { Count: > 0 })
                    OpenInlineButtonsModal(msg);
                else if (activeChatIsChannel && !activeChatCanSend && (msg.HasComments || msg.RepliesCount > 0))
                    _ = OpenCommentsThreadAsync(msg);
                else if (activeChatCanSend)
                    OpenComposer(replyTo: msg);
                break;
        }
    }

    async Task ToggleVoicePlaybackAsync(MessageItem msg)
    {
        if (activeVoiceDocId == msg.DocumentId && inlineVoicePlayer is not null)
        {
            if (inlineVoicePlayer.State == MediaState.Playing)
            {
                inlineVoicePlayer.Pause();
            }
            else
            {
                if (inlineVoicePlayer.State == MediaState.Ended)
                    inlineVoicePlayer.Seek(TimeSpan.Zero);
                inlineVoicePlayer.Play();
            }
            UpdateVoiceProgress();
            UpdateFooterLegend();
            return;
        }

        if (loadingVoiceDocId == msg.DocumentId)
            return;

        StopVoicePlayback();
        mediaPlayerOverlay.Close();

        loadingVoiceDocId = msg.DocumentId;
        activeVoiceDocId = msg.DocumentId;
        string author = string.IsNullOrWhiteSpace(msg.Sender) ? Loc.T("Голосовое", "Voice") : msg.Sender;
        voiceBarTitle.Text = Loc.T($"Загрузка: {author}...", $"Loading: {author}...");
        voiceBarTime.Text = FormatDuration(msg.MediaDuration);
        voiceBarFill.Width = 0;
        voicePlayerBar.IsVisible = true;

        string ext = msg.DocumentMime.Contains("mpeg", StringComparison.OrdinalIgnoreCase) ? "mp3"
            : msg.DocumentMime.Contains("wav", StringComparison.OrdinalIgnoreCase) ? "wav"
            : "ogg";

        string? filePath = await service.DownloadDocumentToFileAsync(msg.DocumentId, ext);
        if (loadingVoiceDocId != msg.DocumentId)
            return;
        loadingVoiceDocId = 0;

        if (string.IsNullOrEmpty(filePath))
        {
            voiceBarTitle.Text = string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Ошибка загрузки аудио", "Audio download failed") : service.LastError;
            activeVoiceDocId = 0;
            return;
        }

        try
        {
            TrimMemoryBeforeMediaPlayback();
            MediaPlayer opened = await MediaPlayer.OpenAsync(filePath);
            if (activeVoiceDocId != msg.DocumentId)
            {
                opened.Dispose();
                return;
            }

            inlineVoicePlayer = opened;
            long finishedDocId = msg.DocumentId;
            inlineVoicePlayer.Ended += () => Dispatcher.UIThread.Post(() => OnInlineVoiceEnded(finishedDocId));
            inlineVoicePlayer.Failed += () =>
            {
                voiceBarTitle.Text = Loc.T("Ошибка воспроизведения аудио", "Audio playback error");
                StopVoicePlayback(keepBarText: true);
            };
            inlineVoicePlayer.Play();
            voiceBarTitle.Text = $"{(msg.MediaKind == MediaKind.Voice ? Loc.T("Голосовое", "Voice") : Loc.T("Аудио", "Audio"))} · {author}";
            voiceProgressTimer.Start();
            UpdateVoiceProgress();
            UpdateFooterLegend();
        }
        catch (Exception ex)
        {
            voiceBarTitle.Text = Loc.T($"Не удалось воспроизвести: {ex.Message}", $"Playback failed: {ex.Message}");
            activeVoiceDocId = 0;
        }
    }

    void SeekInlineVoice(double deltaSeconds)
    {
        if (inlineVoicePlayer is null || inlineVoicePlayer.Duration is not TimeSpan dur || dur.TotalSeconds <= 0.5)
            return;

        double target = Math.Clamp(inlineVoicePlayer.Position.TotalSeconds + deltaSeconds, 0, Math.Max(0, dur.TotalSeconds - 0.2));
        inlineVoicePlayer.Seek(TimeSpan.FromSeconds(target));
        UpdateVoiceProgress();
    }

    void OnInlineVoiceEnded(long finishedDocId)
    {
        if (activeVoiceDocId != finishedDocId)
            return;

        int currentIdx = -1;
        for (int i = 0; i < loadedMessages.Count; i++)
        {
            if (loadedMessages[i].DocumentId == finishedDocId)
            {
                currentIdx = i;
                break;
            }
        }

        if (currentIdx >= 0)
        {
            for (int i = currentIdx + 1; i < loadedMessages.Count; i++)
            {
                MessageItem candidate = loadedMessages[i];
                if ((candidate.MediaKind == MediaKind.Voice || candidate.MediaKind == MediaKind.Audio) && candidate.DocumentId != 0)
                {
                    selectedMessageIndex = i;
                    HighlightSelectedMessage();
                    if (i < messageBubbleBorders.Count)
                        messagesScroll.EnsureChildVisible(messageBubbleBorders[i], padding: 28);
                    _ = ToggleVoicePlaybackAsync(candidate);
                    return;
                }
            }
        }

        StopVoicePlayback();
    }

    void StopVoicePlayback(bool keepBarText = false)
    {
        voiceProgressTimer.Stop();
        loadingVoiceDocId = 0;
        activeVoiceDocId = 0;

        if (inlineVoicePlayer is not null)
        {
            inlineVoicePlayer.Dispose();
            inlineVoicePlayer = null;
        }

        if (!keepBarText)
            voicePlayerBar.IsVisible = false;

        UpdateVoiceProgress();
        UpdateFooterLegend();
    }

    void UpdateVoiceProgress()
    {
        double ratio = 0;
        if (inlineVoicePlayer is not null && inlineVoicePlayer.Duration is TimeSpan dur && dur.TotalSeconds > 0.1)
        {
            ratio = Math.Clamp(inlineVoicePlayer.Position.TotalSeconds / dur.TotalSeconds, 0, 1);
            voiceBarFill.Width = voiceBarTrack.Width * ratio;
            voiceBarTime.Text = $"{FormatDuration(inlineVoicePlayer.Position.TotalSeconds)} / {FormatDuration(dur.TotalSeconds)}";
        }

        foreach (var kv in voiceBubbleUis)
        {
            VoiceBubbleUi ui = kv.Value;
            bool isThis = kv.Key == activeVoiceDocId && inlineVoicePlayer is not null;
            bool playing = isThis && inlineVoicePlayer!.State == MediaState.Playing;

            ui.PlayIcon.IsVisible = !playing;
            ui.PauseIcon.IsVisible = playing;
            ui.Waveform.SetProgress(isThis ? ratio : 0);
        }
    }

    async Task OpenVideoOverlayAsync(MessageItem msg, string? captionFallback = null)
    {
        StopVoicePlayback();

        bool isRound = msg.MediaKind == MediaKind.VideoNote;
        string title = string.IsNullOrWhiteSpace(msg.Sender) ? msg.MediaBadge : $"{msg.Sender} · {msg.MediaBadge}";
        string caption = !string.IsNullOrWhiteSpace(msg.Text) ? msg.Text : (captionFallback ?? "");
        mediaPlayerOverlay.ShowLoading(title, caption, isRound);
        FocusHelper.Focus(this);

        string ext = string.Equals(msg.DocumentMime, "video/webm", StringComparison.OrdinalIgnoreCase) ? "webm" : "mp4";
        string? filePath = await service.DownloadDocumentToFileAsync(msg.DocumentId, ext);
        if (!mediaPlayerOverlay.IsOpen)
            return;

        if (string.IsNullOrEmpty(filePath))
        {
            mediaPlayerOverlay.ShowError(string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Не удалось скачать видео", "Failed to download video") : service.LastError);
            return;
        }

        TrimMemoryBeforeMediaPlayback();
        await mediaPlayerOverlay.StartFileAsync(filePath, loop: msg.MediaKind == MediaKind.Gif || msg.MediaKind == MediaKind.Sticker);
    }

    async Task LoadSenderAvatarAsync(long senderId, long photoId, CancellationToken ct)
    {
        if (!avatarsInFlight.Add(senderId))
            return;

        try
        {
            string? path = await service.GetAvatarFilePathAsync(senderId, photoId, ct);
            if (ct.IsCancellationRequested || string.IsNullOrEmpty(path))
                return;

            Bitmap? bitmap = await DecodeBitmapFromFileAsync(path, 44, ct);
            if (bitmap is null)
                return;

            if (ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }

                ImageBrush brush = CacheAvatarBitmap(senderId, bitmap);
                chatTileTemplate.ApplyAvatar(senderId, brush);

                if (senderAvatarTargets.TryGetValue(senderId, out var targets))
                {
                    for (int i = 0; i < targets.Count; i++)
                        ApplyBrushToAvatar(targets[i].Avatar, targets[i].Initials, brush);
                }

                if (activeChatId == senderId)
                    ApplyBrushToAvatar(chatHeaderAvatar, chatHeaderInitials, brush);
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            avatarsInFlight.Remove(senderId);
        }
    }

    void AddPhotoTarget(long photoId, Image img, Control? placeholder)
    {
        if (!photoTargets.TryGetValue(photoId, out var list))
        {
            list = new List<(Image Img, Control? Placeholder)>(2);
            photoTargets[photoId] = list;
        }
        list.Add((img, placeholder));
    }

    void AddDocThumbTarget(long docId, Image img, Control? placeholder)
    {
        if (!docThumbTargets.TryGetValue(docId, out var list))
        {
            list = new List<(Image Img, Control? Placeholder)>(2);
            docThumbTargets[docId] = list;
        }
        list.Add((img, placeholder));
    }

    void RetryMissingVisibleMedia()
    {
        if (photoLoadCts is null || loadedMessages.Count == 0)
            return;

        CancellationToken ct = photoLoadCts.Token;
        long reqChatId = activeCommentThread?.DiscussionChatId ?? activeChatId;
        int selCenter = selectedMessageIndex >= 0 ? Math.Clamp(selectedMessageIndex, 0, loadedMessages.Count - 1) : loadedMessages.Count - 1;
        int viewCenter = EstimateViewportCenterIndex();

        for (int i = 0; i < loadedMessages.Count; i++)
        {
            if (Math.Abs(i - selCenter) > 12 && Math.Abs(i - viewCenter) > 12)
                continue;

            MessageItem m = loadedMessages[i];
            if (m.PhotoMediaId != 0
                && service.Config.AutoLoadPhotos
                && !photosInFlight.Contains(m.PhotoMediaId)
                && photoTargets.TryGetValue(m.PhotoMediaId, out var pList))
            {
                bool needs = false;
                for (int j = 0; j < pList.Count; j++)
                {
                    if (pList[j].Img.Source is null)
                    {
                        needs = true;
                        break;
                    }
                }
                if (needs)
                    _ = LoadMessagePhotoThumbAsync(m.PhotoMediaId, ct);
            }

            if (m.DocumentId != 0
                && (m.MediaKind == MediaKind.Sticker || m.HasDocumentThumb)
                && !docThumbsInFlight.Contains(m.DocumentId)
                && docThumbTargets.TryGetValue(m.DocumentId, out var dList))
            {
                bool needs = false;
                for (int j = 0; j < dList.Count; j++)
                {
                    if (dList[j].Img.Source is null)
                    {
                        needs = true;
                        break;
                    }
                }
                if (needs)
                    _ = LoadDocumentThumbAsync(m.DocumentId, m.MediaKind == MediaKind.Sticker ? 180 : 220, reqChatId, (int)m.Id, ct);
            }
        }
    }

    async Task LoadDocumentThumbAsync(long docId, int targetWidth, long chatId, int messageId, CancellationToken ct)
    {
        if (!docThumbsInFlight.Add(docId))
            return;

        try
        {
            string? path = await service.DownloadDocumentThumbFileAsync(docId, chatId, messageId, forceRedownload: false, ct);
            if (ct.IsCancellationRequested || string.IsNullOrEmpty(path))
                return;

            int decodeW = Math.Min(targetWidth, 200);
            Bitmap? bitmap = await DecodeBitmapFromFileAsync(path, decodeW, ct);
            if (bitmap is null && !ct.IsCancellationRequested)
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                string? freshPath = await service.DownloadDocumentThumbFileAsync(docId, chatId, messageId, forceRedownload: true, ct);
                if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(freshPath))
                    bitmap = await DecodeBitmapFromFileAsync(freshPath, decodeW, ct);
            }
            if (bitmap is null)
                return;

            if (ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }

                Bitmap cached = CachePhotoThumb(-docId, bitmap);
                if (docThumbTargets.TryGetValue(docId, out var targets))
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        targets[i].Img.Source = cached;
                        if (targets[i].Placeholder is not null)
                            targets[i].Placeholder!.IsVisible = false;
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            docThumbsInFlight.Remove(docId);
        }
    }

    async Task LoadMessagePhotoThumbAsync(long photoId, CancellationToken ct)
    {
        if (!photosInFlight.Add(photoId))
            return;

        try
        {
            string? path = await service.DownloadMessagePhotoFileAsync(photoId, fullSize: false, ct);
            if (ct.IsCancellationRequested || string.IsNullOrEmpty(path))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (photoTargets.TryGetValue(photoId, out var list))
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (list[i].Placeholder is TextBlock tb)
                                tb.Text = Loc.T("Фото", "Photo");
                        }
                    }
                });
                return;
            }

            Bitmap? bitmap = await DecodeBitmapFromFileAsync(path, 220, ct);
            if (bitmap is null)
                return;

            if (ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }

                Bitmap cached = CachePhotoThumb(photoId, bitmap);
                if (photoTargets.TryGetValue(photoId, out var targets))
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        targets[i].Img.Source = cached;
                        if (targets[i].Placeholder is not null)
                            targets[i].Placeholder!.IsVisible = false;
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            photosInFlight.Remove(photoId);
        }
    }

    Bitmap CachePhotoThumb(long photoKey, Bitmap bitmap)
    {
        if (photoThumbBitmaps.TryGetValue(photoKey, out Bitmap? existing))
        {
            if (!ReferenceEquals(existing, bitmap))
                bitmap.Dispose();
            photoThumbOrder.Remove(photoKey);
            photoThumbOrder.AddLast(photoKey);
            return existing;
        }

        photoThumbBitmaps[photoKey] = bitmap;
        photoThumbOrder.AddLast(photoKey);

        LinkedListNode<long>? node = photoThumbOrder.First;
        while (node is not null && photoThumbOrder.Count > MaxCachedPhotoBitmaps)
        {
            LinkedListNode<long>? next = node.Next;
            long oldId = node.Value;
            if (!((oldId > 0 && photoTargets.ContainsKey(oldId)) || (oldId < 0 && docThumbTargets.ContainsKey(-oldId))))
            {
                photoThumbOrder.Remove(node);
                if (photoThumbBitmaps.Remove(oldId, out Bitmap? oldBmp))
                    oldBmp.Dispose();
            }
            node = next;
        }
        return bitmap;
    }

    void ClearMessageVisualTree()
    {
        ClearJumpFlash();
        messagesPanel.Children.Clear();
        messageBubbleBorders.Clear();
        messageReplyBorders.Clear();
        messageBubbleIsSticker.Clear();
        messagePanelChildIndices.Clear();
        highlightedMessageIndex = -1;
        highlightedReplyIndex = -1;
        highlightedReplyFocused = false;
    }

    void DisposeAllPhotoBitmaps()
    {
        foreach (Bitmap bmp in photoThumbBitmaps.Values)
            bmp.Dispose();
        photoThumbBitmaps.Clear();
        photoThumbOrder.Clear();
    }

    void ResetPhotoState(bool disposeBitmaps = false)
    {
        photoLoadCts?.Cancel();
        photoLoadCts?.Dispose();
        photoLoadCts = null;
        photoTargets.Clear();
        docThumbTargets.Clear();
        pendingMediaLoads.Clear();
        senderAvatarTargets.Clear();
        photosInFlight.Clear();
        docThumbsInFlight.Clear();
        if (disposeBitmaps)
            DisposeAllPhotoBitmaps();
    }

    static bool HasSaveableMedia(MessageItem msg)
    {
        if (msg.AlbumItems is { Count: >= 2 } album)
        {
            for (int i = 0; i < album.Count; i++)
            {
                if ((album[i].HasPhotoMedia && album[i].PhotoMediaId != 0) || album[i].DocumentId != 0)
                    return true;
            }
            return false;
        }

        return (msg.HasPhotoMedia && msg.PhotoMediaId != 0) || msg.DocumentId != 0;
    }

    void StartSaveMediaFlow(MessageItem msg)
    {
        long targetChatId = IsInCommentThread && activeCommentThread is { DiscussionChatId: > 0 } thread
            ? thread.DiscussionChatId
            : activeChatId;

        if (msg.AlbumItems is { Count: >= 2 } album)
        {
            var saveable = new List<MessageItem>();
            for (int i = 0; i < album.Count; i++)
            {
                if ((album[i].HasPhotoMedia && album[i].PhotoMediaId != 0) || album[i].DocumentId != 0)
                    saveable.Add(album[i]);
            }

            if (saveable.Count == 0)
                return;

            if (saveable.Count == 1)
            {
                MessageItem only = saveable[0];
                fileBrowserOverlay.OpenSaveFolder(
                    TelegramService.SuggestSaveFileName(only),
                    null,
                    (dir, fileName) => _ = SaveSingleMediaAsync(targetChatId, only, dir, fileName),
                    RestoreFocus);
                UpdateFooterLegend();
                return;
            }

            actionEntries.Clear();
            selectedActionIndex = 0;
            actionModalTitle.Text = Loc.T("Сохранить альбом", "Save album");
            actionModalSubtitle.Text = Loc.T($"Файлов: {saveable.Count}", $"Items: {saveable.Count}");

            actionEntries.Add(new MenuRowEntry(
                Loc.T($"Сохранить весь альбом ({saveable.Count})", $"Save entire album ({saveable.Count})"),
                true,
                () =>
                {
                    CloseActionModal();
                    fileBrowserOverlay.OpenSaveFolder(
                        $"album_{msg.Id}",
                        Loc.T($"Весь альбом ({saveable.Count} шт.)", $"Whole album ({saveable.Count} items)"),
                        (dir, unusedFile) => _ = SaveAlbumMediaAsync(targetChatId, saveable, dir),
                        RestoreFocus);
                    UpdateFooterLegend();
                    return Task.CompletedTask;
                }));

            for (int i = 0; i < saveable.Count; i++)
            {
                MessageItem item = saveable[i];
                string suggested = TelegramService.SuggestSaveFileName(item);
                string label = $"{i + 1}. {suggested}";
                string meta = item.DocumentSize > 0 ? FileBrowserOverlay.FormatFileSize(item.DocumentSize) : (item.HasPhotoMedia ? Loc.T("Фото", "Photo") : "");
                actionEntries.Add(new MenuRowEntry(label, () => meta, () =>
                {
                    CloseActionModal();
                    fileBrowserOverlay.OpenSaveFolder(
                        suggested,
                        null,
                        (dir, fileName) => _ = SaveSingleMediaAsync(targetChatId, item, dir, fileName),
                        RestoreFocus);
                    UpdateFooterLegend();
                    return Task.CompletedTask;
                }));
            }

            RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
            actionOverlay.IsVisible = true;
            UpdateFooterLegend();
            FocusHelper.Focus(this);
            return;
        }

        fileBrowserOverlay.OpenSaveFolder(
            TelegramService.SuggestSaveFileName(msg),
            null,
            (dir, fileName) => _ = SaveSingleMediaAsync(targetChatId, msg, dir, fileName),
            RestoreFocus);
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    async Task SaveSingleMediaAsync(long chatId, MessageItem msg, string destDir, string fileName)
    {
        ShowToast(Loc.T("Сохранение", "Saving"), fileName);
        int lastPct = -1;
        long lastUiMs = 0;

        string? savedPath = await service.SaveMessageMediaToFileAsync(
            chatId,
            msg,
            destDir,
            fileName,
            (done, total) =>
            {
                int pct = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : -1;
                long now = Environment.TickCount64;
                if (pct == lastPct && now - lastUiMs < 250)
                    return;
                lastPct = pct;
                lastUiMs = now;
                Dispatcher.UIThread.Post(() =>
                {
                    statusText.Text = pct >= 0
                        ? Loc.T($"Сохранение {pct}%...", $"Saving {pct}%...")
                        : Loc.T($"Сохранение {FileBrowserOverlay.FormatFileSize(done)}...", $"Saving {FileBrowserOverlay.FormatFileSize(done)}...");
                });
            });

        UpdateStatusBadge();
        if (!string.IsNullOrEmpty(savedPath))
            ShowToast(Loc.T("Сохранено", "Saved"), Path.GetFileName(savedPath));
        else
            ShowToast(Loc.T("Ошибка сохранения", "Save failed"), string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Не удалось сохранить файл", "Failed to save file") : service.LastError);
    }

    async Task SaveAlbumMediaAsync(long chatId, List<MessageItem> items, string destDir)
    {
        int savedCount = 0;
        ShowToast(Loc.T("Сохранение альбома", "Saving album"), $"0 / {items.Count}");

        for (int i = 0; i < items.Count; i++)
        {
            MessageItem item = items[i];
            string suggested = TelegramService.SuggestSaveFileName(item);
            statusText.Text = Loc.T($"Сохранение {i + 1}/{items.Count}...", $"Saving {i + 1}/{items.Count}...");
            string? path = await service.SaveMessageMediaToFileAsync(chatId, item, destDir, suggested);
            if (!string.IsNullOrEmpty(path))
                savedCount++;
        }

        UpdateStatusBadge();
        if (savedCount == items.Count)
            ShowToast(Loc.T("Альбом сохранён", "Album saved"), $"{savedCount} / {items.Count}");
        else if (savedCount > 0)
            ShowToast(Loc.T("Сохранено частично", "Partially saved"), $"{savedCount} / {items.Count}");
        else
            ShowToast(Loc.T("Ошибка сохранения", "Save failed"), string.IsNullOrWhiteSpace(service.LastError) ? Loc.T("Не удалось сохранить альбом", "Failed to save album") : service.LastError);
    }

    void OnOpenSharedMediaItem(long cid, MessageItem msg)
    {
        if (msg.HasPhotoMedia && msg.PhotoMediaId != 0)
        {
            viewerPhotos = new List<MessageItem> { msg };
            viewerPhotoIndex = 0;
            TrimMemoryBeforeMediaPlayback();
            ShowViewerPhotoAtIndex();
            return;
        }

        if (msg.MediaKind == MediaKind.Video || msg.MediaKind == MediaKind.Gif || msg.MediaKind == MediaKind.VideoNote)
        {
            _ = OpenVideoOverlayAsync(msg);
            return;
        }

        if (msg.MediaKind == MediaKind.Audio || msg.MediaKind == MediaKind.Voice)
        {
            _ = ToggleVoicePlaybackAsync(msg);
            return;
        }

        OnSaveSharedMediaItem(cid, msg);
    }

    void OnJumpToSharedMediaItem(long cid, MessageItem msg)
    {
        _ = JumpToSharedMediaItemAsync(cid, msg);
    }

    async Task JumpToSharedMediaItemAsync(long cid, MessageItem msg)
    {
        if (cid != activeChatId)
        {
            int idx = chats.FindIndex(c => c.Id == cid);
            if (idx >= 0)
            {
                chatListGrid.SelectedIndex = idx;
                selectedChatIndex = idx;
                await OpenSelectedChatAsync();
            }
        }
        SetFocusOnMessages(true);
        await JumpToMessageAsync(msg.Id);
    }

    void OnSaveSharedMediaItem(long cid, MessageItem msg)
    {
        fileBrowserOverlay.OpenSaveFolder(
            TelegramService.SuggestSaveFileName(msg),
            null,
            (dir, fileName) => _ = SaveSingleMediaAsync(cid, msg, dir, fileName),
            RestoreFocus);
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void OpenPhotoViewer(long targetPhotoId = 0)
    {
        viewerPhotos = new List<MessageItem>();
        for (int i = 0; i < loadedMessages.Count; i++)
        {
            MessageItem m = loadedMessages[i];
            if (m.AlbumItems is { Count: >= 2 } album)
            {
                for (int j = 0; j < album.Count; j++)
                {
                    if (album[j].HasPhotoMedia && album[j].PhotoMediaId != 0)
                        viewerPhotos.Add(album[j]);
                }
            }
            else if (m.HasPhotoMedia && m.PhotoMediaId != 0)
            {
                viewerPhotos.Add(m);
            }
        }
        if (viewerPhotos.Count == 0)
            return;

        int found = targetPhotoId != 0 ? viewerPhotos.FindIndex(m => m.PhotoMediaId == targetPhotoId) : -1;
        viewerPhotoIndex = found >= 0 ? found : viewerPhotos.Count - 1;
        TrimMemoryBeforeMediaPlayback();
        ShowViewerPhotoAtIndex();
    }

    void StepViewerPhoto(int delta)
    {
        if (viewerPhotos.Count <= 1)
            return;

        viewerPhotoIndex = (viewerPhotoIndex + delta + viewerPhotos.Count) % viewerPhotos.Count;
        ShowViewerPhotoAtIndex();
    }

    void ShowViewerPhotoAtIndex()
    {
        MessageItem msg = viewerPhotos[viewerPhotoIndex];
        viewerFullBitmap?.Dispose();
        viewerFullBitmap = null;
        viewerLoadedWidth = 0;

        photoThumbBitmaps.TryGetValue(msg.PhotoMediaId, out Bitmap? preview);
        string title = string.IsNullOrWhiteSpace(msg.Sender) ? chatHeaderTitle.Text ?? Loc.T("Фото", "Photo") : $"{msg.Sender} · {msg.Time}";
        string counter = $"{viewerPhotoIndex + 1} / {viewerPhotos.Count}";
        photoViewer.Show(title, msg.Text, counter, preview);
        FocusHelper.Focus(this);

        _ = LoadViewerFullPhotoAsync(msg.PhotoMediaId, targetWidth: 640);
    }

    int viewerLoadedWidth;

    async Task LoadViewerFullPhotoAsync(long photoId, int targetWidth = 640)
    {
        if (viewerLoadedWidth >= targetWidth)
            return;

        string? path = await service.DownloadMessagePhotoFileAsync(photoId, fullSize: true);
        if (!photoViewer.IsOpen || viewerPhotos.Count == 0 || viewerPhotos[viewerPhotoIndex].PhotoMediaId != photoId)
            return;

        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            Bitmap? bmp = await DecodeBitmapFromFileAsync(path, targetWidth);
            if (bmp is null)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!photoViewer.IsOpen || viewerPhotos.Count == 0 || viewerPhotos[viewerPhotoIndex].PhotoMediaId != photoId)
                {
                    bmp.Dispose();
                    return;
                }
                if (viewerLoadedWidth >= targetWidth)
                {
                    bmp.Dispose();
                    return;
                }
                viewerLoadedWidth = targetWidth;
                viewerFullBitmap?.Dispose();
                viewerFullBitmap = bmp;
                photoViewer.SetBitmap(bmp);
            });
        }
        catch
        {
        }
    }

    void ClosePhotoViewer()
    {
        photoViewer.Close();
        viewerFullBitmap?.Dispose();
        viewerFullBitmap = null;
        RestoreFocus();
    }

    void OnServiceIncomingMessage(long chatId, MessageItem item)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ChatItem? chat = null;
            for (int i = 0; i < allChats.Count; i++)
            {
                if (allChats[i].Id == chatId)
                {
                    chat = allChats[i];
                    break;
                }
            }

            if (chat is not null)
            {
                string preview = !string.IsNullOrWhiteSpace(item.Text) ? item.Text : item.MediaBadge;
                chat.LastMessage = preview.Replace('\n', ' ');
                chat.Time = item.Time;
                chat.LastMessageId = item.Id;
                chat.LastMessageIsOutgoing = item.IsOutgoing && !chat.IsChannel;
                if (item.IsRead && item.Id > chat.ReadOutboxMaxId)
                    chat.ReadOutboxMaxId = (int)item.Id;

                bool unreadFlipped = false;
                if (chatId != activeChatId && !item.IsOutgoing)
                {
                    unreadFlipped = !chat.HasUnread;
                    chat.Unread++;
                    chat.HasUnread = true;
                }

                MoveChatToTopOfSection(chat);
                chatTileTemplate.UpdateChatRow(chat);
                if (unreadFlipped)
                {
                    RebuildFolderUnreadCounts();
                    UpdateFolderUnreadBadges();
                }

                if (service.Config.NotificationsEnabled
                    && currentScreen != ScreenMode.Auth
                    && (currentScreen != ScreenMode.Chats || chatId != activeChatId)
                    && !item.IsOutgoing
                    && !chat.IsMuted)
                {
                    ShowToast(chat.Title, preview, chat.Id, chat.Initials, chat.AccentHex);
                }
            }

            if (IsInCommentThread && activeCommentThread is { } thread)
            {
                if (chatId == thread.DiscussionChatId
                    && thread.DiscussionRootMsgId != 0
                    && (item.ReplyToMsgId == thread.DiscussionRootMsgId || loadedMessages.Any(m => m.Id == item.ReplyToMsgId)))
                {
                    if (!loadedMessages.Any(m => m.Id == item.Id))
                    {
                        if (item.ReplyToMsgId == thread.DiscussionRootMsgId)
                        {
                            item.ReplyToMsgId = 0;
                            item.ReplySender = "";
                            item.ReplySnippet = "";
                        }
                        thread.PostMessage.RepliesCount++;
                        thread.TotalCount++;
                        baseChatSubtitle = FormatCommentsHeaderSubtitle(thread.ChannelChat.Title, thread.TotalCount);
                        chatHeaderSubtitle.Text = baseChatSubtitle;

                        bool needReplyFetch = item.ReplyToMsgId > 0
                            && string.IsNullOrWhiteSpace(item.ReplySender)
                            && !TryFillReplyFromList(item, loadedMessages);
                        bool wasAtBottom = selectedMessageIndex >= loadedMessages.Count - 1;
                        if (loadedMessages.Count == 0)
                        {
                            loadedMessages.Add(item);
                            selectedMessageIndex = 0;
                            RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
                        }
                        else
                        {
                            loadedMessages.Add(item);
                            if (wasAtBottom)
                                selectedMessageIndex = loadedMessages.Count - 1;
                            AppendSingleMessage(item, scrollToBottom: wasAtBottom);
                        }
                        if (needReplyFetch)
                            _ = ResolveIncomingReplyPreviewAsync(chatId, item);
                        UpdateFooterLegend();
                    }
                }
            }
            else if (chatId == activeChatId && hasNewerHistory)
            {
                if (!item.IsOutgoing)
                    unreadBelowCount++;
                UpdateJumpToBottomIndicator();
            }
            else if (chatId == activeChatId && !hasNewerHistory)
            {
                bool exists = false;
                for (int i = loadedMessages.Count - 1; i >= 0; i--)
                {
                    if (loadedMessages[i].Id == item.Id)
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    bool needReplyFetch = item.ReplyToMsgId > 0
                        && string.IsNullOrWhiteSpace(item.ReplySender)
                        && !TryFillReplyFromList(item, loadedMessages);
                    bool wasAtBottom = selectedMessageIndex >= loadedMessages.Count - 1;
                    if (item.GroupedId != 0
                        && TelegramService.IsAlbumMedia(item)
                        && loadedMessages.Count > 0
                        && loadedMessages[^1].GroupedId == item.GroupedId
                        && TelegramService.IsAlbumMedia(loadedMessages[^1]))
                    {
                        MessageItem last = loadedMessages[^1];
                        if (last.AlbumItems is null)
                            last.AlbumItems = new List<MessageItem> { last };
                        last.AlbumItems.Add(item);
                        if (string.IsNullOrWhiteSpace(last.Text) && !string.IsNullOrWhiteSpace(item.Text))
                            last.Text = item.Text;
                        last.MediaBadge = TelegramService.FormatAlbumBadge(last.AlbumItems);
                        UpdateSingleMessageView(loadedMessages.Count - 1);
                        if (wasAtBottom)
                            messagesScroll.ScrollToBottom();
                    }
                    else
                    {
                        loadedMessages.Add(item);
                        if (wasAtBottom)
                        {
                            selectedMessageIndex = loadedMessages.Count - 1;
                            unreadBelowCount = 0;
                        }
                        else if (!item.IsOutgoing)
                        {
                            unreadBelowCount++;
                        }
                        AppendSingleMessage(item, scrollToBottom: wasAtBottom);
                        if (needReplyFetch)
                            _ = ResolveIncomingReplyPreviewAsync(chatId, item);
                    }
                    UpdateJumpToBottomIndicator();
                    SyncActiveChatToCache();
                    UpdateFooterLegend();
                }

                if (!item.IsOutgoing && chat is not null)
                    _ = MarkChatReadAsync(chat, (int)item.Id);
            }
            else if (chatCache.TryGetValue(chatId, out CachedChatState? bgCached))
            {
                bool existsInBg = false;
                for (int i = bgCached.Messages.Count - 1; i >= 0; i--)
                {
                    if (bgCached.Messages[i].Id == item.Id)
                    {
                        existsInBg = true;
                        break;
                    }
                }

                if (!existsInBg)
                {
                    TryFillReplyFromList(item, bgCached.Messages);
                    if (item.GroupedId != 0
                        && TelegramService.IsAlbumMedia(item)
                        && bgCached.Messages.Count > 0
                        && bgCached.Messages[^1].GroupedId == item.GroupedId
                        && TelegramService.IsAlbumMedia(bgCached.Messages[^1]))
                    {
                        MessageItem last = bgCached.Messages[^1];
                        last.AlbumItems ??= new List<MessageItem> { last };
                        last.AlbumItems.Add(item);
                        if (string.IsNullOrWhiteSpace(last.Text) && !string.IsNullOrWhiteSpace(item.Text))
                            last.Text = item.Text;
                        last.MediaBadge = TelegramService.FormatAlbumBadge(last.AlbumItems);
                    }
                    else
                    {
                        bgCached.Messages.Add(item);
                        if (bgCached.Messages.Count > MaxLoadedMessages)
                        {
                            bgCached.Messages.RemoveAt(0);
                            bgCached.OldestLoadedMessageId = (int)bgCached.Messages[0].Id;
                            bgCached.HasMoreHistory = true;
                        }
                    }
                    bgCached.LastSyncedTopMsgId = item.Id;
                }
            }
        });
    }

    static bool TryFillReplyFromList(MessageItem item, IReadOnlyList<MessageItem> list)
    {
        if (item.ReplyToMsgId <= 0 || !string.IsNullOrWhiteSpace(item.ReplySender))
            return false;

        int targetId = item.ReplyToMsgId;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            MessageItem candidate = list[i];
            MessageItem? matched = null;
            if (candidate.Id == targetId)
            {
                matched = candidate;
            }
            else if (candidate.AlbumItems is not null)
            {
                for (int j = 0; j < candidate.AlbumItems.Count; j++)
                {
                    if (candidate.AlbumItems[j].Id == targetId)
                    {
                        matched = candidate.AlbumItems[j];
                        break;
                    }
                }
            }

            if (matched is null)
                continue;

            item.ReplySender = matched.Sender;
            if (string.IsNullOrWhiteSpace(item.ReplySnippet) || IsReplyPlaceholder(item.ReplySnippet))
            {
                string preview = !string.IsNullOrWhiteSpace(matched.Text)
                    ? matched.Text.Replace('\n', ' ')
                    : matched.MediaBadge;
                item.ReplySnippet = preview;
            }
            return true;
        }

        return false;
    }

    static bool IsReplyPlaceholder(string? snippet) =>
        string.Equals(snippet, "Ответ на сообщение", StringComparison.Ordinal)
        || string.Equals(snippet, "Reply", StringComparison.Ordinal);

    async Task ResolveIncomingReplyPreviewAsync(long chatId, MessageItem item)
    {
        if (item.ReplyToMsgId <= 0 || !string.IsNullOrWhiteSpace(item.ReplySender))
            return;

        (string Sender, string Snippet)? resolved = await service.ResolveReplyPreviewAsync(chatId, item.ReplyToMsgId);
        if (resolved is null)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            item.ReplySender = resolved.Value.Sender;
            if (string.IsNullOrWhiteSpace(item.ReplySnippet) || IsReplyPlaceholder(item.ReplySnippet))
                item.ReplySnippet = resolved.Value.Snippet;

            long expectedChatId = activeCommentThread?.DiscussionChatId ?? activeChatId;
            if (expectedChatId != chatId)
                return;

            int idx = loadedMessages.IndexOf(item);
            if (idx >= 0)
            {
                UpdateSingleMessageView(idx);
                if (!IsInCommentThread)
                    SyncActiveChatToCache();
            }
        });
    }

    void OnServiceTypingChanged(long chatId, string label)
    {
        if (chatId != activeChatId)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (chatId != activeChatId)
                return;

            chatHeaderSubtitle.Text = label;
            chatHeaderSubtitle.Foreground = AppTheme.Current.Accent;
            typingTimer.Stop();
            typingTimer.Start();
        });
    }

    void OnServiceUserStatusChanged(long userId, string statusTextValue)
    {
        Dispatcher.UIThread.Post(() =>
        {
            for (int i = 0; i < allChats.Count; i++)
            {
                if (allChats[i].Id == userId)
                {
                    allChats[i].Subtitle = statusTextValue;
                    break;
                }
            }

            if (userId == activeChatId)
            {
                baseChatSubtitle = statusTextValue;
                if (!typingTimer.IsEnabled)
                {
                    chatHeaderSubtitle.Text = statusTextValue;
                    chatHeaderSubtitle.Foreground = AppTheme.Current.TextMuted;
                }
            }
        });
    }

    void OnServiceOutboxReadUpdated(long chatId, int maxId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ChatItem? chat = null;
            for (int i = 0; i < allChats.Count; i++)
            {
                if (allChats[i].Id == chatId)
                {
                    chat = allChats[i];
                    break;
                }
            }

            if (chat is not null && maxId > chat.ReadOutboxMaxId)
            {
                chat.ReadOutboxMaxId = maxId;
                chatTileTemplate.UpdateChatRow(chat);
            }

            if (chatId == activeChatId)
            {
                for (int i = 0; i < loadedMessages.Count; i++)
                {
                    MessageItem m = loadedMessages[i];
                    if (m.IsOutgoing && !m.IsRead && m.Id <= maxId)
                    {
                        m.IsRead = true;
                        if (outgoingReadIndicators.TryGetValue(m.Id, out Avalonia.Controls.Shapes.Path? path))
                        {
                            path.Data = DoubleCheckGeometry;
                            path.Stroke = AppTheme.Current.Accent;
                        }
                    }
                }
            }

            if (chatCache.TryGetValue(chatId, out CachedChatState? cached))
            {
                for (int i = 0; i < cached.Messages.Count; i++)
                {
                    MessageItem m = cached.Messages[i];
                    if (m.IsOutgoing && !m.IsRead && m.Id <= maxId)
                        m.IsRead = true;
                }
            }
        });
    }

    void MoveChatToTopOfSection(ChatItem chat)
    {
        int allIdx = allChats.IndexOf(chat);
        if (allIdx > 0 && !chat.IsPinned)
        {
            int allInsertAt = 0;
            while (allInsertAt < allChats.Count && allChats[allInsertAt].IsPinned && allChats[allInsertAt].IsArchived == chat.IsArchived)
                allInsertAt++;
            if (allIdx > allInsertAt)
            {
                allChats.RemoveAt(allIdx);
                allChats.Insert(allInsertAt, chat);
            }
        }

        if (folders.Count == 0)
            return;

        // Keep every cached folder list ordered without rebuilding all folders.
        foreach (var kv in folderChatCache)
        {
            int fIdx = kv.Key;
            if (fIdx < 0 || fIdx >= folders.Count)
                continue;
            ChatFolder folder = folders[fIdx];
            FolderCacheEntry entry = kv.Value;
            int idxInFolder = entry.Chats.IndexOf(chat);
            if (idxInFolder <= 0)
                continue;

            if (IsChatPinnedInFolder(folder, chat.Id, chat.IsPinned))
                continue;

            int insertAt = 0;
            while (insertAt < entry.Chats.Count && IsChatPinnedInFolder(folder, entry.Chats[insertAt].Id, entry.Chats[insertAt].IsPinned))
                insertAt++;

            if (idxInFolder > insertAt)
            {
                entry.Chats.RemoveAt(idxInFolder);
                entry.Chats.Insert(insertAt, chat);
                entry.GridItems.RemoveAt(idxInFolder);
                entry.GridItems.Insert(insertAt, chat);
            }
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
            return;

        int currentIdx = chats.IndexOf(chat);
        if (currentIdx <= 0)
            return;

        ChatFolder activeFolder = folders[selectedFolderIndex];
        if (IsChatPinnedInFolder(activeFolder, chat.Id, chat.IsPinned))
            return;

        int targetIdx = 0;
        while (targetIdx < chats.Count && IsChatPinnedInFolder(activeFolder, chats[targetIdx].Id, chats[targetIdx].IsPinned))
            targetIdx++;

        if (currentIdx <= targetIdx)
            return;

        long prevSelectedId = chatListGrid.SelectedIndex >= 0 && chatListGrid.SelectedIndex < chats.Count
            ? chats[chatListGrid.SelectedIndex].Id
            : chat.Id;

        chats.RemoveAt(currentIdx);
        chats.Insert(targetIdx, chat);

        int newSelectedIdx = chats.FindIndex(c => c.Id == prevSelectedId);
        if (newSelectedIdx < 0)
            newSelectedIdx = 0;

        selectedChatIndex = newSelectedIdx;
        List<object> showList = string.IsNullOrWhiteSpace(searchQuery)
            && folderChatCache.TryGetValue(selectedFolderIndex, out FolderCacheEntry? activeEntry)
            ? new List<object>(activeEntry.GridItems)
            : chats.Cast<object>().ToList();
        chatListGrid.ShowItems(showList, newSelectedIdx, 0, o => ((ChatItem)o).Id);
    }

    void QueueAvatarsForRange(int startIndex, int count, CancellationToken ct)
    {
        if (chats.Count == 0 || ct.IsCancellationRequested)
            return;

        int start = Math.Clamp(startIndex, 0, chats.Count - 1);
        int end = Math.Min(chats.Count, start + count);
        for (int i = start; i < end; i++)
        {
            ChatItem chat = chats[i];
            if (!chat.HasPhoto || avatarBitmaps.ContainsKey(chat.Id))
                continue;

            _ = LoadAvatarAsync(chat, chat.PhotoId, ct);
        }
    }

    async Task LoadAvatarAsync(ChatItem chat, long photoId, CancellationToken ct)
    {
        if (!avatarsInFlight.Add(chat.Id))
            return;

        try
        {
            string? path = await service.GetAvatarFilePathAsync(chat.Id, photoId, ct);
            if (ct.IsCancellationRequested || string.IsNullOrEmpty(path))
                return;

            Bitmap? bitmap = await DecodeBitmapFromFileAsync(path, 44, ct);
            if (bitmap is null)
                return;

            if (ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }

                ImageBrush brush = CacheAvatarBitmap(chat.Id, bitmap);
                chatTileTemplate.ApplyAvatar(chat.Id, brush);

                if (activeChatId == chat.Id)
                    ApplyBrushToAvatar(chatHeaderAvatar, chatHeaderInitials, brush);
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            avatarsInFlight.Remove(chat.Id);
        }
    }

    ImageBrush CacheAvatarBitmap(long peerId, Bitmap bitmap)
    {
        if (avatarBitmaps.TryGetValue(peerId, out Bitmap? existing))
        {
            if (!ReferenceEquals(existing, bitmap))
                bitmap.Dispose();
            avatarBitmapOrder.Remove(peerId);
            avatarBitmapOrder.AddLast(peerId);
            if (avatarBrushes.TryGetValue(peerId, out ImageBrush? existingBrush))
                return existingBrush;
            var existingWrap = new ImageBrush(existing) { Stretch = Stretch.UniformToFill };
            avatarBrushes[peerId] = existingWrap;
            return existingWrap;
        }

        var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
        avatarBitmaps[peerId] = bitmap;
        avatarBrushes[peerId] = brush;
        avatarBitmapOrder.AddLast(peerId);

        if (avatarBitmapOrder.Count <= MaxCachedAvatarBitmaps)
            return brush;

        LinkedListNode<long>? node = avatarBitmapOrder.First;
        while (node is not null && avatarBitmapOrder.Count > MaxCachedAvatarBitmaps)
        {
            LinkedListNode<long>? next = node.Next;
            long candidateId = node.Value;
            if (!chatTileTemplate.IsPeerRealized(candidateId)
                && !senderAvatarTargets.ContainsKey(candidateId)
                && candidateId != activeChatId
                && candidateId != service.AccountUserId)
            {
                avatarBitmapOrder.Remove(node);
                avatarBrushes.Remove(candidateId);
                if (avatarBitmaps.Remove(candidateId, out Bitmap? oldBmp))
                    oldBmp.Dispose();
            }
            node = next;
        }
        return brush;
    }

    void ResetAvatarBitmaps()
    {
        avatarLoadCts?.Cancel();
        avatarsInFlight.Clear();
        foreach (Bitmap bmp in avatarBitmaps.Values)
            bmp.Dispose();
        avatarBitmaps.Clear();
        avatarBrushes.Clear();
        avatarBitmapOrder.Clear();
    }

    static void ApplyBrushToAvatar(Border avatarBorder, TextBlock initialsBlock, ImageBrush brush)
    {
        avatarBorder.Background = brush;
        if (initialsBlock.IsVisible)
            initialsBlock.IsVisible = false;
    }

    void SetHeaderAvatarFallback(string initials, string accentHex)
    {
        chatHeaderAvatar.Background = ParseBrush(accentHex, "#2B5278");
        chatHeaderInitials.Text = initials;
        chatHeaderInitials.IsVisible = !string.IsNullOrEmpty(initials);
    }

    void ApplyHeaderAvatar(ChatItem chat)
    {
        if (avatarBrushes.TryGetValue(chat.Id, out ImageBrush? brush))
            ApplyBrushToAvatar(chatHeaderAvatar, chatHeaderInitials, brush);
        else
            SetHeaderAvatarFallback(chat.Initials, chat.AccentHex);
    }

    async Task PromptTextAsync(string title, string description, string initialValue, Action<string> onResult)
    {
        if (Guide.IsAvailable && !Guide.IsVisible)
        {
            try
            {
                string? entered = await Guide.ShowKeyboardAsync(title, description, initialValue, maxLength: 512);
                if (Dispatcher.UIThread.CheckAccess())
                {
                    RestoreFocus();
                    if (entered is not null)
                        onResult(entered);
                }
                else
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        RestoreFocus();
                        if (entered is not null)
                            onResult(entered);
                    });
                }
                return;
            }
            catch
            {
            }
        }

        keyboard.Open(title, initialValue, onResult, RestoreFocus);
    }

    void OpenComposer(MessageItem? replyTo, string initialText = "")
    {
        if (!activeChatCanSend || service.State != LoginState.Connected || activeChatId == 0)
            return;

        if (IsInCommentThread && activeCommentThread is { DiscussionChatId: > 0, DiscussionRootMsgId: > 0 } thread)
        {
            string cTitle = replyTo is not null
                ? Loc.T($"Ответ ({replyTo.Sender})", $"Reply ({replyTo.Sender})")
                : Loc.T("Комментарий", "Comment");
            string cDesc = replyTo is not null && !string.IsNullOrWhiteSpace(replyTo.Text)
                ? Loc.T($"На: {replyTo.Text[..Math.Min(48, replyTo.Text.Length)]}", $"To: {replyTo.Text[..Math.Min(48, replyTo.Text.Length)]}")
                : Loc.T("Введите текст комментария", "Enter comment text");

            _ = PromptTextAsync(
                cTitle,
                cDesc,
                initialText,
                text =>
                {
                    if (!string.IsNullOrWhiteSpace(text))
                        _ = SendCommentAndRefreshAsync(thread, text, replyTo);
                });
            return;
        }

        ChatItem? chat = chats.FirstOrDefault(c => c.Id == activeChatId);
        if (chat is null || !chat.CanSendMessages)
            return;

        string title = replyTo is not null
            ? Loc.T($"Ответ ({replyTo.Sender})", $"Reply ({replyTo.Sender})")
            : Loc.T($"Сообщение: {chat.Title}", $"Message: {chat.Title}");
        string desc = replyTo is not null && !string.IsNullOrWhiteSpace(replyTo.Text)
            ? Loc.T($"На: {replyTo.Text[..Math.Min(48, replyTo.Text.Length)]}", $"To: {replyTo.Text[..Math.Min(48, replyTo.Text.Length)]}")
            : Loc.T("Введите текст сообщения", "Enter message text");

        _ = PromptTextAsync(
            title,
            desc,
            initialText,
            text =>
            {
                if (!string.IsNullOrWhiteSpace(text))
                    _ = SendMessageAndRefreshAsync(chat, text, replyTo);
            });
    }

    void OpenMediaPicker(MessageItem? replyTo)
    {
        if (!activeChatCanSend || service.State != LoginState.Connected || activeChatId == 0)
            return;

        TrimMemoryBeforeMediaPlayback();

        string contextTitle;
        if (replyTo is not null)
            contextTitle = Loc.T($"Ответ: {replyTo.Sender}", $"Reply: {replyTo.Sender}");
        else if (IsInCommentThread && activeCommentThread is { } thread)
            contextTitle = Loc.T($"Коммент.: {thread.ChannelChat.Title}", $"Comment: {thread.ChannelChat.Title}");
        else
            contextTitle = chatHeaderTitle.Text ?? "";

        mediaPickerOverlay.Open(
            contextTitle,
            sendEmoji: text =>
            {
                if (IsInCommentThread && activeCommentThread is { DiscussionChatId: > 0, DiscussionRootMsgId: > 0 } cThread)
                {
                    _ = SendCommentAndRefreshAsync(cThread, text, replyTo);
                    return;
                }
                ChatItem? targetChat = chats.FirstOrDefault(c => c.Id == activeChatId);
                if (targetChat is not null && targetChat.CanSendMessages)
                    _ = SendMessageAndRefreshAsync(targetChat, text, replyTo);
            },
            sendDocument: docId => _ = SendMediaAndRefreshAsync(docId, replyTo),
            composeWithText: draft => OpenComposer(replyTo, initialText: draft),
            closed: () =>
            {
                UpdateFooterLegend();
                RestoreFocus();
            });
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void OpenFileAttachBrowser(MessageItem? replyTo)
    {
        if (!activeChatCanSend || service.State != LoginState.Connected || activeChatId == 0)
            return;

        fileBrowserOverlay.OpenPickFile(
            filePath => ShowAttachConfirmMenu(filePath, replyTo),
            RestoreFocus);
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    void ShowAttachConfirmMenu(string filePath, MessageItem? replyTo)
    {
        long size = 0;
        try { size = new FileInfo(filePath).Length; } catch { }
        string fileName = Path.GetFileName(filePath);
        var (kind, _) = FileBrowserOverlay.ClassifyAttachment(filePath);

        string title = kind switch
        {
            AttachmentKind.Photo => Loc.T("Отправить фото", "Send photo"),
            AttachmentKind.Video => Loc.T("Отправить видео", "Send video"),
            _ => Loc.T("Отправить файл", "Send file"),
        };

        actionEntries.Clear();
        selectedActionIndex = 0;
        actionModalTitle.Text = title;
        actionModalSubtitle.Text = $"{fileName} · {FileBrowserOverlay.FormatFileSize(size)}";

        actionEntries.Add(new MenuRowEntry(Loc.T("Отправить", "Send"), true, () =>
        {
            CloseActionModal();
            _ = SendLocalFileAndRefreshAsync(filePath, caption: null, replyTo);
            return Task.CompletedTask;
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("Добавить подпись и отправить", "Add caption & send"), false, () =>
        {
            CloseActionModal();
            _ = PromptTextAsync(
                Loc.T("Подпись к медиа", "Media caption"),
                Loc.T("Введите текст подписи (можно оставить пустым)", "Enter caption text (optional)"),
                "",
                caption => _ = SendLocalFileAndRefreshAsync(filePath, caption, replyTo));
            return Task.CompletedTask;
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("Выбрать другой файл", "Choose another file"), false, () =>
        {
            CloseActionModal();
            OpenFileAttachBrowser(replyTo);
            return Task.CompletedTask;
        }));

        actionEntries.Add(new MenuRowEntry(Loc.T("Отмена", "Cancel"), false, () =>
        {
            CloseActionModal();
            return Task.CompletedTask;
        }));

        RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex);
        actionOverlay.IsVisible = true;
        UpdateFooterLegend();
        FocusHelper.Focus(this);
    }

    async Task SendLocalFileAndRefreshAsync(string filePath, string? caption, MessageItem? replyTo)
    {
        string fileName = Path.GetFileName(filePath);
        int lastPct = -1;
        long lastUiMs = 0;
        void OnProgress(long done, long total)
        {
            int pct = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : -1;
            long now = Environment.TickCount64;
            if (pct == lastPct && now - lastUiMs < 250)
                return;
            lastPct = pct;
            lastUiMs = now;
            Dispatcher.UIThread.Post(() =>
            {
                statusText.Text = pct >= 0
                    ? Loc.T($"Отправка {pct}%...", $"Uploading {pct}%...")
                    : Loc.T($"Отправка {FileBrowserOverlay.FormatFileSize(done)}...", $"Uploading {FileBrowserOverlay.FormatFileSize(done)}...");
            });
        }

        if (IsInCommentThread && activeCommentThread is { DiscussionChatId: > 0, DiscussionRootMsgId: > 0 } thread)
        {
            ShowToast(Loc.T("Отправка", "Uploading"), fileName);
            statusText.Text = Loc.T("Отправка...", "Uploading...");
            int replyId = replyTo is not null ? (int)replyTo.Id : thread.DiscussionRootMsgId;
            MessageItem? sentComment = await service.SendLocalFileAsync(thread.DiscussionChatId, filePath, caption, replyId, OnProgress);
            if (sentComment is not null)
            {
                if (replyTo is not null)
                {
                    sentComment.ReplySender = replyTo.Sender;
                    sentComment.ReplySnippet = !string.IsNullOrWhiteSpace(replyTo.Text) ? replyTo.Text.Replace('\n', ' ') : replyTo.MediaBadge;
                }
                else
                {
                    sentComment.ReplyToMsgId = 0;
                }

                thread.PostMessage.RepliesCount++;
                thread.TotalCount++;

                if (ReferenceEquals(activeCommentThread, thread))
                {
                    baseChatSubtitle = FormatCommentsHeaderSubtitle(thread.ChannelChat.Title, thread.TotalCount);
                    chatHeaderSubtitle.Text = baseChatSubtitle;
                    if (!loadedMessages.Any(m => m.Id == sentComment.Id))
                    {
                        loadedMessages.Add(sentComment);
                        selectedMessageIndex = loadedMessages.Count - 1;
                        if (loadedMessages.Count == 1)
                            RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
                        else
                            AppendSingleMessage(sentComment, scrollToBottom: true);
                    }
                }
                UpdateStatusBadge();
                UpdateFooterLegend();
                ShowToast(Loc.T("Отправлено", "Sent"), fileName);
            }
            else
            {
                string err = string.IsNullOrWhiteSpace(service.LastError)
                    ? Loc.T("Не удалось отправить файл", "Failed to send file")
                    : service.LastError;
                UpdateStatusBadge();
                ShowToast(Loc.T("Ошибка", "Error"), err);
            }
            return;
        }

        ChatItem? chat = chats.FirstOrDefault(c => c.Id == activeChatId);
        if (chat is null || !chat.CanSendMessages)
            return;

        ShowToast(Loc.T("Отправка", "Uploading"), fileName);
        statusText.Text = Loc.T("Отправка...", "Uploading...");
        int msgReplyId = replyTo is not null ? (int)replyTo.Id : (activeForumTopic?.Id ?? 0);
        MessageItem? sent = await service.SendLocalFileAsync(chat.Id, filePath, caption, msgReplyId, OnProgress);
        if (sent is not null)
        {
            if (replyTo is not null)
            {
                sent.ReplySender = replyTo.Sender;
                sent.ReplySnippet = !string.IsNullOrWhiteSpace(replyTo.Text) ? replyTo.Text.Replace('\n', ' ') : replyTo.MediaBadge;
            }

            if (activeChatId == chat.Id && !hasNewerHistory && !loadedMessages.Any(m => m.Id == sent.Id))
            {
                loadedMessages.Add(sent);
                selectedMessageIndex = loadedMessages.Count - 1;
                AppendSingleMessage(sent, scrollToBottom: true);
                SyncActiveChatToCache(persistToDisk: true);
            }

            string preview = !string.IsNullOrWhiteSpace(sent.Text) ? sent.Text : (!string.IsNullOrWhiteSpace(sent.MediaBadge) ? sent.MediaBadge : fileName);
            chat.LastMessage = preview.Replace('\n', ' ');
            chat.Time = sent.Time;
            chat.LastMessageId = sent.Id;
            chat.LastMessageIsOutgoing = !chat.IsChannel;
            if (sent.IsRead && sent.Id > chat.ReadOutboxMaxId)
                chat.ReadOutboxMaxId = (int)sent.Id;
            chatTileTemplate.UpdateChatRow(chat);
            MoveChatToTopOfSection(chat);
            UpdateStatusBadge();
            UpdateFooterLegend();
            ShowToast(Loc.T("Отправлено", "Sent"), fileName);
        }
        else
        {
            string err = string.IsNullOrWhiteSpace(service.LastError)
                ? Loc.T("Не удалось отправить файл", "Failed to send file")
                : service.LastError;
            UpdateStatusBadge();
            ShowToast(Loc.T("Ошибка", "Error"), err);
        }
    }

    async Task SendMediaAndRefreshAsync(long docId, MessageItem? replyTo)
    {
        if (IsInCommentThread && activeCommentThread is { DiscussionChatId: > 0, DiscussionRootMsgId: > 0 } thread)
        {
            statusText.Text = Loc.T("Отправка...", "Sending...");
            int replyId = replyTo is not null ? (int)replyTo.Id : thread.DiscussionRootMsgId;
            MessageItem? sentComment = await service.SendDocumentMediaAsync(thread.DiscussionChatId, docId, replyId);
            if (sentComment is not null)
            {
                if (replyTo is not null)
                {
                    sentComment.ReplySender = replyTo.Sender;
                    sentComment.ReplySnippet = !string.IsNullOrWhiteSpace(replyTo.Text) ? replyTo.Text.Replace('\n', ' ') : replyTo.MediaBadge;
                }
                else
                {
                    sentComment.ReplyToMsgId = 0;
                }

                thread.PostMessage.RepliesCount++;
                thread.TotalCount++;

                if (ReferenceEquals(activeCommentThread, thread))
                {
                    baseChatSubtitle = FormatCommentsHeaderSubtitle(thread.ChannelChat.Title, thread.TotalCount);
                    chatHeaderSubtitle.Text = baseChatSubtitle;
                    if (!loadedMessages.Any(m => m.Id == sentComment.Id))
                    {
                        loadedMessages.Add(sentComment);
                        selectedMessageIndex = loadedMessages.Count - 1;
                        if (loadedMessages.Count == 1)
                            RebuildMessageViews(preserveScroll: false, scrollToBottom: true);
                        else
                            AppendSingleMessage(sentComment, scrollToBottom: true);
                    }
                }
                UpdateStatusBadge();
                UpdateFooterLegend();
            }
            else
            {
                string err = string.IsNullOrWhiteSpace(service.LastError)
                    ? Loc.T("Не удалось отправить медиа", "Failed to send media")
                    : service.LastError;
                statusText.Text = err;
                ShowToast(Loc.T("Ошибка", "Error"), err);
            }
            return;
        }

        ChatItem? chat = chats.FirstOrDefault(c => c.Id == activeChatId);
        if (chat is null || !chat.CanSendMessages)
            return;

        statusText.Text = Loc.T("Отправка...", "Sending...");
        int msgReplyId = replyTo is not null ? (int)replyTo.Id : (activeForumTopic?.Id ?? 0);
        MessageItem? sent = await service.SendDocumentMediaAsync(chat.Id, docId, msgReplyId);
        if (sent is not null)
        {
            if (replyTo is not null)
            {
                sent.ReplySender = replyTo.Sender;
                sent.ReplySnippet = !string.IsNullOrWhiteSpace(replyTo.Text) ? replyTo.Text.Replace('\n', ' ') : replyTo.MediaBadge;
            }

            if (activeChatId == chat.Id && !hasNewerHistory && !loadedMessages.Any(m => m.Id == sent.Id))
            {
                loadedMessages.Add(sent);
                selectedMessageIndex = loadedMessages.Count - 1;
                AppendSingleMessage(sent, scrollToBottom: true);
                SyncActiveChatToCache(persistToDisk: true);
            }

            chat.LastMessage = !string.IsNullOrWhiteSpace(sent.MediaBadge) ? sent.MediaBadge : Loc.T("Стикер", "Sticker");
            chat.Time = sent.Time;
            chat.LastMessageId = sent.Id;
            chat.LastMessageIsOutgoing = !chat.IsChannel;
            if (sent.IsRead && sent.Id > chat.ReadOutboxMaxId)
                chat.ReadOutboxMaxId = (int)sent.Id;
            chatTileTemplate.UpdateChatRow(chat);
            MoveChatToTopOfSection(chat);
            UpdateStatusBadge();
            UpdateFooterLegend();
        }
        else
        {
            string err = string.IsNullOrWhiteSpace(service.LastError)
                ? Loc.T("Не удалось отправить медиа", "Failed to send media")
                : service.LastError;
            statusText.Text = err;
            ShowToast(Loc.T("Ошибка", "Error"), err);
        }
    }

    async Task SendMessageAndRefreshAsync(ChatItem chat, string text, MessageItem? replyTo)
    {
        statusText.Text = Loc.T("Отправка...", "Sending...");
        int replyId = replyTo is not null ? (int)replyTo.Id : (activeForumTopic?.Id ?? 0);
        MessageItem? sent = await service.SendMessageAsync(chat.Id, text, replyId);
        if (sent is not null)
        {
            if (replyTo is not null)
            {
                sent.ReplySender = replyTo.Sender;
                sent.ReplySnippet = !string.IsNullOrWhiteSpace(replyTo.Text) ? replyTo.Text.Replace('\n', ' ') : replyTo.MediaBadge;
            }

            if (activeChatId == chat.Id && !loadedMessages.Any(m => m.Id == sent.Id))
            {
                loadedMessages.Add(sent);
                selectedMessageIndex = loadedMessages.Count - 1;
                AppendSingleMessage(sent, scrollToBottom: true);
                SyncActiveChatToCache(persistToDisk: true);
            }

            chat.LastMessage = TextSanitizer.CleanMessageText(text).Replace('\n', ' ');
            chat.Time = sent.Time;
            chat.LastMessageId = sent.Id;
            chat.LastMessageIsOutgoing = !chat.IsChannel;
            if (sent.IsRead && sent.Id > chat.ReadOutboxMaxId)
                chat.ReadOutboxMaxId = (int)sent.Id;
            chatTileTemplate.UpdateChatRow(chat);
            MoveChatToTopOfSection(chat);
            UpdateStatusBadge();
            UpdateFooterLegend();
        }
        else
        {
            statusText.Text = string.IsNullOrWhiteSpace(service.LastError)
                ? Loc.T("Не удалось отправить сообщение", "Failed to send message")
                : service.LastError;
        }
    }

    void UpdatePanelFocus()
    {
        ThemePalette p = AppTheme.Current;
        chatsFocusBar.Background = focusOnMessages ? Brushes.Transparent : p.Accent;
        messagesFocusBar.Background = focusOnMessages ? p.Accent : Brushes.Transparent;
        chatsContainer.Opacity = focusOnMessages ? 0.88 : 1.0;
        messagesContainer.Opacity = focusOnMessages ? 1.0 : 0.94;
    }

    void MoveSelectedMessage(int delta)
    {
        if (loadedMessages.Count == 0)
            return;

        if (selectedMessageIndex < 0)
            selectedMessageIndex = loadedMessages.Count - 1;
        else
            selectedMessageIndex = Math.Clamp(selectedMessageIndex + delta, 0, loadedMessages.Count - 1);

        focusOnReplyQuote = false;
        HighlightSelectedMessage();
        UpdateFooterLegend();

        if (selectedMessageIndex < messageBubbleBorders.Count)
            messagesScroll.EnsureChildVisible(messageBubbleBorders[selectedMessageIndex], padding: 28);

        LoadVisibleMediaAround(selectedMessageIndex);

        if (selectedMessageIndex <= 3)
            TryLoadOlderMessages();
        if (hasNewerHistory && selectedMessageIndex >= loadedMessages.Count - 4)
            TryLoadNewerMessages();
        UpdateJumpToBottomIndicator();
    }

    void NavigateDirection(GamePadButton dir)
    {
        if (keyboard.IsOpen)
        {
            keyboard.HandleButton(dir);
            return;
        }

        if (fileBrowserOverlay.IsOpen)
        {
            fileBrowserOverlay.HandleButton(dir);
            return;
        }

        if (sharedMediaOverlay.IsOpen)
        {
            sharedMediaOverlay.HandleButton(dir);
            return;
        }

        if (mediaPickerOverlay.IsOpen)
        {
            mediaPickerOverlay.HandleButton(dir);
            return;
        }

        if (proxyOverlay.IsVisible)
        {
            if (dir == GamePadButton.DPadUp)
            {
                selectedProxyIndex = Math.Max(0, selectedProxyIndex - 1);
                HighlightMenuList(proxyEntries, selectedProxyIndex);
            }
            else if (dir == GamePadButton.DPadDown)
            {
                selectedProxyIndex = Math.Min(proxyEntries.Count - 1, selectedProxyIndex + 1);
                HighlightMenuList(proxyEntries, selectedProxyIndex);
            }
            return;
        }

        if (actionOverlay.IsVisible)
        {
            if (actionEntries.Count == 0)
                return;
            if (dir == GamePadButton.DPadUp)
            {
                selectedActionIndex = Math.Max(0, selectedActionIndex - 1);
                HighlightMenuList(actionEntries, selectedActionIndex);
                actionModalScroll.EnsureChildVisible(actionEntries[selectedActionIndex].RowBorder, 10);
            }
            else if (dir == GamePadButton.DPadDown)
            {
                selectedActionIndex = Math.Min(actionEntries.Count - 1, selectedActionIndex + 1);
                HighlightMenuList(actionEntries, selectedActionIndex);
                actionModalScroll.EnsureChildVisible(actionEntries[selectedActionIndex].RowBorder, 10);
            }
            return;
        }

        if (profileOverlay.IsVisible)
        {
            if (profileEntries.Count == 0)
                return;
            if (dir == GamePadButton.DPadUp)
            {
                selectedProfileIndex = Math.Max(0, selectedProfileIndex - 1);
                HighlightMenuList(profileEntries, selectedProfileIndex);
            }
            else if (dir == GamePadButton.DPadDown)
            {
                selectedProfileIndex = Math.Min(profileEntries.Count - 1, selectedProfileIndex + 1);
                HighlightMenuList(profileEntries, selectedProfileIndex);
            }
            return;
        }

        if (currentScreen == ScreenMode.Auth)
        {
            if (authEntries.Count == 0)
                return;
            if (dir == GamePadButton.DPadUp)
            {
                selectedAuthIndex = Math.Max(0, selectedAuthIndex - 1);
                HighlightMenuList(authEntries, selectedAuthIndex);
            }
            else if (dir == GamePadButton.DPadDown)
            {
                selectedAuthIndex = Math.Min(authEntries.Count - 1, selectedAuthIndex + 1);
                HighlightMenuList(authEntries, selectedAuthIndex);
            }
            return;
        }

        if (currentScreen == ScreenMode.Settings)
        {
            if (dir == GamePadButton.DPadUp)
            {
                selectedSettingsIndex = Math.Max(0, selectedSettingsIndex - 1);
                HighlightMenuList(settingsEntries, selectedSettingsIndex);
                EnsureSelectedSettingVisible();
            }
            else if (dir == GamePadButton.DPadDown)
            {
                selectedSettingsIndex = Math.Min(settingsEntries.Count - 1, selectedSettingsIndex + 1);
                HighlightMenuList(settingsEntries, selectedSettingsIndex);
                EnsureSelectedSettingVisible();
            }
            return;
        }

        if (!focusOnMessages)
            return;

        switch (dir)
        {
            case GamePadButton.DPadUp:
                MoveSelectedMessage(-1);
                break;

            case GamePadButton.DPadDown:
                MoveSelectedMessage(+1);
                break;

            case GamePadButton.DPadLeft:
                if (focusOnReplyQuote)
                {
                    focusOnReplyQuote = false;
                    HighlightSelectedMessage();
                    UpdateFooterLegend();
                }
                else
                {
                    SetFocusOnMessages(false);
                }
                break;

            case GamePadButton.DPadRight:
                if (!focusOnReplyQuote
                    && selectedMessageIndex >= 0
                    && selectedMessageIndex < loadedMessages.Count
                    && loadedMessages[selectedMessageIndex].ReplyToMsgId > 0)
                {
                    focusOnReplyQuote = true;
                    HighlightSelectedMessage();
                    UpdateFooterLegend();
                }
                break;
        }
    }

    void OnThumbStickMoved(object? sender, GamePadThumbStickMovedEventArgs e)
    {
        if (mediaPlayerOverlay.IsOpen)
            return;

        if (photoViewer.IsOpen)
        {
            if (photoViewer.IsZoomed && (Math.Abs(e.XPosition) > 0.12 || Math.Abs(e.YPosition) > 0.12))
            {
                photoViewer.Pan(-e.XPosition * 22.0, e.YPosition * 22.0);
                e.Handled = true;
            }
            return;
        }

        if (e.Side == GamePadSide.Right)
        {
            if (keyboard.IsOpen || proxyOverlay.IsVisible || profileOverlay.IsVisible || currentScreen == ScreenMode.Auth)
                return;

            if (inlineVoicePlayer is not null
                && activeVoiceDocId != 0
                && currentScreen == ScreenMode.Chats
                && !actionOverlay.IsVisible
                && Math.Abs(e.XPosition) > 0.45
                && Math.Abs(e.XPosition) > Math.Abs(e.YPosition))
            {
                long nowMs = (long)XboxApp.Now;
                if (nowMs <= 0)
                    nowMs = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
                if (nowMs >= nextVoiceSeekMs)
                {
                    nextVoiceSeekMs = nowMs + 350;
                    SeekInlineVoice(e.XPosition > 0 ? 5.0 : -5.0);
                }
                e.Handled = true;
                return;
            }

            if (Math.Abs(e.YPosition) > 0.05)
            {
                double mag = Math.Abs(e.YPosition);
                double delta = -Math.Sign(e.YPosition) * (0.25 * mag + 0.75 * mag * mag) * 44.0;
                if (fileBrowserOverlay.IsOpen)
                {
                    fileBrowserOverlay.SmoothScrollBy(delta);
                }
                else if (sharedMediaOverlay.IsOpen)
                {
                    sharedMediaOverlay.SmoothScrollBy(delta);
                }
                else if (mediaPickerOverlay.IsOpen)
                {
                    mediaPickerOverlay.SmoothScrollBy(delta);
                }
                else if (actionOverlay.IsVisible)
                {
                    actionModalScroll.SmoothScrollBy(delta);
                }
                else if (currentScreen == ScreenMode.Settings)
                {
                    settingsScroll.SmoothScrollBy(delta);
                }
                else
                {
                    messagesScroll.SmoothScrollBy(delta);
                    if (loadedMessages.Count > 0 && pendingMediaLoads.Count > 0)
                    {
                        double ratio = Math.Clamp(messagesScroll.Offset / Math.Max(1.0, messagesScroll.MaxOffset), 0, 1);
                        int estIdx = (int)Math.Round(ratio * (loadedMessages.Count - 1));
                        LoadVisibleMediaAround(estIdx);
                    }
                    if (delta < 0 && messagesScroll.Offset <= 120)
                        TryLoadOlderMessages();
                    if (delta > 0 && hasNewerHistory && messagesScroll.MaxOffset - messagesScroll.Offset <= 120)
                        TryLoadNewerMessages();
                    UpdateJumpToBottomIndicator();
                }
                e.Handled = true;
            }
            return;
        }

        if (e.Side == GamePadSide.Left)
        {
            if (currentScreen == ScreenMode.Chats && !keyboard.IsOpen && !fileBrowserOverlay.IsOpen && !sharedMediaOverlay.IsOpen && !proxyOverlay.IsVisible && !actionOverlay.IsVisible && !profileOverlay.IsVisible && !mediaPickerOverlay.IsOpen && !focusOnMessages)
                return;

            int dirY = Math.Abs(e.YPosition) >= Math.Abs(e.XPosition) && Math.Abs(e.YPosition) > 0.15
                ? (e.YPosition > 0 ? 1 : -1)
                : 0;
            int dirX = dirY == 0 && Math.Abs(e.XPosition) > 0.25
                ? (e.XPosition > 0 ? 1 : -1)
                : 0;

            if (dirY == 0 && dirX == 0)
            {
                lastLeftStickDirY = 0;
                lastLeftStickDirX = 0;
                nextLeftStickRepeatMs = 0;
                return;
            }

            long nowMs = (long)XboxApp.Now;
            if (nowMs <= 0)
                nowMs = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

            bool changed = dirY != lastLeftStickDirY || dirX != lastLeftStickDirX;
            if (!changed && nowMs < nextLeftStickRepeatMs)
                return;

            double mag = Math.Clamp(dirY != 0 ? Math.Abs(e.YPosition) : Math.Abs(e.XPosition), 0, 1);
            lastLeftStickDirY = dirY;
            lastLeftStickDirX = dirX;
            nextLeftStickRepeatMs = nowMs + (changed ? 280 : Math.Max(110, (long)GamePadInput.AnalogRepeatMs(mag)));

            if (dirY > 0) NavigateDirection(GamePadButton.DPadUp);
            else if (dirY < 0) NavigateDirection(GamePadButton.DPadDown);
            else if (dirX > 0) NavigateDirection(GamePadButton.DPadRight);
            else if (dirX < 0) NavigateDirection(GamePadButton.DPadLeft);

            e.Handled = true;
        }
    }

    void OnTriggerMoved(object? sender, GamePadTriggerMovedEventArgs e)
    {
        bool pressed = e.Position >= 0.55;
        bool released = e.Position < 0.25;

        bool wasPressed = e.Side == GamePadSide.Left ? leftTriggerPressed : rightTriggerPressed;
        if (released)
        {
            if (e.Side == GamePadSide.Left)
                leftTriggerPressed = false;
            else
                rightTriggerPressed = false;
            return;
        }

        if (!pressed || wasPressed)
            return;

        if (e.Side == GamePadSide.Left)
            leftTriggerPressed = true;
        else
            rightTriggerPressed = true;

        if (photoViewer.IsOpen)
        {
            photoViewer.AdjustZoom(e.Side == GamePadSide.Right ? 0.5 : -0.5);
            if (photoViewer.IsZoomed && viewerPhotoIndex >= 0 && viewerPhotoIndex < viewerPhotos.Count)
                _ = LoadViewerFullPhotoAsync(viewerPhotos[viewerPhotoIndex].PhotoMediaId, targetWidth: 1280);
            e.Handled = true;
            return;
        }

        if (fileBrowserOverlay.IsOpen)
        {
            if (fileBrowserOverlay.HandleTrigger(e.Side))
                e.Handled = true;
            return;
        }

        if (sharedMediaOverlay.IsOpen)
        {
            if (sharedMediaOverlay.HandleTrigger(e.Side))
                e.Handled = true;
            return;
        }

        if (mediaPickerOverlay.IsOpen)
        {
            if (mediaPickerOverlay.HandleTrigger(e.Side))
                e.Handled = true;
            return;
        }

        if (e.Side == GamePadSide.Left
            && focusOnMessages
            && currentScreen == ScreenMode.Chats
            && !keyboard.IsOpen
            && !fileBrowserOverlay.IsOpen
            && !proxyOverlay.IsVisible
            && !actionOverlay.IsVisible
            && !profileOverlay.IsVisible
            && !photoViewer.IsOpen
            && !mediaPlayerOverlay.IsOpen
            && activeChatCanSend
            && activeChatId != 0)
        {
            OpenFileAttachBrowser(replyTo: null);
            e.Handled = true;
            return;
        }

        if (e.Side == GamePadSide.Right
            && currentScreen == ScreenMode.Chats
            && !keyboard.IsOpen
            && !fileBrowserOverlay.IsOpen
            && !proxyOverlay.IsVisible
            && !actionOverlay.IsVisible
            && !profileOverlay.IsVisible
            && !photoViewer.IsOpen
            && !mediaPlayerOverlay.IsOpen
            && activeChatCanSend
            && activeChatId != 0)
        {
            OpenMediaPicker(replyTo: null);
            e.Handled = true;
        }
    }

    void OnGamePadButtonDown(object? sender, GamePadButtonEventArgs e)
    {
        if (keyboard.IsOpen)
        {
            if (keyboard.HandleButton(e.Button))
                e.Handled = true;
            return;
        }

        if (fileBrowserOverlay.IsOpen)
        {
            if (fileBrowserOverlay.HandleButton(e.Button))
                e.Handled = true;
            return;
        }

        if (mediaPlayerOverlay.IsOpen)
        {
            switch (e.Button)
            {
                case GamePadButton.A:
                    mediaPlayerOverlay.TogglePlayPause();
                    e.Handled = true;
                    break;
                case GamePadButton.LeftShoulder:
                case GamePadButton.DPadLeft:
                    mediaPlayerOverlay.SeekBy(-5);
                    e.Handled = true;
                    break;
                case GamePadButton.RightShoulder:
                case GamePadButton.DPadRight:
                    mediaPlayerOverlay.SeekBy(+5);
                    e.Handled = true;
                    break;
                case GamePadButton.B:
                    mediaPlayerOverlay.Close();
                    RestoreFocus();
                    e.Handled = true;
                    break;
            }
            return;
        }

        if (photoViewer.IsOpen)
        {
            switch (e.Button)
            {
                case GamePadButton.B:
                    ClosePhotoViewer();
                    e.Handled = true;
                    break;
                case GamePadButton.A:
                    photoViewer.CycleZoom();
                    if (photoViewer.IsZoomed && viewerPhotoIndex >= 0 && viewerPhotoIndex < viewerPhotos.Count)
                        _ = LoadViewerFullPhotoAsync(viewerPhotos[viewerPhotoIndex].PhotoMediaId, targetWidth: 1280);
                    e.Handled = true;
                    break;
                case GamePadButton.X:
                    photoViewer.Rotate90();
                    e.Handled = true;
                    break;
                case GamePadButton.Y:
                    if (viewerPhotoIndex >= 0 && viewerPhotoIndex < viewerPhotos.Count)
                        StartSaveMediaFlow(viewerPhotos[viewerPhotoIndex]);
                    e.Handled = true;
                    break;
                case GamePadButton.DPadUp:
                    if (photoViewer.IsZoomed)
                        photoViewer.Pan(0, 60);
                    e.Handled = true;
                    break;
                case GamePadButton.DPadDown:
                    if (photoViewer.IsZoomed)
                        photoViewer.Pan(0, -60);
                    e.Handled = true;
                    break;
                case GamePadButton.DPadLeft:
                    if (photoViewer.IsZoomed)
                        photoViewer.Pan(60, 0);
                    else
                        StepViewerPhoto(-1);
                    e.Handled = true;
                    break;
                case GamePadButton.DPadRight:
                    if (photoViewer.IsZoomed)
                        photoViewer.Pan(-60, 0);
                    else
                        StepViewerPhoto(+1);
                    e.Handled = true;
                    break;
                case GamePadButton.LeftShoulder:
                    StepViewerPhoto(-1);
                    e.Handled = true;
                    break;
                case GamePadButton.RightShoulder:
                    StepViewerPhoto(+1);
                    e.Handled = true;
                    break;
            }
            return;
        }

        if (sharedMediaOverlay.IsOpen)
        {
            if (sharedMediaOverlay.HandleButton(e.Button))
                e.Handled = true;
            return;
        }

        if (mediaPickerOverlay.IsOpen)
        {
            if (mediaPickerOverlay.HandleButton(e.Button))
                e.Handled = true;
            return;
        }

        if (proxyOverlay.IsVisible)
        {
            HandleMenuInput(e, proxyEntries, ref selectedProxyIndex, () => RenderMenuList(proxyItemsPanel, proxyEntries, selectedProxyIndex), CloseProxyModal);
            return;
        }

        if (actionOverlay.IsVisible)
        {
            HandleMenuInput(e, actionEntries, ref selectedActionIndex, () => RenderMenuList(actionItemsPanel, actionEntries, selectedActionIndex), CloseActionModal);
            return;
        }

        if (profileOverlay.IsVisible)
        {
            HandleMenuInput(e, profileEntries, ref selectedProfileIndex, () => RenderMenuList(peerActionsPanel, profileEntries, selectedProfileIndex), CloseProfileModal);
            return;
        }

        if (currentScreen == ScreenMode.Auth)
        {
            if (e.Button == GamePadButton.X)
            {
                _ = CycleLanguageAsync();
                e.Handled = true;
                return;
            }

            if (e.Button == GamePadButton.Y)
            {
                OpenProxyModal();
                e.Handled = true;
                return;
            }

            if (e.Button == GamePadButton.B)
            {
                if (authStep == AuthStep.QrCode || authStep == AuthStep.Phone || authStep == AuthStep.Password2FA)
                    ShowAuth(AuthStep.Method);
                else if (authStep == AuthStep.Code)
                    ShowAuth(AuthStep.Phone);
                else if (authStep == AuthStep.Method)
                    ShowAuth(AuthStep.ApiKeys);
                e.Handled = true;
                return;
            }

            HandleMenuInput(e, authEntries, ref selectedAuthIndex, () =>
            {
                if (authStep == AuthStep.QrCode)
                    HighlightMenuList(authEntries, selectedAuthIndex);
                else
                    RenderMenuList(authBodyPanel, authEntries, selectedAuthIndex);
            }, null);
            return;
        }

        if (currentScreen == ScreenMode.Settings)
        {
            HandleMenuInput(e, settingsEntries, ref selectedSettingsIndex, RenderSettingsScreen, () => SwitchScreen(ScreenMode.Chats));
            return;
        }

        switch (e.Button)
        {
            case GamePadButton.DPadUp:
            case GamePadButton.DPadDown:
            case GamePadButton.DPadLeft:
                if (focusOnMessages)
                {
                    NavigateDirection(e.Button);
                    e.Handled = true;
                }
                break;

            case GamePadButton.DPadRight:
                if (focusOnMessages)
                    NavigateDirection(GamePadButton.DPadRight);
                else
                    SetFocusOnMessages(true);
                e.Handled = true;
                break;

            case GamePadButton.RightShoulder:
                SwitchFolder(+1);
                e.Handled = true;
                break;

            case GamePadButton.LeftShoulder:
                SwitchFolder(-1);
                e.Handled = true;
                break;

            case GamePadButton.RightStick:
                if (focusOnMessages && activeChatId != 0)
                    _ = OpenPeerProfileAsync(activeCommentThread?.ChannelId ?? activeChatId);
                else
                    OpenPhotoViewer();
                e.Handled = true;
                break;

            case GamePadButton.LeftStick:
            case GamePadButton.Back:
                OpenSearchPrompt();
                e.Handled = true;
                break;

            case GamePadButton.A:
                if (focusOnMessages)
                {
                    if (isMultiSelectMode && selectedMessageIndex >= 0 && selectedMessageIndex < loadedMessages.Count)
                    {
                        MessageItem m = loadedMessages[selectedMessageIndex];
                        if (!selectedMessageIds.Add(m.Id))
                            selectedMessageIds.Remove(m.Id);
                        UpdateSingleMessageView(selectedMessageIndex);
                        UpdateFooterLegend();
                    }
                    else
                    {
                        ActivateSelectedMessage();
                    }
                    e.Handled = true;
                }
                break;

            case GamePadButton.Start:
                if (focusOnMessages && isMultiSelectMode)
                {
                    OpenMultiSelectActionsModal();
                }
                else if (activeChatNotMember && activeChatId != 0)
                {
                    ChatItem? target = chats.FirstOrDefault(c => c.Id == activeChatId);
                    if (target is not null)
                        _ = JoinChatAndRefreshAsync(target);
                }
                else if (activeChatCanSend)
                {
                    OpenComposer(replyTo: null);
                }
                else if (focusOnMessages && activeChatIsChannel && selectedMessageIndex >= 0 && selectedMessageIndex < loadedMessages.Count)
                {
                    MessageItem sel = loadedMessages[selectedMessageIndex];
                    if (sel.HasComments || sel.RepliesCount > 0)
                        _ = OpenCommentsThreadAsync(sel);
                }
                e.Handled = true;
                break;

            case GamePadButton.B:
                if (focusOnMessages)
                {
                    if (isMultiSelectMode)
                    {
                        ExitMultiSelectMode();
                    }
                    else if (focusOnReplyQuote)
                    {
                        focusOnReplyQuote = false;
                        HighlightSelectedMessage();
                        UpdateFooterLegend();
                    }
                    else if (jumpReturnStack.Count > 0)
                    {
                        _ = JumpToMessageAsync(jumpReturnStack.Pop(), recordReturn: false);
                    }
                    else if (IsInCommentThread)
                    {
                        CloseCommentThread();
                    }
                    else if (activeForumTopic is not null)
                    {
                        activeForumTopic = null;
                        _ = OpenSelectedChatAsync(forceRefresh: true);
                    }
                    else
                    {
                        SetFocusOnMessages(false);
                    }
                    e.Handled = true;
                }
                else if (!string.IsNullOrEmpty(searchQuery))
                {
                    searchQuery = "";
                    globalSearchResults.Clear();
                    globalSearchCts?.Cancel();
                    _ = ApplyActiveFolderAsync(openFirstChat: true);
                    e.Handled = true;
                }
                break;

            case GamePadButton.X:
                ShowSettings();
                e.Handled = true;
                break;

            case GamePadButton.Y:
                if (focusOnMessages)
                {
                    if (isMultiSelectMode)
                        OpenMultiSelectActionsModal();
                    else
                        OpenMessageActionMenu();
                }
                else
                    OpenChatActionMenu();
                e.Handled = true;
                break;
        }
    }

    void HandleMenuInput(GamePadButtonEventArgs e, List<MenuRowEntry> entries, ref int selectedIndex, Action refreshUi, Action? onBack)
    {
        switch (e.Button)
        {
            case GamePadButton.DPadUp:
            case GamePadButton.DPadDown:
                NavigateDirection(e.Button);
                e.Handled = true;
                break;

            case GamePadButton.A:
                if (selectedIndex < 0 || selectedIndex >= entries.Count)
                    break;
                MenuRowEntry entry = entries[selectedIndex];
                if ((entry.IsAction || entry.IsReadOnlyInfo) && entry.Callback is not null)
                {
                    _ = entry.Callback();
                }
                else
                {
                    _ = PromptTextAsync(
                        entry.Label,
                        string.IsNullOrWhiteSpace(entry.Placeholder) ? entry.Label : entry.Placeholder,
                        entry.ValueGetter(),
                        newValue =>
                        {
                            entry.ValueSetter(newValue);
                            refreshUi();
                        });
                }
                e.Handled = true;
                break;

            case GamePadButton.B:
                if (onBack is not null)
                {
                    onBack();
                    e.Handled = true;
                }
                break;
        }
    }

    static IBrush ParseBrush(string hex, string fallback)
    {
        string key = string.IsNullOrWhiteSpace(hex) ? fallback : hex;
        if (ParsedBrushCache.TryGetValue(key, out IBrush? cached))
            return cached;

        IBrush brush = Color.TryParse(hex, out Color color)
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Color.Parse(fallback));
        ParsedBrushCache[key] = brush;
        return brush;
    }
}
