using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Tunnelka.Desktop.Controls;

public sealed class NewYearDecor : Control
{
    private readonly DispatcherTimer _lights = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private double _phase;
    public bool LightsOn { get; private set; } = true;

    public NewYearDecor()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        _lights.Tick += (_, _) => { _phase += .18; InvalidateVisual(); };
    }

    public void ToggleLights() { LightsOn = !LightsOn; InvalidateVisual(); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lights.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _lights.Stop();
        base.OnDetachedFromVisualTree(e);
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

        // The clickable plug in the top-left connects to this small socket.
        context.DrawLine(new Pen(violet, 1.5), new Point(52, 22), new Point(59, 22));
        context.DrawEllipse(ice, new Pen(violet, 1), new Point(68, 22), 8, 8);
        context.DrawEllipse(violet, null, new Point(65, 20), 1.1, 1.8);
        context.DrawEllipse(violet, null, new Point(71, 20), 1.1, 1.8);

        // Frosted window pattern on the navigation rail: about 80% transparent.
        var frost = Brush(Color.Parse("#D7ECF7"), 50);
        for (var i = 0; i < 9; i++)
        {
            var y = 65 + i * (h - 110) / 8;
            Snowflake(context, new Point(i % 2 == 0 ? 13 : 57, y), 8 + i % 3 * 3, frost);
            context.DrawLine(new Pen(frost, 1), new Point(i % 2 == 0 ? 0 : 68, y - 15),
                new Point(i % 2 == 0 ? 19 : 49, y + 13));
        }

        // A deeper suspended wire has room in its own 44 px strip.
        for (var x = 72.0; x < w - 15; x += 5)
        {
            var y = WireY(x);
            context.DrawLine(new Pen(pine, 1.8), new Point(x, y), new Point(x + 5, WireY(x + 5)));
            if ((int)x % 15 < 5)
            {
                context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x - 4, y + 5));
                context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x + 4, y + 5));
            }
        }

        var bulbs = new IBrush[] { gold, pink, ice, violet };
        var bulbIndex = 0;
        for (var x = 114.0; x < w - 20; x += 92, bulbIndex++)
        {
            var y = WireY(x);
            var color = ((SolidColorBrush)bulbs[bulbIndex % bulbs.Length]).Color;
            var brightness = LightsOn ? .62 + .38 * Math.Sin(_phase + bulbIndex * 1.3) : .15;
            context.DrawLine(new Pen(pine, 1.3), new Point(x, y), new Point(x, y + 8));
            context.DrawEllipse(Brush(color, (byte)(55 * brightness)), null, new Point(x, y + 15), 12, 12);
            context.DrawEllipse(Brush(color, (byte)(245 * brightness)), null, new Point(x, y + 15), 6.2, 7.2);
            context.DrawEllipse(Brush(Color.Parse("#FFFFFF"), (byte)(200 * brightness)), null,
                new Point(x - 2, y + 12), 1.5, 1.5);
        }

        // Decorations sit at panel edges, leaving text, buttons and server rows clear.
        Snowflake(context, new Point(79, h * .22), 6, ice);
        Snowflake(context, new Point(64, h * .49), 4, violet);
        Snowflake(context, new Point(w - 18, h * .29), 7, ice);
        Snowflake(context, new Point(w - 28, h * .68), 5, pink);
        Snowflake(context, new Point(w * .43, h - 17), 5, ice);
        Snowflake(context, new Point(w * .73, h - 21), 4, gold);
        for (var i = 0; i < 24; i++)
        {
            var x = i % 2 == 0 ? 75 + (i % 3) * 9 : w - 18 - (i % 3) * 8;
            var y = 80 + i * (h - 150) / 24;
            Snowflake(context, new Point(x, y), 2.8 + i % 3, i % 3 == 0 ? ice : violet);
        }

        context.DrawEllipse(gold, null, new Point(34, h - 31), 3, 3);
        context.DrawEllipse(pink, null, new Point(49, h - 47), 2, 2);
        context.DrawEllipse(ice, null, new Point(w - 14, h - 32), 2.5, 2.5);
    }

    private static double WireY(double x) => 7 + 11 * (1 - Math.Cos((x - 72) * Math.PI * 2 / 260));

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
