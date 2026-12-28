using System;
using System.Collections.Generic;
using Adk360.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace X360Gram;

sealed class ChatTileControl : Border
{
    static readonly IBrush MutedBadgeBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x5A));
    public static readonly StreamGeometry SingleCheckGeometry = StreamGeometry.Parse("M 1 4.8 L 4.0 7.8 L 10.5 1.2");
    public static readonly StreamGeometry DoubleCheckGeometry = StreamGeometry.Parse("M 0.8 4.8 L 3.8 7.8 L 10.2 1.2 M 5.2 4.8 L 8.2 7.8 L 14.6 1.2");
    public static readonly StreamGeometry PinIconGeometry = StreamGeometry.Parse("M 7.5 1 L 11 4.5 L 9.8 5.7 L 8.8 5.2 L 6.8 7.2 L 7.4 9.5 L 6.4 10.5 L 4.3 8.4 L 1.8 11 L 1 10.2 L 3.6 7.7 L 1.5 5.6 L 2.5 4.6 L 4.8 5.2 L 6.8 3.2 L 6.3 2.2 Z");
    public static readonly StreamGeometry MutedIconGeometry = StreamGeometry.Parse("M 2 5 L 4.5 5 L 7.5 2 L 7.5 10 L 4.5 7 L 2 7 Z M 1 1 L 11 11");
    public static readonly StreamGeometry ChannelIconGeometry = StreamGeometry.Parse("M 1 5 L 4 5 L 9 2 L 9 10 L 4 7 L 1 7 Z M 11 4 C 12 5 12 7 11 8");
    public static readonly StreamGeometry GroupIconGeometry = StreamGeometry.Parse("M 4.5 5.5 A 2 2 0 1 0 4.5 1.5 A 2 2 0 1 0 4.5 5.5 M 1 10.5 C 1 8.2 2.6 7 4.5 7 C 6.4 7 8 8.2 8 10.5 M 9.2 5.3 A 1.6 1.6 0 1 0 9.2 2.1 M 9.5 7.4 C 11 7.6 12 8.7 12 10.5");

    public long BoundChatId { get; set; }
    public bool IsSelected { get; set; }
    public bool IsFocusedState { get; set; }
    public bool IsMuted { get; set; }
    public bool LastMessageIsRead { get; set; }
    public int AppliedThemeVersion { get; set; } = -1;
    public Border AccentBar { get; }
    public Border AvatarBorder { get; }
    public TextBlock InitialsBlock { get; }
    public Avalonia.Controls.Shapes.Path ChatTypeIcon { get; }
    public TextBlock TitleBlock { get; }
    public TextBlock TimeBlock { get; }
    public Avalonia.Controls.Shapes.Path ReadCheckIcon { get; }
    public Avalonia.Controls.Shapes.Path MutedIcon { get; }
    public TextBlock LastMessageBlock { get; }
    public Border PinBadge { get; }
    public Avalonia.Controls.Shapes.Path PinIcon { get; }
    public Border UnreadBadge { get; }
    public TextBlock UnreadText { get; }

    public ChatTileControl()
    {
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        Padding = new Thickness(4, 7, 10, 7);

        AccentBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(2),
            Background = AppTheme.Current.Accent,
            Margin = new Thickness(0, 8, 8, 8),
            IsVisible = false,
        };

        InitialsBlock = new TextBlock
        {
            FontSize = AppTheme.Fs(17),
            FontWeight = FontWeight.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        AvatarBorder = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(23),
            VerticalAlignment = VerticalAlignment.Center,
            Child = InitialsBlock,
        };

        TimeBlock = new TextBlock
        {
            FontSize = AppTheme.Fs(12),
            Foreground = AppTheme.Current.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        ReadCheckIcon = new Avalonia.Controls.Shapes.Path
        {
            Width = 15,
            Height = 10,
            Data = SingleCheckGeometry,
            Stroke = AppTheme.Current.TextMuted,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 1, 0, 0),
            IsVisible = false,
        };

        MutedIcon = new Avalonia.Controls.Shapes.Path
        {
            Width = 12,
            Height = 12,
            Data = MutedIconGeometry,
            Stroke = AppTheme.Current.TextMuted,
            StrokeThickness = 1.3,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 1, 0, 0),
            IsVisible = false,
        };

        ChatTypeIcon = new Avalonia.Controls.Shapes.Path
        {
            Width = 13,
            Height = 12,
            Data = GroupIconGeometry,
            Stroke = AppTheme.Current.TextMuted,
            StrokeThickness = 1.3,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 5, 0),
            IsVisible = false,
        };

        TitleBlock = new TextBlock
        {
            FontSize = AppTheme.Fs(17),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var titleMarquee = Marquee.On(this, TitleBlock);

        var topLine = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(TimeBlock, Dock.Right);
        DockPanel.SetDock(MutedIcon, Dock.Right);
        DockPanel.SetDock(ReadCheckIcon, Dock.Right);
        DockPanel.SetDock(ChatTypeIcon, Dock.Left);
        topLine.Children.Add(TimeBlock);
        topLine.Children.Add(MutedIcon);
        topLine.Children.Add(ReadCheckIcon);
        topLine.Children.Add(ChatTypeIcon);
        topLine.Children.Add(titleMarquee);

        UnreadText = new TextBlock
        {
            FontSize = AppTheme.Fs(11),
            FontWeight = FontWeight.Bold,
            Foreground = Brushes.White,
        };

        UnreadBadge = new Border
        {
            Background = AppTheme.Current.BadgeBlue,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Child = UnreadText,
        };

        PinIcon = new Avalonia.Controls.Shapes.Path
        {
            Width = 11,
            Height = 11,
            Data = PinIconGeometry,
            Fill = AppTheme.Current.Accent,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        PinBadge = new Border
        {
            Background = AppTheme.Current.ReplyBg,
            BorderBrush = AppTheme.Current.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(5, 3),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Child = PinIcon,
        };

        LastMessageBlock = new TextBlock
        {
            FontSize = AppTheme.Fs(14),
            Foreground = AppTheme.Current.TextMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var bottomLine = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(UnreadBadge, Dock.Right);
        DockPanel.SetDock(PinBadge, Dock.Right);
        bottomLine.Children.Add(UnreadBadge);
        bottomLine.Children.Add(PinBadge);
        bottomLine.Children.Add(LastMessageBlock);

        var textCol = new StackPanel
        {
            Spacing = 3,
            Margin = new Thickness(11, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { topLine, bottomLine },
        };

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
        };
        Grid.SetColumn(AccentBar, 0);
        Grid.SetColumn(AvatarBorder, 1);
        Grid.SetColumn(textCol, 2);
        rowGrid.Children.Add(AccentBar);
        rowGrid.Children.Add(AvatarBorder);
        rowGrid.Children.Add(textCol);

        Child = rowGrid;
    }

    public void RefreshTheme(int version)
    {
        AppliedThemeVersion = version;
        ThemePalette p = AppTheme.Current;
        AccentBar.Background = p.Accent;
        ChatTypeIcon.Stroke = p.TextMuted;
        MutedIcon.Stroke = p.TextMuted;
        PinBadge.Background = p.ReplyBg;
        PinBadge.BorderBrush = p.BorderSubtle;
        PinIcon.Fill = IsSelected && IsFocusedState ? Brushes.White : p.Accent;
        UpdateUnreadBadgeBrush();
        UpdateReadCheckBrush();
        TitleBlock.FontSize = AppTheme.Fs(17);
        LastMessageBlock.FontSize = AppTheme.Fs(14);
        TimeBlock.FontSize = AppTheme.Fs(12);
        UnreadText.FontSize = AppTheme.Fs(11);
        InitialsBlock.FontSize = AppTheme.Fs(17);
    }

    public void ApplyChatBadges(ChatItem chat, bool isPinnedInFolder)
    {
        bool showType = chat.IsChannel || chat.IsGroup;
        if (ChatTypeIcon.IsVisible != showType)
            ChatTypeIcon.IsVisible = showType;
        if (showType)
        {
            StreamGeometry expected = chat.IsChannel ? ChannelIconGeometry : GroupIconGeometry;
            if (!ReferenceEquals(ChatTypeIcon.Data, expected))
                ChatTypeIcon.Data = expected;
        }

        if (MutedIcon.IsVisible != chat.IsMuted)
            MutedIcon.IsVisible = chat.IsMuted;
        if (PinBadge.IsVisible != isPinnedInFolder)
            PinBadge.IsVisible = isPinnedInFolder;
    }

    public void UpdateUnreadBadgeBrush()
    {
        UnreadBadge.Background = IsMuted
            ? MutedBadgeBrush
            : AppTheme.Current.BadgeBlue;
    }

    public void ApplyReadIndicator(ChatItem chat)
    {
        bool show = chat.LastMessageIsOutgoing && !chat.IsChannel && chat.LastMessageId > 0;
        if (!show)
        {
            if (ReadCheckIcon.IsVisible)
                ReadCheckIcon.IsVisible = false;
            return;
        }

        bool isRead = chat.ReadOutboxMaxId > 0 && chat.LastMessageId <= chat.ReadOutboxMaxId;
        if (!ReadCheckIcon.IsVisible || LastMessageIsRead != isRead)
        {
            ReadCheckIcon.IsVisible = true;
            LastMessageIsRead = isRead;
            ReadCheckIcon.Data = isRead ? DoubleCheckGeometry : SingleCheckGeometry;
        }
        UpdateReadCheckBrush();
    }

    public void UpdateReadCheckBrush()
    {
        ReadCheckIcon.Stroke = LastMessageIsRead
            ? AppTheme.Current.Accent
            : (IsSelected && IsFocusedState ? Brushes.Gainsboro : AppTheme.Current.TextMuted);
    }
}

sealed class ChatTileTemplate : IReusableTileTemplate
{
    readonly Func<long, ImageBrush?> getAvatarBrush;
    readonly Func<string, string, IBrush> parseBrush;
    readonly Func<long, bool> isChatPinned;
    readonly List<ChatTileControl> realizedTiles = new();
    int themeVersion;

    public ChatTileTemplate(Func<long, ImageBrush?> getAvatarBrush, Func<string, string, IBrush> parseBrush, Func<long, bool> isChatPinned)
    {
        this.getAvatarBrush = getAvatarBrush;
        this.parseBrush = parseBrush;
        this.isChatPinned = isChatPinned;
    }

    public object? Kind(object item) => "chat";

    void PruneDetachedTiles()
    {
        for (int i = realizedTiles.Count - 1; i >= 0; i--)
        {
            if (realizedTiles[i].Parent is null)
                realizedTiles.RemoveAt(i);
        }
    }

    public Control Create(object item)
    {
        PruneDetachedTiles();
        var tile = new ChatTileControl();
        realizedTiles.Add(tile);
        Bind(tile, (ChatItem)item);
        return tile;
    }

    public void Reuse(Control tile, object item) =>
        Bind((ChatTileControl)tile, (ChatItem)item);

    public void SetSelected(Control tile, bool selected, bool focused)
    {
        var t = (ChatTileControl)tile;
        t.IsSelected = selected;
        t.IsFocusedState = focused;
        ThemePalette p = AppTheme.Current;

        if (selected && focused)
        {
            t.Background = p.BgSelected;
            t.AccentBar.IsVisible = true;
            t.TimeBlock.Foreground = Brushes.Gainsboro;
            t.LastMessageBlock.Foreground = Brushes.WhiteSmoke;
        }
        else if (selected)
        {
            t.Background = p.BgSelectedUnfocused;
            t.AccentBar.IsVisible = true;
            t.TimeBlock.Foreground = p.TextMuted;
            t.LastMessageBlock.Foreground = Brushes.Gainsboro;
        }
        else
        {
            t.Background = Brushes.Transparent;
            t.AccentBar.IsVisible = false;
            t.TimeBlock.Foreground = p.TextMuted;
            t.LastMessageBlock.Foreground = p.TextMuted;
        }

        t.UpdateReadCheckBrush();
        t.PinIcon.Fill = selected && focused ? Brushes.White : p.Accent;
        Marquee.Select(t, selected && focused);
    }

    public void ApplyTheme()
    {
        themeVersion++;
        for (int i = 0; i < realizedTiles.Count; i++)
        {
            ChatTileControl tile = realizedTiles[i];
            tile.RefreshTheme(themeVersion);
            SetSelected(tile, tile.IsSelected, tile.IsFocusedState);
        }
    }

    public void ApplyAvatar(long peerId, ImageBrush brush)
    {
        for (int i = 0; i < realizedTiles.Count; i++)
        {
            ChatTileControl tile = realizedTiles[i];
            if (tile.BoundChatId == peerId)
            {
                tile.AvatarBorder.Background = brush;
                tile.InitialsBlock.IsVisible = false;
            }
        }
    }

    public void UpdateChatRow(ChatItem chat)
    {
        for (int i = 0; i < realizedTiles.Count; i++)
        {
            ChatTileControl tile = realizedTiles[i];
            if (tile.BoundChatId == chat.Id)
            {
                tile.IsMuted = chat.IsMuted;
                tile.UpdateUnreadBadgeBrush();
                tile.ApplyChatBadges(chat, isChatPinned(chat.Id));
                if (tile.TimeBlock.Text != chat.Time)
                    tile.TimeBlock.Text = chat.Time;
                if (tile.LastMessageBlock.Text != chat.LastMessage)
                    tile.LastMessageBlock.Text = chat.LastMessage;
                tile.ApplyReadIndicator(chat);
                bool showUnread = chat.Unread > 0;
                if (tile.UnreadBadge.IsVisible != showUnread)
                    tile.UnreadBadge.IsVisible = showUnread;
                if (showUnread)
                {
                    string formatted = FormatUnread(chat.Unread);
                    if (tile.UnreadText.Text != formatted)
                        tile.UnreadText.Text = formatted;
                }
            }
        }
    }

    public void RefreshPinnedBadges()
    {
        for (int i = 0; i < realizedTiles.Count; i++)
        {
            ChatTileControl tile = realizedTiles[i];
            if (tile.BoundChatId == 0)
                continue;
            bool pinned = isChatPinned(tile.BoundChatId);
            if (tile.PinBadge.IsVisible != pinned)
                tile.PinBadge.IsVisible = pinned;
        }
    }

    public bool IsPeerRealized(long peerId)
    {
        for (int i = 0; i < realizedTiles.Count; i++)
        {
            if (realizedTiles[i].BoundChatId == peerId && realizedTiles[i].IsVisible && realizedTiles[i].Parent is not null)
                return true;
        }
        return false;
    }

    void Bind(ChatTileControl tile, ChatItem chat)
    {
        tile.BoundChatId = chat.Id;
        tile.IsMuted = chat.IsMuted;
        if (tile.AppliedThemeVersion != themeVersion)
            tile.RefreshTheme(themeVersion);
        else
            tile.UpdateUnreadBadgeBrush();

        if (tile.TitleBlock.Text != chat.Title)
            tile.TitleBlock.Text = chat.Title;
        if (tile.TimeBlock.Text != chat.Time)
            tile.TimeBlock.Text = chat.Time;
        if (tile.LastMessageBlock.Text != chat.LastMessage)
            tile.LastMessageBlock.Text = chat.LastMessage;
        tile.ApplyChatBadges(chat, isChatPinned(chat.Id));
        tile.ApplyReadIndicator(chat);

        if (chat.Unread > 0)
        {
            if (!tile.UnreadBadge.IsVisible)
                tile.UnreadBadge.IsVisible = true;
            string formatted = FormatUnread(chat.Unread);
            if (tile.UnreadText.Text != formatted)
                tile.UnreadText.Text = formatted;
        }
        else if (tile.UnreadBadge.IsVisible)
        {
            tile.UnreadBadge.IsVisible = false;
        }

        ImageBrush? brush = getAvatarBrush(chat.Id);
        if (brush is not null)
        {
            tile.AvatarBorder.Background = brush;
            if (tile.InitialsBlock.IsVisible)
                tile.InitialsBlock.IsVisible = false;
        }
        else
        {
            tile.AvatarBorder.Background = parseBrush(chat.AccentHex, "#2B5278");
            if (tile.InitialsBlock.Text != chat.Initials)
                tile.InitialsBlock.Text = chat.Initials;
            if (!tile.InitialsBlock.IsVisible)
                tile.InitialsBlock.IsVisible = true;
        }
    }

    static string FormatUnread(int count) => count > 999 ? "999+" : count.ToString();
}
