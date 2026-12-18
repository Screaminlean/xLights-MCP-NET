using System.Text.Json.Serialization;

namespace XLightsMcp.Show;

/// <summary>An xLights effect, with the model categories and musical moments it suits (upstream <c>EffectDef</c>).</summary>
public sealed record EffectDef(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("best_for")] IReadOnlyList<string> BestFor,
    [property: JsonPropertyName("musical_use")] IReadOnlyList<string> MusicalUse)
{
    /// <summary>Always empty, as in upstream's library.</summary>
    [JsonPropertyName("default_settings")]
    public IReadOnlyDictionary<string, string> DefaultSettings { get; init; } = new Dictionary<string, string>();
}

/// <summary>Upstream's effect library (<c>xlights/effects.py</c>), generated from it word for word.</summary>
internal static class EffectLibrary
{
    public static readonly IReadOnlyList<EffectDef> Effects =
    [
        new("On", "Solid color fill — static on state", ["all"], ["sustained", "background", "accent"]),
        new("Twinkle", "Random pixel twinkling/sparkle effect", ["custom", "tree", "single_line", "arch"], ["gentle", "ambient", "verse", "quiet_section"]),
        new("Shimmer", "Rapid on/off shimmer across all pixels", ["single_line", "poly_line", "custom"], ["sustained_note", "building", "transition"]),
        new("Shockwave", "Expanding circular wave from center point", ["custom", "tree", "arch"], ["beat_hit", "bass_drop", "accent", "downbeat"]),
        new("Morph", "Smooth color/position transition effect", ["single_line", "poly_line", "arch"], ["beat_hit", "quick_accent", "transition"]),
        new("SingleStrand", "Chase/runner effect along a single strand (includes chase, fireworks, etc.)", ["arch", "single_line", "poly_line"], ["rhythmic", "beat_sync", "running", "energetic"]),
        new("Chase", "Color chase running along the model", ["arch", "single_line", "poly_line"], ["rhythmic", "beat_sync", "chorus", "energetic"]),
        new("Circles", "Animated circles/bubbles pattern", ["custom", "tree"], ["playful", "moderate_energy", "verse"]),
        new("Plasma", "Flowing plasma/lava lamp effect", ["custom", "tree", "arch"], ["ambient", "sustained", "intro", "bridge"]),
        new("Pinwheel", "Rotating pinwheel/spiral pattern", ["tree", "custom"], ["sustained", "building", "chorus"]),
        new("Spirals", "Spiral pattern wrapping around a tree or cylinder", ["tree"], ["sustained", "chorus", "building"]),
        new("Meteors", "Falling/flying meteor trails", ["tree", "single_line", "custom"], ["high_energy", "climax", "chorus", "fills"]),
        new("Warp", "Pixel distortion/warp effect on layers below", ["custom", "tree"], ["transition", "dramatic", "bridge"]),
        new("Faces", "Lip-sync / singing face animation (needs phoneme data)", ["custom"], ["vocal_section", "singing_prop"]),
        new("ColorWash", "Smooth color gradient wash across the model", ["all"], ["ambient", "verse", "gentle", "background"]),
        new("Fire", "Flickering fire/flame effect", ["custom", "tree", "single_line"], ["dramatic", "building", "intense"]),
        new("Butterfly", "Symmetrical butterfly wing pattern", ["custom", "tree"], ["ambient", "gentle", "verse"]),
        new("Marquee", "Theater marquee chase around border", ["window", "poly_line", "custom"], ["rhythmic", "playful", "accent"]),
        new("Strobe", "Rapid strobe/flash effect", ["all"], ["climax", "hit", "accent", "bass_drop"]),
        new("Snowflakes", "Falling snowflake animation", ["custom", "tree"], ["gentle", "ambient", "christmas_theme"]),
        new("Curtain", "Opening/closing curtain reveal", ["custom", "tree"], ["intro", "transition", "reveal"]),
        new("Bars", "Horizontal or vertical color bars", ["custom", "tree", "arch"], ["rhythmic", "beat_sync", "energetic"]),
        new("Galaxy", "Swirling galaxy/nebula pattern", ["tree", "custom"], ["ambient", "sustained", "bridge"]),
    ];

    /// <summary>Musical feature to suitable effects.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> MusicalEffectMap = new Dictionary<string, string[]>
    {
        ["strong_beat"] = ["Shockwave", "Morph", "Strobe"],
        ["beat_sync"] = ["SingleStrand", "Chase", "Bars", "Marquee"],
        ["bass_drop"] = ["Shockwave", "Strobe", "Fire"],
        ["high_energy"] = ["Chase", "Meteors", "SingleStrand", "Bars"],
        ["low_energy"] = ["Twinkle", "Shimmer", "ColorWash", "Snowflakes"],
        ["sustained"] = ["Plasma", "Pinwheel", "Spirals", "Galaxy", "Butterfly"],
        ["vocal"] = ["Faces"],
        ["transition"] = ["Warp", "Curtain", "Morph"],
        ["intro"] = ["Curtain", "ColorWash", "Plasma"],
        ["outro"] = ["Twinkle", "ColorWash", "Shimmer"],
        ["chorus"] = ["Chase", "Shockwave", "Meteors", "Pinwheel"],
        ["verse"] = ["Twinkle", "ColorWash", "Circles", "Butterfly"],
        ["bridge"] = ["Plasma", "Warp", "Galaxy"],
    };

    /// <summary>Model category to its best effects.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> ModelEffectMap = new Dictionary<string, string[]>
    {
        ["arch"] = ["SingleStrand", "Chase", "ColorWash", "Morph", "Shimmer", "Plasma"],
        ["tree"] = ["Spirals", "Pinwheel", "Meteors", "Circles", "Shockwave", "Plasma", "Galaxy"],
        ["single_line"] = ["Chase", "Morph", "SingleStrand", "Shimmer", "ColorWash"],
        ["poly_line"] = ["Chase", "SingleStrand", "Shimmer", "Twinkle", "Morph"],
        ["window"] = ["Marquee", "ColorWash", "On", "Curtain"],
        ["custom"] = ["Shockwave", "Circles", "Plasma", "Twinkle", "Warp", "Fire", "Faces"],
        ["other"] = ["ColorWash", "Twinkle", "On", "Shimmer"],
    };

    /// <summary>Recommended effects for a model category; unknown categories get the "other" list.</summary>
    public static IReadOnlyList<string> ForModel(string modelCategory) =>
        ModelEffectMap.TryGetValue(modelCategory, out var effects) ? effects : ModelEffectMap["other"];

    /// <summary>Recommended effects for a musical feature, or none.</summary>
    public static IReadOnlyList<string> ForMusicalFeature(string feature) =>
        MusicalEffectMap.TryGetValue(feature, out var effects) ? effects : [];
}
