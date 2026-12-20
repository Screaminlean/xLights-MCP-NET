namespace XLightsMcp.Sequencer;

/// <summary>Settings for one section type: which layers it uses and any effect overrides.</summary>
internal sealed record SectionTypeConfig(
    bool UseMotion, bool UseAccents, string? BedOverride, IReadOnlyDictionary<string, string[]>? MotionOverride);

/// <summary>
/// Upstream's sequencing tables (<c>sequencer/engine.py</c>), generated from it word for word:
/// effect settings taken from human-made sequences, and which effects each model category plays on each layer.
/// </summary>
internal static class SequencerTables
{
    /// <summary>Named effect variants. Upstream only ever uses the first variant of each.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>[]> EffectVariants =
        new Dictionary<string, IReadOnlyDictionary<string, string>[]>
    {
        ["Shockwave_hit"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Shockwave_Blend_Edges"] = "1", ["E_CHECKBOX_Shockwave_Scale"] = "0", ["E_SLIDER_Shockwave_Accel"] = "3", ["E_SLIDER_Shockwave_CenterX"] = "50", ["E_SLIDER_Shockwave_CenterY"] = "50", ["E_SLIDER_Shockwave_End_Radius"] = "100", ["E_SLIDER_Shockwave_End_Width"] = "5", ["E_SLIDER_Shockwave_Start_Radius"] = "1", ["E_SLIDER_Shockwave_Start_Width"] = "25" },
            new Dictionary<string, string> { ["E_CHECKBOX_Shockwave_Blend_Edges"] = "1", ["E_CHECKBOX_Shockwave_Scale"] = "0", ["E_SLIDER_Shockwave_Accel"] = "0", ["E_SLIDER_Shockwave_CenterX"] = "50", ["E_SLIDER_Shockwave_CenterY"] = "50", ["E_SLIDER_Shockwave_End_Radius"] = "0", ["E_SLIDER_Shockwave_End_Width"] = "25", ["E_SLIDER_Shockwave_Start_Radius"] = "100", ["E_SLIDER_Shockwave_Start_Width"] = "5" },
            new Dictionary<string, string> { ["E_CHECKBOX_Shockwave_Blend_Edges"] = "1", ["E_CHECKBOX_Shockwave_Scale"] = "0", ["E_SLIDER_Shockwave_Accel"] = "0", ["E_SLIDER_Shockwave_CenterX"] = "50", ["E_SLIDER_Shockwave_CenterY"] = "50", ["E_SLIDER_Shockwave_End_Radius"] = "245", ["E_SLIDER_Shockwave_End_Width"] = "50", ["E_SLIDER_Shockwave_Start_Radius"] = "1", ["E_SLIDER_Shockwave_Start_Width"] = "10" },
        ],
        ["Chase_left"] =
        [
            new Dictionary<string, string> { ["B_CHOICE_BufferStyle"] = "Per Model Single Line", ["E_CHECKBOX_Chase_Group_All"] = "0", ["E_CHOICE_Chase_Type1"] = "Left-Right", ["E_CHOICE_Fade_Type"] = "None", ["E_CHOICE_SingleStrand_Colors"] = "Palette", ["E_NOTEBOOK_SSEFFECT_TYPE"] = "Chase", ["E_SLIDER_Color_Mix1"] = "36", ["E_SLIDER_Number_Chases"] = "1", ["E_SLIDER_Chase_Rotations"] = "1" },
        ],
        ["Chase_right"] =
        [
            new Dictionary<string, string> { ["B_CHOICE_BufferStyle"] = "Per Model Single Line", ["E_CHECKBOX_Chase_Group_All"] = "0", ["E_CHOICE_Chase_Type1"] = "Right-Left", ["E_CHOICE_Fade_Type"] = "None", ["E_CHOICE_SingleStrand_Colors"] = "Palette", ["E_NOTEBOOK_SSEFFECT_TYPE"] = "Chase", ["E_SLIDER_Color_Mix1"] = "36", ["E_SLIDER_Number_Chases"] = "1", ["E_SLIDER_Chase_Rotations"] = "1" },
        ],
        ["Chase_from_middle"] =
        [
            new Dictionary<string, string> { ["B_CHOICE_BufferStyle"] = "Per Model Single Line", ["E_CHECKBOX_Chase_Group_All"] = "0", ["E_CHOICE_Chase_Type1"] = "From Middle", ["E_CHOICE_Fade_Type"] = "None", ["E_CHOICE_SingleStrand_Colors"] = "Palette", ["E_NOTEBOOK_SSEFFECT_TYPE"] = "Chase", ["E_SLIDER_Color_Mix1"] = "36", ["E_SLIDER_Number_Chases"] = "1", ["E_SLIDER_Chase_Rotations"] = "1" },
        ],
        ["Chase_bounce"] =
        [
            new Dictionary<string, string> { ["B_CHOICE_BufferStyle"] = "Per Model Single Line", ["E_CHECKBOX_Chase_Group_All"] = "0", ["E_CHOICE_Chase_Type1"] = "Bounce from Left", ["E_CHOICE_Fade_Type"] = "None", ["E_CHOICE_SingleStrand_Colors"] = "Palette", ["E_NOTEBOOK_SSEFFECT_TYPE"] = "Chase", ["E_SLIDER_Color_Mix1"] = "36", ["E_SLIDER_Number_Chases"] = "1", ["E_SLIDER_Chase_Rotations"] = "1" },
        ],
        ["Morph_quick"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Morph_End_Link"] = "0", ["E_CHECKBOX_Morph_Start_Link"] = "0", ["E_CHECKBOX_ShowHeadAtStart"] = "0", ["E_SLIDER_MorphAccel"] = "0", ["E_SLIDER_MorphDuration"] = "20", ["E_SLIDER_MorphEndLength"] = "1", ["E_SLIDER_MorphStartLength"] = "1", ["E_SLIDER_Morph_End_X1"] = "0", ["E_SLIDER_Morph_End_Y1"] = "0", ["E_SLIDER_Morph_Start_X1"] = "100", ["E_SLIDER_Morph_Start_Y1"] = "100" },
            new Dictionary<string, string> { ["E_CHECKBOX_Morph_End_Link"] = "0", ["E_CHECKBOX_Morph_Start_Link"] = "0", ["E_CHECKBOX_ShowHeadAtStart"] = "0", ["E_SLIDER_MorphAccel"] = "0", ["E_SLIDER_MorphDuration"] = "20", ["E_SLIDER_MorphEndLength"] = "1", ["E_SLIDER_MorphStartLength"] = "1", ["E_SLIDER_Morph_End_X1"] = "100", ["E_SLIDER_Morph_End_Y1"] = "100", ["E_SLIDER_Morph_Start_X1"] = "0", ["E_SLIDER_Morph_Start_Y1"] = "0" },
        ],
        ["Twinkle_ambient"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Twinkle_ReRandom"] = "0", ["E_CHECKBOX_Twinkle_Strobe"] = "0", ["E_CHOICE_Twinkle_Style"] = "New Render Method", ["E_SLIDER_Twinkle_Count"] = "3", ["E_SLIDER_Twinkle_Steps"] = "14", ["T_TEXTCTRL_Fadein"] = "0.5", ["T_TEXTCTRL_Fadeout"] = "1.0" },
        ],
        ["Twinkle_dense"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Twinkle_ReRandom"] = "0", ["E_CHECKBOX_Twinkle_Strobe"] = "0", ["E_CHOICE_Twinkle_Style"] = "New Render Method", ["E_SLIDER_Twinkle_Count"] = "36", ["E_SLIDER_Twinkle_Steps"] = "10", ["T_TEXTCTRL_Fadein"] = "0.2", ["T_TEXTCTRL_Fadeout"] = "0.5" },
        ],
        ["ColorWash_slow"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_ColorWash_CircularPalette"] = "1", ["E_TEXTCTRL_ColorWash_Cycles"] = "1", ["T_TEXTCTRL_Fadein"] = "1.0", ["T_TEXTCTRL_Fadeout"] = "1.0" },
        ],
        ["ColorWash_fast"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_ColorWash_CircularPalette"] = "1", ["E_TEXTCTRL_ColorWash_Cycles"] = "3" },
        ],
        ["ColorWash_cycling"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_ColorWash_CircularPalette"] = "1", ["E_TEXTCTRL_ColorWash_Cycles"] = "20.0", ["T_TEXTCTRL_Fadein"] = "2.5" },
        ],
        ["Plasma_slow"] =
        [
            new Dictionary<string, string> { ["E_CHOICE_Plasma_Color"] = "Normal", ["E_SLIDER_Plasma_Line_Density"] = "1", ["E_SLIDER_Plasma_Speed"] = "10", ["E_SLIDER_Plasma_Style"] = "10", ["T_TEXTCTRL_Fadein"] = "0.5", ["T_TEXTCTRL_Fadeout"] = "0.5" },
        ],
        ["Plasma_fast"] =
        [
            new Dictionary<string, string> { ["E_CHOICE_Plasma_Color"] = "Normal", ["E_SLIDER_Plasma_Line_Density"] = "1", ["E_SLIDER_Plasma_Speed"] = "80", ["E_SLIDER_Plasma_Style"] = "10", ["T_TEXTCTRL_Fadein"] = "0.25", ["T_TEXTCTRL_Fadeout"] = "0.25" },
        ],
        ["Spirals_slow"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Spirals_3D"] = "1", ["E_CHECKBOX_Spirals_Blend"] = "0", ["E_CHECKBOX_Spirals_Grow"] = "0", ["E_CHECKBOX_Spirals_Shrink"] = "0", ["E_SLIDER_Spirals_Count"] = "1", ["E_SLIDER_Spirals_Rotation"] = "20", ["E_SLIDER_Spirals_Thickness"] = "50", ["E_TEXTCTRL_Spirals_Movement"] = "1.0", ["T_TEXTCTRL_Fadein"] = "0.5", ["T_TEXTCTRL_Fadeout"] = "0.5" },
        ],
        ["Spirals_fast"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Spirals_3D"] = "1", ["E_CHECKBOX_Spirals_Blend"] = "0", ["E_CHECKBOX_Spirals_Grow"] = "0", ["E_CHECKBOX_Spirals_Shrink"] = "0", ["E_SLIDER_Spirals_Count"] = "5", ["E_SLIDER_Spirals_Rotation"] = "20", ["E_SLIDER_Spirals_Thickness"] = "18", ["E_TEXTCTRL_Spirals_Movement"] = "3.0" },
        ],
        ["Spirals_reverse"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Spirals_3D"] = "1", ["E_CHECKBOX_Spirals_Blend"] = "0", ["E_CHECKBOX_Spirals_Grow"] = "0", ["E_CHECKBOX_Spirals_Shrink"] = "0", ["E_SLIDER_Spirals_Count"] = "1", ["E_SLIDER_Spirals_Rotation"] = "-20", ["E_SLIDER_Spirals_Thickness"] = "50", ["E_TEXTCTRL_Spirals_Movement"] = "-1.0" },
        ],
        ["Meteors_explode"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Meteors_UseMusic"] = "0", ["E_CHOICE_Meteors_Effect"] = "Explode", ["E_CHOICE_Meteors_Type"] = "Palette", ["E_SLIDER_Meteors_Count"] = "5", ["E_SLIDER_Meteors_Length"] = "25", ["E_SLIDER_Meteors_Speed"] = "10", ["E_SLIDER_Meteors_Swirl_Intensity"] = "0" },
        ],
        ["Meteors_rain"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Meteors_UseMusic"] = "0", ["E_CHOICE_Meteors_Effect"] = "Down", ["E_CHOICE_Meteors_Type"] = "Palette", ["E_SLIDER_Meteors_Count"] = "10", ["E_SLIDER_Meteors_Length"] = "25", ["E_SLIDER_Meteors_Speed"] = "15", ["E_SLIDER_Meteors_Swirl_Intensity"] = "0" },
        ],
        ["Pinwheel_sweep"] =
        [
            new Dictionary<string, string> { ["E_CHECKBOX_Pinwheel_Rotation"] = "1", ["E_CHOICE_Pinwheel_3D"] = "Sweep", ["E_CHOICE_Pinwheel_Style"] = "New Render Method", ["E_SLIDER_Pinwheel_ArmSize"] = "150", ["E_SLIDER_Pinwheel_Arms"] = "10", ["E_SLIDER_Pinwheel_Speed"] = "5", ["E_SLIDER_Pinwheel_Twist"] = "60" },
        ],
        ["Butterfly_gentle"] =
        [
            new Dictionary<string, string> { ["E_CHOICE_Butterfly_Colors"] = "Palette", ["E_CHOICE_Butterfly_Direction"] = "Normal", ["E_SLIDER_Butterfly_Chunks"] = "1", ["E_SLIDER_Butterfly_Skip"] = "2", ["E_SLIDER_Butterfly_Speed"] = "10", ["E_SLIDER_Butterfly_Style"] = "1", ["T_TEXTCTRL_Fadein"] = "0.25", ["T_TEXTCTRL_Fadeout"] = "0.25" },
        ],
        ["Warp_mirror"] =
        [
            new Dictionary<string, string> { ["E_CHOICE_Warp_Treatment_APPLYLAST"] = "constant", ["E_CHOICE_Warp_Type"] = "mirror", ["E_SLIDER_Warp_X"] = "50", ["E_SLIDER_Warp_Y"] = "50" },
        ],
        ["Warp_wavy"] =
        [
            new Dictionary<string, string> { ["E_CHOICE_Warp_Treatment_APPLYLAST"] = "constant", ["E_CHOICE_Warp_Type"] = "wavy", ["E_SLIDER_Warp_Speed"] = "40" },
        ],
        ["Marquee_default"] =
        [
            new Dictionary<string, string> { ["E_SLIDER_Marquee_Band_Size"] = "3", ["E_SLIDER_Marquee_Skip_Size"] = "3", ["E_SLIDER_Marquee_Speed"] = "3", ["E_SLIDER_Marquee_Stagger"] = "0" },
        ],
        ["On_solid"] =
        [
            new Dictionary<string, string> {  },
        ],
    };

