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

    readonly TextBlock zoomBadgeText = new()
    {
        FontSize = 13,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly Border zoomBadge = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x7C, 0x10)),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(9, 2),
        Margin = new Thickness(0, 0, 12, 0),
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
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

    readonly ScaleTransform scaleTransform = new(1, 1);
    readonly RotateTransform rotateTransform = new(0);
    readonly TranslateTransform translateTransform = new(0, 0);

    double zoom = 1.0;
    double panX;
    double panY;
    int rotationDeg;

    readonly ButtonLegend legend = new()
    {
        GlyphSize = 22,
        FontSize = 16,
        Foreground = Brushes.Gainsboro,
        HorizontalAlignment = HorizontalAlignment.Center,
        Text = Loc.T("A Зум   X Поворот   Y Сохранить   LB RB Фото   B Закрыть", "A Zoom   X Rotate   Y Save   LB RB Photo   B Close"),
    };

    public bool IsOpen { get; private set; }
    public bool IsZoomed => zoom > 1.01;

    public PhotoViewerOverlay()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xEA, 0x07, 0x0B, 0x10));
        Padding = new Thickness(32, 22);

        photoImage.RenderTransformOrigin = RelativePoint.Center;
        photoImage.RenderTransform = new TransformGroup
        {
            Children = { scaleTransform, rotateTransform, translateTransform },
        };

        zoomBadge.Child = zoomBadgeText;
        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { zoomBadge, counterBlock },
        };

        var header = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(titleBlock, Dock.Left);
        DockPanel.SetDock(rightHeader, Dock.Right);
        header.Children.Add(titleBlock);
        header.Children.Add(rightHeader);

        var imageArea = new Grid { ClipToBounds = true };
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
        legend.Text = Loc.T("A Зум   X Поворот   Y Сохранить   LB RB Фото   B Закрыть", "A Zoom   X Rotate   Y Save   LB RB Photo   B Close");
        titleBlock.Text = title;
        captionBlock.Text = caption;
        captionBlock.IsVisible = !string.IsNullOrWhiteSpace(caption);
        counterBlock.Text = counter;
        ResetTransform();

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

    public void CycleZoom()
    {
        zoom = zoom < 1.5 ? 2.0 : (zoom < 2.5 ? 3.0 : 1.0);
        if (zoom <= 1.01)
        {
            panX = 0;
            panY = 0;
        }
        ClampAndApplyTransform();
    }

    public void AdjustZoom(double delta)
    {
        zoom = System.Math.Clamp(zoom + delta, 1.0, 4.0);
        if (zoom <= 1.01)
        {
            panX = 0;
            panY = 0;
        }
        ClampAndApplyTransform();
    }

    public void Rotate90()
    {
        rotationDeg = (rotationDeg + 90) % 360;
        ClampAndApplyTransform();
    }

    public void Pan(double dx, double dy)
    {
        if (zoom <= 1.01)
            return;
        panX += dx;
        panY += dy;
        ClampAndApplyTransform();
    }

    public void ResetTransform()
    {
        zoom = 1.0;
        panX = 0;
        panY = 0;
        rotationDeg = 0;
        ClampAndApplyTransform();
    }

    void ClampAndApplyTransform()
    {
        double maxPanX = System.Math.Max(0, (zoom - 1.0) * 480.0);
        double maxPanY = System.Math.Max(0, (zoom - 1.0) * 280.0);
        panX = System.Math.Clamp(panX, -maxPanX, maxPanX);
        panY = System.Math.Clamp(panY, -maxPanY, maxPanY);

        scaleTransform.ScaleX = zoom;
        scaleTransform.ScaleY = zoom;
        rotateTransform.Angle = rotationDeg;
        translateTransform.X = panX;
        translateTransform.Y = panY;

        bool showBadge = zoom > 1.01 || rotationDeg != 0;
        zoomBadge.IsVisible = showBadge;
        if (showBadge)
        {
            string zStr = $"{zoom.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}x";
            zoomBadgeText.Text = rotationDeg != 0 ? $"{zStr} · {rotationDeg}°" : zStr;
        }
    }

    public void Close()
    {
        IsOpen = false;
        IsVisible = false;
        photoImage.Source = null;
        ResetTransform();
    }
}
