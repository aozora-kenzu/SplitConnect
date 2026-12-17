using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace SplitConnect.App.Controls;

/// <summary>
/// Konverter string warna hex (mis. "#3fb950") menjadi SolidColorBrush dengan cache ringan.
/// </summary>
public sealed class HexToBrushConverter : IValueConverter
{
    public static readonly HexToBrushConverter Instance = new();

    private static readonly ConcurrentDictionary<string, IBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            return Cache.GetOrAdd(hex.Trim(), static h =>
            {
                try
                {
                    return new SolidColorBrush(Color.Parse(h));
                }
                catch
                {
                    return new SolidColorBrush(Color.Parse("#8b949e"));
                }
            });
        }

        return Cache.GetOrAdd("#8b949e", static h => new SolidColorBrush(Color.Parse(h)));
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