    /// <summary>Layer 0, the background bed, per model category.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> BedEffects = new Dictionary<string, string[]>
    {
        ["arch"] = ["ColorWash_slow", "Twinkle_ambient"],
        ["tree"] = ["Spirals_slow", "Plasma_slow", "ColorWash_cycling"],
        ["single_line"] = ["ColorWash_slow", "Twinkle_ambient"],
        ["poly_line"] = ["ColorWash_slow", "Twinkle_ambient"],
        ["window"] = ["ColorWash_slow", "On_solid"],
        ["custom"] = ["Twinkle_ambient", "ColorWash_slow", "Butterfly_gentle"],
        ["other"] = ["ColorWash_slow", "Twinkle_ambient"],
    };

    /// <summary>Layer 1, motion synced to bars, per model category.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> MotionEffects = new Dictionary<string, string[]>
    {
        ["arch"] = ["Chase_from_middle", "Chase_left", "Chase_right", "Chase_bounce"],
        ["tree"] = ["Spirals_fast", "Spirals_reverse", "Pinwheel_sweep", "Meteors_rain"],
        ["single_line"] = ["Chase_left", "Chase_right", "Chase_bounce"],
        ["poly_line"] = ["Chase_left", "Chase_right", "Chase_from_middle"],
        ["window"] = ["Marquee_default"],
        ["custom"] = ["Plasma_fast", "Warp_mirror", "Warp_wavy"],
        ["other"] = ["Chase_from_middle", "ColorWash_fast"],
    };

