using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Net.Codecrete.QrCodeGenerator;

namespace X360Gram;

sealed class QrCodeView : Control
{
    QrCode? qr;

    public QrCodeView()
    {
        Width = 300;
        Height = 300;
    }

    public void SetUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            qr = null;
        }
        else
        {
            try
            {
                qr = QrCode.EncodeText(url, QrCode.Ecc.Low);
            }
            catch
            {
                qr = null;
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0)
            return;

        double ox = (Bounds.Width - side) / 2;
        double oy = (Bounds.Height - side) / 2;

        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(ox, oy, side, side), 12));

        if (qr is null)
            return;

        const int quietModules = 4;
        int totalModules = qr.Size + quietModules * 2;
        double cell = side / totalModules;

        for (int y = 0; y < qr.Size; y++)
        {
            for (int x = 0; x < qr.Size; x++)
            {
                if (!qr.GetModule(x, y))
                    continue;

                double px = ox + (x + quietModules) * cell;
                double py = oy + (y + quietModules) * cell;
                // Tiny overlap avoids hairline gaps from fractional scaling.
                context.FillRectangle(Brushes.Black, new Rect(px, py, cell + 0.35, cell + 0.35));
            }
        }
    }
}
