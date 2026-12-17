using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Platform;

namespace SplitConnect.App.Controls;

/// <summary>
/// Kontrol vektor ringan zero-dependency untuk merender ikon SVG Hugeicons dari Assets/Icons/*.svg.
/// </summary>
public sealed class HugeIcon : Control
{
    private static readonly ConcurrentDictionary<string, IReadOnlyList<Geometry>> GeometryCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, IBrush> BrushCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static readonly StyledProperty<string> NameIconProperty =
        AvaloniaProperty.Register<HugeIcon, string>(nameof(NameIcon), "route-02");

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<HugeIcon, double>(nameof(Size), 16d);

    public static readonly StyledProperty<double> StrokeWidthProperty =
        AvaloniaProperty.Register<HugeIcon, double>(nameof(StrokeWidth), 1.6d);

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<HugeIcon, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<string?> StrokeHexProperty =
        AvaloniaProperty.Register<HugeIcon, string?>(nameof(StrokeHex));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<HugeIcon>();

    static HugeIcon()
    {
        AffectsRender<HugeIcon>(
            NameIconProperty,
            SizeProperty,
            StrokeWidthProperty,
            StrokeProperty,
            StrokeHexProperty,
            ForegroundProperty);
        AffectsMeasure<HugeIcon>(SizeProperty);
    }

    public string NameIcon
    {
        get => GetValue(NameIconProperty);
        set => SetValue(NameIconProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double StrokeWidth
    {
        get => GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public string? StrokeHex
    {
        get => GetValue(StrokeHexProperty);
        set => SetValue(StrokeHexProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IReadOnlyList<Geometry> geometries = GetGeometries(NameIcon);
        if (geometries.Count == 0)
        {
            return;
        }

        IBrush brush = ResolveBrush();
        double scale = Math.Min(Bounds.Width / 24.0, Bounds.Height / 24.0);
        if (scale <= 0)
        {
            return;
        }

        double offsetX = (Bounds.Width - 24.0 * scale) / 2.0;
        double offsetY = (Bounds.Height - 24.0 * scale) / 2.0;
        var pen = new Pen(brush, StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            foreach (Geometry geometry in geometries)
            {
                context.DrawGeometry(null, pen, geometry);
            }
        }
    }

    private IBrush ResolveBrush()
    {
        if (Stroke is not null)
        {
            return Stroke;
        }

        if (!string.IsNullOrWhiteSpace(StrokeHex))
        {
            return BrushCache.GetOrAdd(StrokeHex, static hex =>
            {
                try
                {
                    return new SolidColorBrush(Color.Parse(hex));
                }
                catch
                {
                    return new SolidColorBrush(Color.Parse("#e6edf3"));
                }
            });
        }

        if (Foreground is not null)
        {
            return Foreground;
        }

        return BrushCache.GetOrAdd("#e6edf3", static hex => new SolidColorBrush(Color.Parse(hex)));
    }

    private static IReadOnlyList<Geometry> GetGeometries(string iconName)
    {
        if (string.IsNullOrWhiteSpace(iconName))
        {
            return Array.Empty<Geometry>();
        }

        return GeometryCache.GetOrAdd(iconName.Trim(), static name =>
        {
            var list = new List<Geometry>();
            try
            {
                var uri = new Uri($"avares://SplitConnect/Assets/Icons/{name}.svg");
                if (!AssetLoader.Exists(uri))
                {
                    return list;
                }

                using Stream stream = AssetLoader.Open(uri);
                XDocument doc = XDocument.Load(stream);
                if (doc.Root is null)
                {
                    return list;
                }

                foreach (XElement el in doc.Root.Descendants())
                {
                    switch (el.Name.LocalName)
                    {
                        case "path":
                            string? d = el.Attribute("d")?.Value;
                            if (!string.IsNullOrWhiteSpace(d))
                            {
                                if (d.Replace(" ", "").Equals("M00h24v24H0z", StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }
                                list.Add(StreamGeometry.Parse(d));
                            }
                            break;

                        case "circle":
                            double cx = ParseDouble(el.Attribute("cx")?.Value);
                            double cy = ParseDouble(el.Attribute("cy")?.Value);
                            double r = ParseDouble(el.Attribute("r")?.Value);
                            if (r > 0)
                            {
                                list.Add(new EllipseGeometry(new Rect(cx - r, cy - r, r * 2, r * 2)));
                            }
                            break;

                        case "ellipse":
                            double ecx = ParseDouble(el.Attribute("cx")?.Value);
                            double ecy = ParseDouble(el.Attribute("cy")?.Value);
                            double erx = ParseDouble(el.Attribute("rx")?.Value);
                            double ery = ParseDouble(el.Attribute("ry")?.Value);
                            if (erx > 0 && ery > 0)
                            {
                                list.Add(new EllipseGeometry(new Rect(ecx - erx, ecy - ery, erx * 2, ery * 2)));
                            }
                            break;

                        case "rect":
                            double rx = ParseDouble(el.Attribute("x")?.Value);
                            double ry = ParseDouble(el.Attribute("y")?.Value);
                            double rw = ParseDouble(el.Attribute("width")?.Value);
                            double rh = ParseDouble(el.Attribute("height")?.Value);
                            double crx = ParseDouble(el.Attribute("rx")?.Value);
                            if (rw > 0 && rh > 0)
                            {
                                list.Add(new RectangleGeometry(new Rect(rx, ry, rw, rh), crx, crx));
                            }
                            break;

                        case "line":
                            double x1 = ParseDouble(el.Attribute("x1")?.Value);
                            double y1 = ParseDouble(el.Attribute("y1")?.Value);
                            double x2 = ParseDouble(el.Attribute("x2")?.Value);
                            double y2 = ParseDouble(el.Attribute("y2")?.Value);
                            list.Add(new LineGeometry(new Point(x1, y1), new Point(x2, y2)));
                            break;
                    }
                }
            }
            catch
            {
                // Abaikan jika SVG gagal diparsing
            }

            return list;
        });
    }

    private static double ParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
}