    /// <summary>Layer 2, accents on select beats, per model category (upstream defines these but doesn't use them).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> AccentEffects = new Dictionary<string, string[]>
    {
        ["arch"] = ["Morph_quick", "Shockwave_hit"],
        ["tree"] = ["Shockwave_hit", "Meteors_explode"],
        ["single_line"] = ["Morph_quick"],
        ["poly_line"] = ["Morph_quick"],
        ["window"] = ["Shockwave_hit"],
        ["custom"] = ["Shockwave_hit", "Morph_quick"],
        ["other"] = ["Shockwave_hit"],
    };

    /// <summary>Motion effects to prefer when a stem dominates the section, per model category.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> StemMotionOverrides =
        new Dictionary<string, IReadOnlyDictionary<string, string[]>>
    {
        ["drums"] = new Dictionary<string, string[]>
        {
            ["arch"] = ["Chase_left", "Chase_right", "Chase_bounce"],
            ["tree"] = ["Meteors_rain", "Meteors_explode"],
            ["single_line"] = ["Chase_left", "Chase_right", "Chase_bounce"],
            ["poly_line"] = ["Chase_left", "Chase_right"],
            ["window"] = ["Marquee_default"],
            ["custom"] = ["Plasma_fast", "Warp_wavy"],
            ["other"] = ["Chase_from_middle", "ColorWash_fast"],
        },
        ["bass"] = new Dictionary<string, string[]>
        {
            ["arch"] = ["ColorWash_fast", "Chase_from_middle"],
            ["tree"] = ["Spirals_slow", "Pinwheel_sweep"],
            ["single_line"] = ["ColorWash_fast", "Chase_from_middle"],
            ["poly_line"] = ["ColorWash_fast"],
            ["window"] = ["ColorWash_fast"],
            ["custom"] = ["Plasma_slow", "Warp_mirror"],
            ["other"] = ["ColorWash_fast"],
        },
        ["vocals"] = new Dictionary<string, string[]>
        {
            ["arch"] = ["ColorWash_slow", "Twinkle_ambient"],
            ["tree"] = ["Spirals_slow", "Plasma_slow"],
            ["single_line"] = ["ColorWash_slow"],
            ["poly_line"] = ["ColorWash_slow"],
            ["window"] = ["ColorWash_slow"],
            ["custom"] = ["Butterfly_gentle", "Twinkle_ambient"],
            ["other"] = ["ColorWash_slow"],
        },
        ["other"] = new Dictionary<string, string[]>
        {
            ["arch"] = ["Chase_left", "Chase_right", "Chase_from_middle"],
            ["tree"] = ["Spirals_fast", "Spirals_reverse", "Pinwheel_sweep"],
            ["single_line"] = ["Chase_left", "Chase_right"],
            ["poly_line"] = ["Chase_left", "Chase_right"],
            ["window"] = ["Marquee_default"],
            ["custom"] = ["Plasma_fast", "Warp_wavy", "Warp_mirror"],
            ["other"] = ["Chase_from_middle"],
        },
    };

