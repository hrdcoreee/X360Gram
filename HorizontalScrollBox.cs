using System;
using Avalonia;
using Avalonia.Controls;

namespace X360Gram;

sealed class HorizontalScrollBox : Panel
{
    Control? content;
    Control? pendingVisibleTarget;
    double pendingPadding = 28;
    double offset;

    public double ViewportWidth { get; private set; }
    public double ContentWidth { get; private set; }
    public double MaxOffset => Math.Max(0, ContentWidth - ViewportWidth);

    public HorizontalScrollBox()
    {
        ClipToBounds = true;
    }

    public Control? Content
    {
        get => content;
        set
        {
            if (ReferenceEquals(content, value))
                return;

            Children.Clear();
            content = value;
            if (content is not null)
                Children.Add(content);

            offset = 0;
            pendingVisibleTarget = null;
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    public void EnsureChildVisible(Control target, double padding = 28)
    {
        pendingVisibleTarget = target;
        pendingPadding = padding;
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (content is null)
            return default;

        double height = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        content.Measure(new Size(double.PositiveInfinity, height > 0 ? height : availableSize.Height));

        double desiredW = double.IsInfinity(availableSize.Width) ? content.DesiredSize.Width : availableSize.Width;
        double desiredH = double.IsInfinity(availableSize.Height) ? content.DesiredSize.Height : availableSize.Height;
        return new Size(desiredW, desiredH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ViewportWidth = finalSize.Width;
        if (content is null)
        {
            ContentWidth = 0;
            offset = 0;
            return finalSize;
        }

        ContentWidth = Math.Max(finalSize.Width, content.DesiredSize.Width);
        double max = Math.Max(0, ContentWidth - ViewportWidth);
        offset = Math.Clamp(offset, 0, max);

        content.Arrange(new Rect(-offset, 0, ContentWidth, finalSize.Height));

        if (pendingVisibleTarget is not null && ViewportWidth > 0)
        {
            Control target = pendingVisibleTarget;
            pendingVisibleTarget = null;

            double left = target.TranslatePoint(new Point(0, 0), content)?.X ?? target.Bounds.Left;
            double right = left + target.Bounds.Width;
            double newOffset = offset;

            if (left - pendingPadding < offset)
                newOffset = left - pendingPadding;
            else if (right + pendingPadding > offset + ViewportWidth)
                newOffset = right + pendingPadding - ViewportWidth;

            newOffset = Math.Clamp(newOffset, 0, max);
            if (Math.Abs(newOffset - offset) >= 0.5)
            {
                offset = newOffset;
                content.Arrange(new Rect(-offset, 0, ContentWidth, finalSize.Height));
            }
        }

        return finalSize;
    }
}
