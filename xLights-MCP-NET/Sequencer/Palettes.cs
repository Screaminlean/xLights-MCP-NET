namespace XLightsMcp.Sequencer;

/// <summary>An xLights colour palette (upstream <c>ColorPalette</c>).</summary>
/// <param name="Colors">Hex colours such as #FF0000, for palette slots 1-8.</param>
/// <param name="ActiveColors">Which slots (1-8) are switched on.</param>
internal sealed record ColorPalette(
    IReadOnlyList<string> Colors, IReadOnlyList<int> ActiveColors, int SparkleFrequency = 0, string SparkleColor = "")
{
    private static readonly string[] DefaultColors =
        ["#FFFFFF", "#FF0000", "#00FF00", "#0000FF", "#FFFF00", "#000000", "#00FFFF", "#FF00FF"];

    /// <summary>The palette in xLights' settings format, as written into a sequence's ColorPalettes.</summary>
    public string ToXLightsString()
    {
        var parts = new List<string>();
        for (int i = 0; i < 8; i++)
        {
            parts.Add($"C_BUTTON_Palette{i + 1}={(i < Colors.Count ? Colors[i] : DefaultColors[i])}");
        }

        parts.AddRange(ActiveColors.Select(index => $"C_CHECKBOX_Palette{index}=1"));
        if (SparkleFrequency > 0)
        {
            parts.Add($"C_SLIDER_SparkleFrequency={SparkleFrequency}");
        }

        if (SparkleColor.Length > 0)
        {
            parts.Add($"C_COLOURPICKERCTRL_SparklesColour={SparkleColor}");
        }

        return string.Join(",", parts);
    }
}

/// <summary>Upstream's theme palettes (<c>xlights/palettes.py</c>), generated from it word for word.</summary>
internal static class Palettes
{
    public static readonly OrderedDictionary<string, ColorPalette> Christmas = new()
    {
        ["classic"] = new(["#FF0000", "#00FF00", "#FFFFFF"], [1, 2, 3]),
        ["warm"] = new(["#FF0000", "#FEB800", "#FFD700", "#FFFFFF"], [1, 2, 3, 4]),
        ["cool"] = new(["#0000FF", "#00FFFF", "#FFFFFF", "#C0C0FF"], [1, 2, 3, 4]),
        ["candy_cane"] = new(["#FF0000", "#FFFFFF"], [1, 2]),
        ["gold_silver"] = new(["#FFD700", "#C0C0C0", "#FFFFFF"], [1, 2, 3]),
        ["icy"] = new(["#FFFFFF", "#87CEEB", "#00BFFF", "#ADD8E6"], [1, 2, 3, 4]),
        ["traditional"] = new(["#FF0000", "#00FF00", "#FFD700", "#FFFFFF"], [1, 2, 3, 4]),
    };

    public static readonly OrderedDictionary<string, ColorPalette> Halloween = new()
    {
        ["classic"] = new(["#FF6600", "#800080", "#00FF00", "#000000"], [1, 2, 3]),
        ["spooky"] = new(["#800080", "#00FF00", "#FF0000", "#000000"], [1, 2, 3]),
        ["fire"] = new(["#FF0000", "#FF6600", "#FFD700", "#FFFFFF"], [1, 2, 3]),
        ["ghostly"] = new(["#FFFFFF", "#E0E0FF", "#C0C0FF", "#8080FF"], [1, 2, 3, 4]),
    };

    public static readonly OrderedDictionary<string, ColorPalette> Generic = new()
    {
        ["rainbow"] = new(["#FF0000", "#FF8000", "#FFFF00", "#00FF00", "#0000FF", "#8000FF"], [1, 2, 3, 4, 5, 6]),
        ["white"] = new(["#FFFFFF"], [1]),
        ["warm_white"] = new(["#FFF5E6", "#FFE0B2", "#FFCC80"], [1, 2, 3]),
    };

    /// <summary>
    /// Upstream <c>get_theme_palettes</c>: Halloween's palettes when the theme mentions halloween, otherwise
    /// Christmas's, followed by the generic ones.
    /// </summary>
    public static List<ColorPalette> ForTheme(string? theme)
    {
        var themed = !string.IsNullOrEmpty(theme) && theme.ToLowerInvariant().Contains("halloween") ? Halloween : Christmas;
        var merged = new OrderedDictionary<string, ColorPalette>();
        foreach (var (name, palette) in themed.Concat(Generic))
        {
            merged[name] = palette;
        }

        return [.. merged.Values];
    }
}