    /// <summary>Accent effects to prefer when a stem dominates the section; none while vocals dominate.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> StemAccentOverrides = new Dictionary<string, string[]>
    {
        ["drums"] = ["Shockwave_hit", "Morph_quick"],
        ["bass"] = ["Morph_quick"],
        ["vocals"] = [],
        ["other"] = ["Shockwave_hit"],
    };

    public static readonly IReadOnlyDictionary<string, SectionTypeConfig> SectionTypes = new Dictionary<string, SectionTypeConfig>
    {
        ["intro"] = new(false, false, "ColorWash_slow", null),
        ["outro"] = new(false, false, "Twinkle_ambient", null),
        ["verse"] = new(true, false, null, null),
        ["chorus"] = new(true, true, null, null),
        ["bridge"] = new(true, true, null, new Dictionary<string, string[]> { ["tree"] = ["Pinwheel_sweep", "Spirals_reverse"], ["custom"] = ["Warp_mirror", "Warp_wavy"], ["arch"] = ["Chase_bounce"], ["single_line"] = ["Chase_bounce"], ["poly_line"] = ["Chase_bounce"] }),
        ["transition"] = new(false, false, "ColorWash_slow", null),
        ["unknown"] = new(true, false, null, null),
        ["instrumental"] = new(true, true, null, null),
    };

