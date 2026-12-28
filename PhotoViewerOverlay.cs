using Adk360.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace X360Gram;

sealed class PhotoViewerOverlay : Border
{
    readonly TextBlock titleBlock = new()
    {
        FontSize = 20,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock counterBlock = new()
    {
        FontSize = 16,
        Foreground = new SolidColorBrush(Color.FromRgb(0x9E, 0xB0, 0xC2)),
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock captionBlock = new()
    {
        FontSize = 17,
        Foreground = Brushes.Gainsboro,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        MaxWidth = 960,
    };

    readonly TextBlock statusBlock = new()
    {
        FontSize = 18,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Text = Loc.T("Загрузка фото...", "Loading photo..."),
    };

    readonly Image photoImage = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly ButtonLegend legend = new()
    {
        GlyphSize = 22,
        FontSize = 16,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
        Text = Loc.T("Y Сохранить   LB RB Другое фото   B Закрыть", "Y Save   LB RB Next / Prev   B Close"),
    };

    public bool IsOpen { get; private set; }

    public PhotoViewerOverlay()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xEA, 0x07, 0x0B, 0x10));
        Padding = new Thickness(32, 22);

        var header = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(titleBlock, Dock.Left);
        DockPanel.SetDock(counterBlock, Dock.Right);
        header.Children.Add(titleBlock);
        header.Children.Add(counterBlock);

        var imageArea = new Grid();
        imageArea.Children.Add(photoImage);
        imageArea.Children.Add(statusBlock);

        var footerStack = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { captionBlock, legend },
        };

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(imageArea, 1);
        Grid.SetRow(footerStack, 2);
        layout.Children.Add(header);
        layout.Children.Add(imageArea);
        layout.Children.Add(footerStack);

        Child = layout;
    }

    public void Show(string title, string caption, string counter, Bitmap? initialBitmap)
    {
        legend.Text = Loc.T("Y Сохранить   LB RB Другое фото   B Закрыть", "Y Save   LB RB Next / Prev   B Close");
        titleBlock.Text = title;
        captionBlock.Text = caption;
        captionBlock.IsVisible = !string.IsNullOrWhiteSpace(caption);
        counterBlock.Text = counter;

        if (initialBitmap is not null)
        {
            photoImage.Source = initialBitmap;
            statusBlock.IsVisible = false;
        }
        else
        {
            photoImage.Source = null;
            statusBlock.Text = Loc.T("Загрузка фото...", "Loading photo...");
            statusBlock.IsVisible = true;
        }

        IsOpen = true;
        IsVisible = true;
    }

    public void SetBitmap(Bitmap bitmap)
    {
        photoImage.Source = bitmap;
        statusBlock.IsVisible = false;
    }

    public void SetStatus(string text)
    {
        statusBlock.Text = text;
        statusBlock.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    public void Close()
    {
        IsOpen = false;
        IsVisible = false;
        photoImage.Source = null;
    }
}
