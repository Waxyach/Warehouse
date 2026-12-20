using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Warehouse.Helpers;

public sealed record ColorPresetItem(string Name, string Hex, SolidColorBrush Brush);

public static class CategoryColorHelper
{
    private static readonly (string Name, string Hex)[] RawPresets =
    [
        ("Синій", "#3B82F6"),
        ("Смарагдовий", "#10B981"),
        ("Бурштиновий", "#F59E0B"),
        ("Червоний", "#EF4444"),
        ("Фіолетовий", "#8B5CF6"),
        ("Бірюзовий", "#06B6D4"),
        ("Рожевий", "#EC4899"),
        ("Сіро-сталевий", "#64748B")
    ];

    public static IReadOnlyList<ColorPresetItem> CreatePresets()
    {
        var list = new List<ColorPresetItem>(RawPresets.Length);
        foreach (var (name, hex) in RawPresets)
        {
            list.Add(new ColorPresetItem(name, hex, CreateSolidBrush(hex)));
        }

        return list;
    }

    public static Color ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return Color.FromArgb(255, 59, 130, 246);
        }

        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6
            && byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }

        if (clean.Length == 8
            && byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r8)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g8)
            && byte.TryParse(clean[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b8))
        {
            return Color.FromArgb(a, r8, g8, b8);
        }

        return Color.FromArgb(255, 59, 130, 246);
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static readonly Dictionary<string, SolidColorBrush> SolidBrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SolidColorBrush> CategoryHeaderBrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SolidColorBrush> MaterialRowBrushCache = new(StringComparer.OrdinalIgnoreCase);

    public static SolidColorBrush CreateSolidBrush(string? hex)
    {
        var key = hex?.Trim() ?? string.Empty;
        if (SolidBrushCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var brush = new SolidColorBrush(ParseHex(hex));
        SolidBrushCache[key] = brush;
        return brush;
    }

    /// <summary>
    /// Пастельний фон рядка-заголовка категорії (~14% прозорості).
    /// </summary>
    public static SolidColorBrush CreateCategoryHeaderBrush(string? hex)
    {
        var key = hex?.Trim() ?? string.Empty;
        if (CategoryHeaderBrushCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var baseColor = ParseHex(hex);
        var brush = new SolidColorBrush(Color.FromArgb(36, baseColor.R, baseColor.G, baseColor.B));
        CategoryHeaderBrushCache[key] = brush;
        return brush;
    }

    /// <summary>
    /// Надлегкий відтінок вкладеного рядка товару (~5.5% прозорості).
    /// </summary>
    public static SolidColorBrush CreateMaterialRowBrush(string? hex)
    {
        var key = hex?.Trim() ?? string.Empty;
        if (MaterialRowBrushCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var baseColor = ParseHex(hex);
        var brush = new SolidColorBrush(Color.FromArgb(14, baseColor.R, baseColor.G, baseColor.B));
        MaterialRowBrushCache[key] = brush;
        return brush;
    }
}