    /// <summary>Variant key to xLights effect name; other keys use the text before the first underscore.</summary>
    public static readonly IReadOnlyDictionary<string, string> EffectNames = new Dictionary<string, string>
    {
        ["Shockwave_hit"] = "Shockwave",
        ["Chase_left"] = "SingleStrand",
        ["Chase_right"] = "SingleStrand",
        ["Chase_from_middle"] = "SingleStrand",
        ["Chase_bounce"] = "SingleStrand",
        ["Morph_quick"] = "Morph",
        ["Twinkle_ambient"] = "Twinkle",
        ["Twinkle_dense"] = "Twinkle",
        ["ColorWash_slow"] = "Color Wash",
        ["ColorWash_fast"] = "Color Wash",
        ["ColorWash_cycling"] = "Color Wash",
        ["Plasma_slow"] = "Plasma",
        ["Plasma_fast"] = "Plasma",
        ["Spirals_slow"] = "Spirals",
        ["Spirals_fast"] = "Spirals",
        ["Spirals_reverse"] = "Spirals",
        ["Meteors_explode"] = "Meteors",
        ["Meteors_rain"] = "Meteors",
        ["Pinwheel_sweep"] = "Pinwheel",
        ["Butterfly_gentle"] = "Butterfly",
        ["Warp_mirror"] = "Warp",
        ["Warp_wavy"] = "Warp",
        ["Marquee_default"] = "Marquee",
        ["On_solid"] = "On",
    };

    public const double HighEnergyThreshold = 0.65;
    public const double LowEnergyThreshold = 0.35;
}
