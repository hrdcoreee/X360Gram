using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace X360Gram;

sealed class WaveformView : Control
{
    static readonly IBrush InactiveBarBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

    readonly double[] bars;
    int lastActiveCount;

    public WaveformView(byte[]? waveform, int barCount = 26)
    {
        bars = DecodeWaveform(waveform, barCount);
        Width = barCount * 5;
        Height = 26;
    }

    public void SetProgress(double ratio)
    {
        double clamped = Math.Clamp(ratio, 0, 1);
        int activeCount = (int)Math.Round(clamped * bars.Length);
        if (activeCount == lastActiveCount)
            return;

        lastActiveCount = activeCount;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IBrush activeBrush = AppTheme.Current.Accent;
        const double barWidth = 3;
        const double step = 5;
        double maxH = Bounds.Height;

        for (int i = 0; i < bars.Length; i++)
        {
            double h = 5 + bars[i] * Math.Max(4, maxH - 7);
            double y = (maxH - h) / 2;
            IBrush brush = i < lastActiveCount ? activeBrush : InactiveBarBrush;
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(i * step, y, barWidth, h), 1.5));
        }
    }

    static double[] DecodeWaveform(byte[]? waveform, int barCount)
    {
        var result = new double[barCount];
        if (waveform is null || waveform.Length == 0)
        {
            for (int i = 0; i < barCount; i++)
                result[i] = 0.25 + 0.55 * Math.Abs(Math.Sin(i * 0.65 + 0.4));
            return result;
        }

        int totalBits = waveform.Length * 8;
        int sampleCount = totalBits / 5;
        if (sampleCount <= 0)
            return result;

        for (int i = 0; i < barCount; i++)
        {
            int sampleIdx = (int)((long)i * sampleCount / barCount);
            int bitOffset = sampleIdx * 5;
            int byteIdx = bitOffset / 8;
            int bitInByte = bitOffset % 8;

            int val = waveform[byteIdx] >> bitInByte;
            if (bitInByte > 3 && byteIdx + 1 < waveform.Length)
                val |= waveform[byteIdx + 1] << (8 - bitInByte);
            val &= 0x1F;
            result[i] = Math.Clamp(val / 31.0, 0.08, 1.0);
        }
        return result;
    }
}
