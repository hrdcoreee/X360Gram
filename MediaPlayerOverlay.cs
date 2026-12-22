using System;
using System.Threading.Tasks;
using Adk360.Controls;
using Adk360.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace X360Gram;

sealed class MediaPlayerOverlay : Border
{
    readonly VideoView videoView = new();
    readonly Border videoFrame = new()
    {
        Background = Brushes.Black,
        ClipToBounds = true,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock titleBlock = new()
    {
        FontSize = 20,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock stateBlock = new()
    {
        FontSize = 18,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Text = Loc.T("Загрузка...", "Loading..."),
    };
    readonly TextBlock captionBlock = new()
    {
        FontSize = 16,
        Foreground = Brushes.Gainsboro,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        MaxWidth = 900,
    };
    readonly TextBlock timeBlock = new()
    {
        FontSize = 15,
        Foreground = Brushes.Gainsboro,
        VerticalAlignment = VerticalAlignment.Center,
        Text = "0:00 / 0:00",
    };
    readonly Border progressFill = new()
    {
        Height = 4,
        CornerRadius = new CornerRadius(2),
        HorizontalAlignment = HorizontalAlignment.Left,
        Width = 0,
    };
    readonly Border progressTrack = new()
    {
        Height = 4,
        CornerRadius = new CornerRadius(2),
        Background = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
        Width = 520,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly ButtonLegend legend = new()
    {
        GlyphSize = 22,
        FontSize = 16,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
        Text = Loc.T("A Пауза   LB RB ±5 сек   B Закрыть", "A Pause   LB RB ±5s   B Close"),
    };

    readonly DispatcherTimer progressTimer;
    MediaPlayer? player;
    bool loopVideo;
    int openGeneration;

    public bool IsOpen { get; private set; }

    public MediaPlayerOverlay()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x07, 0x0B, 0x10));
        Padding = new Thickness(32, 22);

        progressFill.Background = AppTheme.Current.Accent;
        progressTrack.Child = progressFill;

        videoFrame.Child = videoView;

        var centerArea = new Grid();
        centerArea.Children.Add(videoFrame);
        centerArea.Children.Add(stateBlock);

        var progressRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { progressTrack, timeBlock },
        };

        var footerStack = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { captionBlock, progressRow, legend },
        };

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
        };
        Grid.SetRow(titleBlock, 0);
        Grid.SetRow(centerArea, 1);
        Grid.SetRow(footerStack, 2);
        layout.Children.Add(titleBlock);
        layout.Children.Add(centerArea);
        layout.Children.Add(footerStack);

        Child = layout;

        progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        progressTimer.Tick += (_, _) => UpdateProgress();
    }

    public void ShowLoading(string title, string caption, bool isRoundVideo)
    {
        DisposePlayer();
        openGeneration++;

        progressFill.Background = AppTheme.Current.Accent;
        titleBlock.Text = title;
        captionBlock.Text = caption;
        captionBlock.IsVisible = !string.IsNullOrWhiteSpace(caption);
        legend.Text = Loc.T("A Пауза   LB RB ±5 сек   B Закрыть", "A Pause   LB RB ±5s   B Close");
        stateBlock.Text = Loc.T("Загрузка медиа...", "Loading media...");
        stateBlock.IsVisible = true;
        progressFill.Width = 0;
        timeBlock.Text = "0:00 / 0:00";

        if (isRoundVideo)
        {
            videoFrame.Width = 380;
            videoFrame.Height = 380;
            videoFrame.CornerRadius = new CornerRadius(190);
            videoFrame.BorderThickness = new Thickness(3);
            videoFrame.BorderBrush = AppTheme.Current.Accent;
            videoView.Width = 380;
            videoView.Height = 380;
        }
        else
        {
            videoFrame.Width = 960;
            videoFrame.Height = 510;
            videoFrame.CornerRadius = new CornerRadius(10);
            videoFrame.BorderThickness = new Thickness(0);
            videoFrame.BorderBrush = Brushes.Transparent;
            videoView.Width = 960;
            videoView.Height = 510;
        }

        IsOpen = true;
        IsVisible = true;
    }

    public async Task StartFileAsync(string filePath, bool loop)
    {
        int gen = openGeneration;
        loopVideo = loop;

        try
        {
            MediaPlayer opened = await MediaPlayer.OpenAsync(filePath);
            if (!IsOpen || gen != openGeneration)
            {
                opened.Dispose();
                return;
            }

            player = opened;
            player.Ended += OnPlayerEnded;
            player.Failed += OnPlayerFailed;
            videoView.Player = player;
            stateBlock.IsVisible = false;
            player.Play();
            progressTimer.Start();
            UpdateProgress();
        }
        catch (Exception ex)
        {
            if (IsOpen && gen == openGeneration)
            {
                stateBlock.Text = Loc.T($"Не удалось воспроизвести: {ex.Message}", $"Playback failed: {ex.Message}");
                stateBlock.IsVisible = true;
            }
        }
    }

    public void ShowError(string message)
    {
        if (!IsOpen)
            return;
        stateBlock.Text = message;
        stateBlock.IsVisible = true;
    }

    public void TogglePlayPause()
    {
        if (player is null)
            return;

        if (player.State == MediaState.Playing)
        {
            player.Pause();
            stateBlock.Text = Loc.T("Пауза", "Paused");
            stateBlock.IsVisible = true;
        }
        else
        {
            if (player.State == MediaState.Ended)
                player.Seek(TimeSpan.Zero);
            player.Play();
            stateBlock.IsVisible = false;
        }
    }

    public void SeekBy(double seconds)
    {
        if (player is null)
            return;

        TimeSpan target = player.Position + TimeSpan.FromSeconds(seconds);
        if (target < TimeSpan.Zero)
            target = TimeSpan.Zero;
        if (player.Duration is TimeSpan dur && target > dur)
            target = dur;

        player.Seek(target);
        UpdateProgress();
    }

    public void Close()
    {
        openGeneration++;
        IsOpen = false;
        IsVisible = false;
        DisposePlayer();
    }

    void OnPlayerEnded()
    {
        if (player is null)
            return;

        if (loopVideo)
        {
            player.Seek(TimeSpan.Zero);
            player.Play();
        }
        else
        {
            stateBlock.Text = Loc.T("Завершено (A — повтор)", "Finished (A — replay)");
            stateBlock.IsVisible = true;
        }
    }

    void OnPlayerFailed()
    {
        stateBlock.Text = Loc.T("Ошибка воспроизведения", "Playback error");
        stateBlock.IsVisible = true;
    }

    void UpdateProgress()
    {
        if (player is null)
            return;

        TimeSpan pos = player.Position;
        TimeSpan? dur = player.Duration;
        if (dur.HasValue && dur.Value.TotalSeconds > 0.1)
        {
            double ratio = Math.Clamp(pos.TotalSeconds / dur.Value.TotalSeconds, 0, 1);
            progressFill.Width = progressTrack.Width * ratio;
            timeBlock.Text = $"{FormatClock(pos)} / {FormatClock(dur.Value)}";
        }
        else
        {
            progressFill.Width = 0;
            timeBlock.Text = FormatClock(pos);
        }
    }

    void DisposePlayer()
    {
        progressTimer.Stop();
        if (player is not null)
        {
            player.Ended -= OnPlayerEnded;
            player.Failed -= OnPlayerFailed;
            videoView.Player = null;
            player.Dispose();
            player = null;
        }
    }

    static string FormatClock(TimeSpan t)
    {
        int total = Math.Max(0, (int)t.TotalSeconds);
        return $"{total / 60}:{total % 60:00}";
    }
}
