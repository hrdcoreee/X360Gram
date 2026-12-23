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

    public long BoundChatId { get; set; }
    public bool IsSelected { get; set; }
    public bool IsFocusedState { get; set; }
    public bool IsMuted { get; set; }
    public bool LastMessageIsRead { get; set; }
    public int AppliedThemeVersion { get; set; } = -1;
    public Border AccentBar { get; }
    public Border AvatarBorder { get; }
    public TextBlock InitialsBlock { get; }
    public TextBlock TitleBlock { get; }
    public TextBlock TimeBlock { get; }
    public Avalonia.Controls.Shapes.Path ReadCheckIcon { get; }
    public TextBlock LastMessageBlock { get; }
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
        DockPanel.SetDock(ReadCheckIcon, Dock.Right);
        topLine.Children.Add(TimeBlock);
        topLine.Children.Add(ReadCheckIcon);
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

        LastMessageBlock = new TextBlock
        {
            FontSize = AppTheme.Fs(14),
            Foreground = AppTheme.Current.TextMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var bottomLine = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(UnreadBadge, Dock.Right);
        bottomLine.Children.Add(UnreadBadge);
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
        AccentBar.Background = AppTheme.Current.Accent;
        UpdateUnreadBadgeBrush();
        UpdateReadCheckBrush();
        TitleBlock.FontSize = AppTheme.Fs(17);
        LastMessageBlock.FontSize = AppTheme.Fs(14);
        TimeBlock.FontSize = AppTheme.Fs(12);
        UnreadText.FontSize = AppTheme.Fs(11);
        InitialsBlock.FontSize = AppTheme.Fs(17);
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
    readonly List<ChatTileControl> realizedTiles = new();
    int themeVersion;

    public ChatTileTemplate(Func<long, ImageBrush?> getAvatarBrush, Func<string, string, IBrush> parseBrush)
    {
        this.getAvatarBrush = getAvatarBrush;
        this.parseBrush = parseBrush;
    }

    public object? Kind(object item) => "chat";

    public Control Create(object item)
    {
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

    public bool IsPeerRealized(long peerId)
    {
        for (int i = 0; i < realizedTiles.Count; i++)
        {
            if (realizedTiles[i].BoundChatId == peerId && realizedTiles[i].IsVisible)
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
