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

        // Evergreen branches and warm lights stay above page headings.
        for (var x = 70.0; x < w - 20; x += 7)
        {
            var y = 8 + 5 * Math.Sin((x - 70) * Math.PI * 2 / 270);
            context.DrawLine(new Pen(pine, 2.2), new Point(x, y), new Point(x + 7, y + 1));
            context.DrawEllipse(pine, null, new Point(x - 2, y + 4), 5, 2.2);
            context.DrawEllipse(pine, null, new Point(x + 3, y + 6), 4, 2);
        }

        var bulbs = new IBrush[] { gold, pink, ice, violet };
        var bulbIndex = 0;
        for (var x = 99.0; x < w - 20; x += 83, bulbIndex++)
        {
            var y = 9 + 5 * Math.Sin((x - 70) * Math.PI * 2 / 270);
            var bulb = bulbs[bulbIndex % bulbs.Length];
            context.DrawLine(new Pen(gold, 1), new Point(x, y), new Point(x, y + 9));
            context.DrawEllipse(Brush(Color.Parse("#FFF3D2"), 42), null, new Point(x, y + 13), 9, 9);
            context.DrawEllipse(bulb, null, new Point(x, y + 13), 4.2, 5.2);
        }

        // Decorations sit at panel edges, leaving text, buttons and server rows clear.
        Snowflake(context, new Point(79, h * .22), 6, ice);
        Snowflake(context, new Point(64, h * .49), 4, violet);
        Snowflake(context, new Point(w - 18, h * .29), 7, ice);
        Snowflake(context, new Point(w - 28, h * .68), 5, pink);
        Snowflake(context, new Point(w * .43, h - 17), 5, ice);
        Snowflake(context, new Point(w * .73, h - 21), 4, gold);
        for (var i = 0; i < 12; i++)
        {
            var x = i % 2 == 0 ? 75 + (i % 3) * 9 : w - 18 - (i % 3) * 8;
            var y = 80 + i * (h - 150) / 12;
            Snowflake(context, new Point(x, y), 2.8 + i % 3, i % 3 == 0 ? ice : violet);
        }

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
