using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tunnelka.Desktop.Controls;

public sealed class NewYearDecor : Control
{
    public NewYearDecor()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 300 || h < 300)
            return;

        var pine = Brush(Ui.Color(this, "MintColor"), 190);
        var pink = Brush(Ui.Color(this, "PinkColor"), 220);
        var violet = Brush(Ui.Color(this, "AccentStrongColor"), 195);
        var gold = Brush(Color.Parse("#E8BD70"), 225);
        var ice = Brush(Color.Parse("#9BD6EA"), 175);

        // A thin garland stays above page headings and the connection controls.
        for (var x = 70.0; x < w - 20; x += 7)
        {
            var y = 7 + 4 * Math.Sin((x - 70) * Math.PI * 2 / 270);
            context.DrawLine(new Pen(pine, 1.7), new Point(x, y), new Point(x + 7, y + 1));
            if (((int)(x - 70) / 7) % 4 == 0)
            {
                context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x - 5, y + 7));
                context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x + 5, y + 7));
            }
        }

        var bulbs = new IBrush[] { gold, pink, ice, violet };
        var bulbIndex = 0;
        for (var x = 99.0; x < w - 20; x += 83, bulbIndex++)
        {
            var y = 9 + 4 * Math.Sin((x - 70) * Math.PI * 2 / 270);
            context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x, y + 8));
            context.DrawEllipse(bulbs[bulbIndex % bulbs.Length], null, new Point(x, y + 11), 3.2, 4.2);
        }

        // Decorations sit at panel edges, leaving text, buttons and server rows clear.
        Snowflake(context, new Point(79, h * .22), 6, ice);
        Snowflake(context, new Point(64, h * .49), 4, violet);
        Snowflake(context, new Point(w - 18, h * .29), 7, ice);
        Snowflake(context, new Point(w - 28, h * .68), 5, pink);
        Snowflake(context, new Point(w * .43, h - 17), 5, ice);
        Snowflake(context, new Point(w * .73, h - 21), 4, gold);

        context.DrawEllipse(gold, null, new Point(34, h - 31), 3, 3);
        context.DrawEllipse(pink, null, new Point(49, h - 47), 2, 2);
        context.DrawEllipse(ice, null, new Point(w - 14, h - 32), 2.5, 2.5);
    }

    private static void Snowflake(DrawingContext context, Point center, double radius, IBrush brush)
    {
        var pen = new Pen(brush, 1.3);
        for (var i = 0; i < 3; i++)
        {
            var angle = i * Math.PI / 3;
            var dx = Math.Cos(angle) * radius;
            var dy = Math.Sin(angle) * radius;
            context.DrawLine(pen, new Point(center.X - dx, center.Y - dy), new Point(center.X + dx, center.Y + dy));
        }
    }

    private static IBrush Brush(Color color, byte alpha) =>
        new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
}
