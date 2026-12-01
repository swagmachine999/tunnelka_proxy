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
        _lights.Tick += (_, _) => { _phase += .24; InvalidateVisual(); };
    }

    public void ToggleLights()
    {
        LightsOn = !LightsOn;
        if (LightsOn)
            _lights.Start();
        else
            _lights.Stop();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (LightsOn)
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

        var pine = Brush(Color.Parse("#4FCD91"), 230);
        var violet = Brush(Ui.Color(this, "AccentStrongColor"), 205);
        var ice = Brush(Color.Parse("#75DFFF"), 225);

        // Winter ornament stays inside the narrow navigation rail.
        var frost = Brush(Color.Parse("#DCEFFF"), 52);
        var frostPen = new Pen(frost, 1.35);
        for (var y = 85.0; y < h - 55; y += 3)
        {
            var x = 33 + 13 * Math.Sin(y / 65);
            var nextY = Math.Min(y + 3, h - 55);
            var nextX = 33 + 13 * Math.Sin(nextY / 65);
            context.DrawLine(frostPen, new Point(x, y), new Point(nextX, nextY));
        }
        for (var i = 0; i < 7; i++)
        {
            var y = 115 + i * (h - 195) / 6;
            var x = 33 + 13 * Math.Sin(y / 65);
            var side = i % 2 == 0 ? -1 : 1;
            for (var step = 0; step < 20; step++)
            {
                var a = step * Math.PI / 13;
                var b = (step + 1) * Math.PI / 13;
                var r = 2 + step * .7;
                context.DrawLine(frostPen,
                    new Point(x + side * r * Math.Cos(a), y - r * Math.Sin(a)),
                    new Point(x + side * (r + .7) * Math.Cos(b), y - (r + .7) * Math.Sin(b)));
            }
            Snowflake(context, new Point(side < 0 ? 14 : 54, y + 23), 8 + i % 3 * 2, frost, i % 3);
            for (var dot = 0; dot < 4; dot++)
                context.DrawEllipse(frost, null, new Point(x + side * (8 + dot * 5), y + 14 + dot * 3), 1.2, 1.2);
        }

        // A fixed seed keeps the irregular scatter still while the lights shimmer.
        const int snowflakeCount = 22;
        var snowRandom = new Random(20261202);
        var snowPositions = new List<Point>();
        var minSpacing = Math.Clamp(Math.Sqrt((w - 100) * (h - 90) / snowflakeCount) * .48, 55, 90);
        for (var i = 0; i < snowflakeCount; i++)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var point = new Point(82 + (w - 100) * snowRandom.NextDouble(),
                    55 + (h - 90) * snowRandom.NextDouble());
                if (snowPositions.Any(other =>
                    (other.X - point.X) * (other.X - point.X) +
                    (other.Y - point.Y) * (other.Y - point.Y) < minSpacing * minSpacing))
                    continue;

                snowPositions.Add(point);
                var radius = 4.5 + 4 * snowRandom.NextDouble();
                var snowColor = snowRandom.Next(5) == 0 ? ice : Brush(Color.Parse("#D8E9FF"), 65);
                Snowflake(context, point, radius, snowColor, snowRandom.Next(3));
                break;
            }
        }

        // The garland hangs over the existing window without reserving layout space.
        for (var x = 72.0; x < w; x += 5)
        {
            var y = WireY(x);
            var nextX = Math.Min(x + 5, w);
            context.DrawLine(new Pen(pine, 2.4), new Point(x, y), new Point(nextX, WireY(nextX)));
            if ((int)x % 15 < 5)
            {
                context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x - 4, y + 5));
                context.DrawLine(new Pen(pine, 1), new Point(x, y), new Point(x + 4, y + 5));
            }
        }

        var bulbs = new[] { Color.Parse("#FFD35A"), Color.Parse("#FF668B"),
            Color.Parse("#6DE8FF"), Color.Parse("#A983FF"), Color.Parse("#8CF484") };
        var bulbCount = Math.Max(2, (int)Math.Round((w - 136) / 86) + 1);
        var bulbSpacing = (w - 136) / (bulbCount - 1);
        for (var bulbIndex = 0; bulbIndex < bulbCount; bulbIndex++)
        {
            var x = 114 + bulbIndex * bulbSpacing;
            var y = WireY(x);
            var color = bulbs[bulbIndex % bulbs.Length];
            var shimmer = LightsOn ? .5 + .5 * Math.Sin(_phase + bulbIndex * 1.1) : 0;
            var brightness = LightsOn ? .72 + .28 * shimmer : .12;
            context.DrawLine(new Pen(pine, 1.3), new Point(x, y), new Point(x, y + 8));
            context.DrawEllipse(Brush(color, (byte)((45 + 55 * shimmer) * brightness)), null,
                new Point(x, y + 15), 20, 20);
            context.DrawEllipse(Brush(color, (byte)((100 + 80 * shimmer) * brightness)), null,
                new Point(x, y + 15), 12, 12);
            context.DrawEllipse(Brush(color, (byte)(255 * brightness)), null, new Point(x, y + 15), 6.8, 8);
            context.DrawEllipse(Brush(Color.Parse("#FFFFFF"), (byte)(230 * brightness)), null,
                new Point(x - 2, y + 11), 2, 2.4);
            if (shimmer > .65)
            {
                var glint = new Pen(Brush(Colors.White, (byte)(115 * shimmer)), 1);
                context.DrawLine(glint, new Point(x - 11, y + 15), new Point(x - 7, y + 15));
                context.DrawLine(glint, new Point(x + 7, y + 15), new Point(x + 11, y + 15));
            }
        }

        // A hanging pull cord ends at the clickable ornament above the main panel.
        var cordX = w - 20;
        var cordTop = WireY(cordX);
        var cordBottom = LightsOn ? 108 : 126;
        var cord = new Pen(Brush(Color.Parse("#D8C8A8"), 225), 1.8);
        context.DrawEllipse(Brush(Color.Parse("#F9D783"), 230), null,
            new Point(cordX, cordTop + 1), 3.2, 3.2);
        context.DrawLine(cord, new Point(cordX, cordTop + 4), new Point(cordX - 2, 48));
        context.DrawLine(cord, new Point(cordX - 2, 48), new Point(cordX + 1, 76));
        context.DrawLine(cord, new Point(cordX + 1, 76), new Point(cordX, cordBottom));

    }

    private static double WireY(double x) => 5 + 8 * (1 - Math.Cos((x - 72) * Math.PI * 2 / 260));

    private static void Snowflake(DrawingContext context, Point center, double radius, IBrush brush, int style)
    {
        var pen = new Pen(brush, style == 1 ? 1.6 : 1.2);
        for (var arm = 0; arm < 6; arm++)
        {
            var angle = arm * Math.PI / 3;
            var ux = Math.Cos(angle);
            var uy = Math.Sin(angle);
            context.DrawLine(pen, center, new Point(center.X + ux * radius, center.Y + uy * radius));
            var branches = style == 2 ? 2 : 1;
            for (var branch = 0; branch < branches; branch++)
            {
                var distance = radius * (.53 + branch * .25);
                var spread = radius * (style == 0 ? .28 : .23) * (1 - branch * .35);
                var bx = center.X + ux * distance;
                var by = center.Y + uy * distance;
                context.DrawLine(pen, new Point(bx, by),
                    new Point(bx - ux * spread + uy * spread, by - uy * spread - ux * spread));
                context.DrawLine(pen, new Point(bx, by),
                    new Point(bx - ux * spread - uy * spread, by - uy * spread + ux * spread));
            }
        }
    }

    private static IBrush Brush(Color color, byte alpha) =>
        new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
}
