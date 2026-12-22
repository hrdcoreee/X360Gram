using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace X360Gram;

sealed class VerticalScrollBox : Panel
{
    static readonly IBrush ThumbBrush = new SolidColorBrush(Color.FromArgb(0x99, 0x6A, 0xB3, 0xF3));
    static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

    readonly ScrollbarOverlay scrollbar;
    Control? content;
    Control? pendingVisibleTarget;
    double pendingPadding = 8;
    double offset;
    bool stickToBottom;
    bool preserveBottomDistance;
    double savedBottomDistance;

    public double ViewportHeight { get; private set; }
    public double ContentHeight { get; private set; }
    public double MaxOffset => Math.Max(0, ContentHeight - ViewportHeight);
    public double Offset => offset;

    public VerticalScrollBox()
    {
        ClipToBounds = true;
        scrollbar = new ScrollbarOverlay(this);
        Children.Add(scrollbar);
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
            Children.Add(scrollbar);

            offset = 0;
            pendingVisibleTarget = null;
            InvalidateMeasure();
            InvalidateArrange();
            scrollbar.InvalidateVisual();
        }
    }

    public void ScrollToTop()
    {
        stickToBottom = false;
        pendingVisibleTarget = null;
        offset = 0;
        InvalidateArrange();
        scrollbar.InvalidateVisual();
    }

    public void ScrollToBottom()
    {
        stickToBottom = true;
        preserveBottomDistance = false;
        pendingVisibleTarget = null;
        offset = MaxOffset;
        InvalidateMeasure();
        InvalidateArrange();
        scrollbar.InvalidateVisual();
    }

    public void PreserveScrollAfterPrepend()
    {
        stickToBottom = false;
        pendingVisibleTarget = null;
        savedBottomDistance = Math.Max(0, ContentHeight - offset);
        preserveBottomDistance = true;
        InvalidateMeasure();
        InvalidateArrange();
        scrollbar.InvalidateVisual();
    }

    public void ScrollBy(double deltaY)
    {
        if (Math.Abs(deltaY) < 0.01)
            return;

        pendingVisibleTarget = null;
        double max = MaxOffset;
        double next = Math.Clamp(offset + deltaY, 0, max);
        stickToBottom = max > 0 && next >= max - 2;

        if (Math.Abs(next - offset) >= 0.1)
        {
            offset = next;
            InvalidateArrange();
            scrollbar.InvalidateVisual();
        }
    }

    public void EnsureChildVisible(Control target, double padding = 8)
    {
        stickToBottom = false;
        pendingVisibleTarget = target;
        pendingPadding = padding;
        InvalidateArrange();
        scrollbar.InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (content is null)
            return default;

        double width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        content.Measure(new Size(width > 0 ? width : availableSize.Width, double.PositiveInfinity));

        double desiredW = double.IsInfinity(availableSize.Width) ? content.DesiredSize.Width : availableSize.Width;
        double desiredH = double.IsInfinity(availableSize.Height) ? content.DesiredSize.Height : availableSize.Height;
        return new Size(desiredW, desiredH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ViewportHeight = finalSize.Height;
        if (content is null)
        {
            ContentHeight = 0;
            offset = 0;
            return finalSize;
        }

        ContentHeight = Math.Max(finalSize.Height, content.DesiredSize.Height);
        double max = Math.Max(0, ContentHeight - ViewportHeight);

        if (stickToBottom)
        {
            offset = max;
        }
        else if (preserveBottomDistance)
        {
            offset = Math.Clamp(ContentHeight - savedBottomDistance, 0, max);
            preserveBottomDistance = false;
        }
        else
        {
            offset = Math.Clamp(offset, 0, max);
        }

        content.Arrange(new Rect(0, -offset, finalSize.Width, ContentHeight));

        if (pendingVisibleTarget is not null && ViewportHeight > 0)
        {
            Control target = pendingVisibleTarget;
            pendingVisibleTarget = null;

            double top = target.TranslatePoint(new Point(0, 0), content)?.Y ?? target.Bounds.Top;
            double bottom = top + target.Bounds.Height;
            double newOffset = offset;

            if (top - pendingPadding < offset)
                newOffset = top - pendingPadding;
            else if (bottom + pendingPadding > offset + ViewportHeight)
                newOffset = bottom + pendingPadding - ViewportHeight;

            newOffset = Math.Clamp(newOffset, 0, max);
            if (Math.Abs(newOffset - offset) >= 0.5)
            {
                offset = newOffset;
                content.Arrange(new Rect(0, -offset, finalSize.Width, ContentHeight));
            }
        }

        scrollbar.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        scrollbar.InvalidateVisual();
        return finalSize;
    }

    sealed class ScrollbarOverlay : Control
    {
        readonly VerticalScrollBox owner;

        public ScrollbarOverlay(VerticalScrollBox owner)
        {
            this.owner = owner;
            IsHitTestVisible = false;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);

            double max = owner.MaxOffset;
            double viewportHeight = owner.ViewportHeight;
            double contentHeight = owner.ContentHeight;
            if (max <= 1 || viewportHeight <= 24 || contentHeight <= 0)
                return;

            const double barWidth = 5;
            const double margin = 3;
            double trackHeight = viewportHeight - margin * 2;
            double thumbHeight = Math.Max(28, trackHeight * (viewportHeight / contentHeight));
            double progress = owner.Offset / max;
            double thumbY = margin + (trackHeight - thumbHeight) * progress;
            double x = Bounds.Width - barWidth - margin;

            context.DrawRectangle(TrackBrush, null, new RoundedRect(new Rect(x, margin, barWidth, trackHeight), 2.5));
            context.DrawRectangle(ThumbBrush, null, new RoundedRect(new Rect(x, thumbY, barWidth, thumbHeight), 2.5));
        }
    }
}
