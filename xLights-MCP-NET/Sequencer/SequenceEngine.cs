using System.Text.Json.Nodes;
using XLightsMcp.Audio;
using XLightsMcp.Audio.Lyrics;
using XLightsMcp.Audio.Structure;
using XLightsMcp.Show;
using XLightsMcp.Tools;
using static XLightsMcp.Sequencer.SequencerTables;

namespace XLightsMcp.Sequencer;

/// <summary>
/// Port of upstream's <c>sequencer/engine.py</c>: turns a song analysis and a show's models into a three-layer
/// sequence: a background bed per section, motion synced to bars, and accents on drum hits (or beats without stems).
/// </summary>
/// <remarks>
/// Effect choices are seeded from the CRC-32 of song and model names, as upstream's are, so a song always gives the
/// same sequence. When the analysis has stems, the stem with the most energy in each section steers its motion and
/// accent effects, and the drums, bass and other stems' onsets become timing tracks.
/// <para>
/// Models with a face definition sing: the song's vocals are transcribed (from the vocals stem and the full mix),
/// each becomes a timing track of words and mouth shapes, and each singing model gets a Faces effect on the track
/// assigned to it over a background bed. When nothing can be transcribed they are sequenced as custom props.
/// </para>
/// </remarks>
internal static class SequenceEngine
{
    /// <summary>Upstream <c>generate_sequence</c>, after the tool's own checks.</summary>
    /// <param name="vocalTracks">Transcribes the song's vocal tracks; called only when the show has singing models.</param>
    public static JsonObject Generate(
        string audioPath, string? showPath, string mode, string? theme, Func<SongAnalysis> analyze,
        IReadOnlyDictionary<string, string>? vocalAssignments = null, Func<IReadOnlyList<LyricTrack>>? vocalTracks = null)
    {
        if (showPath is null || !(Directory.Exists(showPath) || File.Exists(showPath)))
        {
            return Error($"Show path not found: {showPath ?? "None"}");
        }

        var show = ShowReader.LoadShowConfig(showPath);
        if (show.Models.Count == 0)
        {
            return Error("No models found in show configuration");
        }

        var analysis = analyze();
        return mode switch
        {
            "auto" => GenerateAuto(analysis, show, audioPath, theme, vocalAssignments, vocalTracks),
            "guided" => GuidedPreview(analysis, show),
            "template" => Error("Template mode not yet implemented. Use 'auto' or 'guided'."),
            _ => Error($"Invalid mode: {mode}"),
        };
    }

    /// <summary>Upstream <c>preview_sequence_plan</c>: the song's sections and the show's size, without writing anything.</summary>
    public static JsonObject Preview(string audioPath, string? showPath, Func<SongAnalysis> analyze)
    {
        if (showPath is null || !(Directory.Exists(showPath) || File.Exists(showPath)))
        {
            return Error($"Show path not found: {showPath ?? "None"}");
        }

        var analysis = analyze();
        var show = ShowReader.LoadShowConfig(showPath);
        var sections = new JsonArray();
        foreach (var s in analysis.Sections)
        {
            sections.Add(new JsonObject
            {
                ["label"] = s.Label,
                ["start"] = Seconds(s.StartTime),
                ["end"] = Seconds(s.EndTime),
                ["duration"] = Seconds(s.Duration),
                ["energy"] = PythonText.FormatFixed(s.EnergyLevel, 2),
            });
        }

        return new JsonObject
        {
            ["song"] = PythonPath.Stem(audioPath),
            ["duration"] = Seconds(analysis.DurationSeconds),
            ["tempo"] = Bpm(analysis.Beats.Tempo),
            ["beat_count"] = analysis.Beats.BeatTimes.Length,
            ["sections"] = sections,
            ["models"] = show.Models.Count,
            ["controllers"] = show.Controllers.Count,
        };
    }

    /// <summary>Upstream <c>_generate_guided_preview</c>: the analysis and the models by category, for the user to direct.</summary>
    internal static JsonObject GuidedPreview(SongAnalysis analysis, ShowConfig show)
    {
        var sections = new JsonArray();
        for (int i = 0; i < analysis.Sections.Length; i++)
        {
            var s = analysis.Sections[i];
            sections.Add(new JsonObject
            {
                ["index"] = i,
                ["label"] = s.Label,
                ["start_time"] = Seconds(s.StartTime),
                ["end_time"] = Seconds(s.EndTime),
                ["energy"] = PythonText.FormatFixed(s.EnergyLevel, 2),
            });
        }

        var byCategory = new JsonObject();
        foreach (var m in show.Models)
        {
            if (byCategory[m.ModelCategory] is not JsonArray names)
            {
                byCategory[m.ModelCategory] = names = [];
            }

            names.Add(m.Name);
        }

        return new JsonObject
        {
            ["mode"] = "guided",
            ["message"] = "Here's the song analysis. Tell me which effects you want for each section.",
            ["song_info"] = new JsonObject
            {
                ["tempo"] = Bpm(analysis.Beats.Tempo),
                ["duration"] = Seconds(analysis.DurationSeconds),
                ["beat_count"] = analysis.Beats.BeatTimes.Length,
            },
            ["sections"] = sections,
            ["models_by_category"] = byCategory,
        };
    }

    /// <summary>Upstream <c>_generate_auto</c>: places every effect, then writes the .xsq next to the show's other files.</summary>
    internal static JsonObject GenerateAuto(
        SongAnalysis analysis, ShowConfig show, string audioPath, string? theme,
        IReadOnlyDictionary<string, string>? vocalAssignments = null, Func<IReadOnlyList<LyricTrack>>? vocalTracks = null)
    {
        var stem = PythonPath.Stem(audioPath);
        var palettePool = Palettes.ForTheme(theme);
        var allEffects = new List<EffectPlacement>();
        var sections = analysis.Sections;
        var sectionBeats = sections.Select(s => analysis.Beats.BeatTimes.Where(b => s.StartTime <= b && b < s.EndTime).ToList()).ToList();
        var sectionDownbeats = sections.Select(s => analysis.Beats.DownbeatTimes.Where(b => s.StartTime <= b && b < s.EndTime).ToList()).ToList();

        var (groups, ungrouped, groupCategories) = DetectModelGroups(show);

        // Models with a face definition sing, and are left out of the groups and models sequenced below.
        var singingModels = new OrderedDictionary<string, string>();
        foreach (var m in show.Models.Where(m => m.FaceDefinitions.Count > 0))
        {
            singingModels[m.Name] = m.FaceDefinitions[0];
        }

        foreach (var name in groups.Keys.ToList())
        {
            groups[name] = [.. groups[name].Where(m => !singingModels.ContainsKey(m.Name))];
            if (groups[name].Count == 0)
            {
                groups.Remove(name);
                groupCategories.Remove(name);
            }
        }

        ungrouped = [.. ungrouped.Where(m => !singingModels.ContainsKey(m.Name))];

        var lastMotionKey = new Dictionary<string, string>();
        long beatMs = (long)(60000 / Math.Max(analysis.Beats.Tempo, 60));
        long accentMs = Math.Min(beatMs, 500);
        var stemData = analysis.StemAnalysis;

        void GenerateFor(IReadOnlyList<string> names, string category, string seed)
        {
            var random = new PythonRandom(PythonSeed.Crc32(seed + stem));
            long seedHash = PythonSeed.Crc32(seed);
            for (int sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
            {
                var section = sections[sectionIndex];
                bool high = section.EnergyLevel >= HighEnergyThreshold;
                bool low = section.EnergyLevel < LowEnergyThreshold;
                int paletteIndex = (int)((sectionIndex / 2 + seedHash) % palettePool.Count);
                var palette = palettePool[paletteIndex];
                var downbeats = sectionDownbeats[sectionIndex];
                var config = SectionTypes.GetValueOrDefault(section.Label, SectionTypes["unknown"]);
                bool useMotion = config.UseMotion && !low;
                bool useAccents = config.UseAccents && high;
                long sectionStart = (long)(section.StartTime * 1000);
                long sectionEnd = (long)(section.EndTime * 1000);
                string dominantStem = stemData.Available ? stemData.DominantStem(section.StartTime, section.EndTime) : "other";

                void Place(int layer, string key, long start, long end, ColorPalette p)
                {
                    var settings = Settings(key);
                    foreach (var name in names)
                    {
                        allEffects.Add(new EffectPlacement(name, layer, EffectName(key), start, end, settings, p));
                    }
                }

                // Layer 0: the background bed for the whole section.
                var bedChoices = BedEffects.GetValueOrDefault(category, BedEffects["other"]);
                string bedKey = config.BedOverride
                    ?? (high ? (bedChoices.Contains("Twinkle_ambient") ? "Twinkle_dense" : bedChoices[0]) : random.Choice(bedChoices));
                Place(0, bedKey, sectionStart, sectionEnd, palette);

                // Layer 1: motion, changing every 2 bars (high energy) or 4, and not repeating the last section's.
                if (useMotion)
                {
                    // A section type's override first, then the dominant stem's choices for this category.
                    var motionChoices = config.MotionOverride?.GetValueOrDefault(category) is { Length: > 0 } motionOverride
                        ? motionOverride
                        : stemData.Available && StemMotionOverrides.TryGetValue(dominantStem, out var stemMotions)
                            && stemMotions.GetValueOrDefault(category) is { Length: > 0 } stemChoices
                            ? stemChoices
                            : MotionEffects.GetValueOrDefault(category, MotionEffects["other"]);
                    var previous = lastMotionKey.GetValueOrDefault(seed);
                    var available = motionChoices.Where(k => k != previous).ToList();
                    if (available.Count == 0)
                    {
                        available = [.. motionChoices];
                    }

                    if (downbeats.Count >= 2)
                    {
                        int barsPerVariant = high ? 2 : 4;
                        int variant = 0;
                        string motionKey = available[0];
                        for (int j = 0; j < downbeats.Count - 1; j++)
                        {
                            if (j > 0 && j % barsPerVariant == 0)
                            {
                                variant++;
                            }

                            motionKey = available[variant % available.Count];
                            Place(1, motionKey, (long)(downbeats[j] * 1000), (long)(downbeats[j + 1] * 1000),
                                palettePool[(paletteIndex + j / 2) % palettePool.Count]);
                        }

                        lastMotionKey[seed] = motionKey;
                    }
                    else
                    {
                        var motionKey = random.Choice(available);
                        Place(1, motionKey, sectionStart, sectionEnd, palette);
                        lastMotionKey[seed] = motionKey;
                    }
                }

                // Layer 2: accents, none while vocals dominate. They land on every second drum hit (very high energy)
                // or every fourth; without a drums stem, on every beat or every second beat.
                if (useAccents)
                {
                    var accentChoices = StemAccentOverrides.GetValueOrDefault(dominantStem, ["Shockwave_hit"]);
                    if (accentChoices.Length == 0)
                    {
                        continue;
                    }

                    var accentKey = random.Choice(accentChoices);
                    List<double> times;
                    int interval;
                    if (stemData.Available && stemData.Stems.ContainsKey("drums"))
                    {
                        times = stemData.OnsetsInRange("drums", section.StartTime, section.EndTime);
                        interval = section.EnergyLevel > 0.85 ? 2 : 4;
                    }
                    else
                    {
                        times = sectionBeats[sectionIndex];
                        interval = section.EnergyLevel > 0.85 ? 1 : 2;
                    }

                    for (int j = 0; j * interval < times.Count; j++)
                    {
                        long t = (long)(times[j * interval] * 1000);
                        Place(2, accentKey, t, t + accentMs, palettePool[(paletteIndex + j) % palettePool.Count]);
                    }
                }
            }
        }

        foreach (var (name, members) in groups)
        {
            GenerateFor([.. members.Select(m => m.Name)], groupCategories[name], name);
        }

        foreach (var model in ungrouped)
        {
            GenerateFor([model.Name], model.ModelCategory, model.Name);
        }

        // Instrument timing tracks: a short "x" label on each onset of the drums, bass and other stems.
        var timingTracks = new List<TimingTrack>();
        if (stemData.Available)
        {
            long labelMs = Math.Min(beatMs / 2, 200);
            foreach (var (stemName, trackName) in new[] { ("drums", "Drums"), ("bass", "Bass"), ("other", "Instruments") })
            {
                if (!stemData.Stems.TryGetValue(stemName, out var onsets) || onsets.OnsetTimes.Length == 0)
                {
                    continue;
                }

                var labels = onsets.OnsetTimes.Select(t => new TimingTrackLabel("x", (long)(t * 1000), (long)(t * 1000) + labelMs)).ToList();
                timingTracks.Add(new TimingTrack(trackName, [labels]));
            }
        }

        // Singing faces: every vocal track becomes a timing track, and each singing model sings its assigned one.
        bool hasLyrics = false;
        var resolvedAssignments = new OrderedDictionary<string, string>();
        if (singingModels.Count > 0)
        {
            var tracks = (vocalTracks?.Invoke() ?? []).Where(t => t.Available && t.Phonemes.Count > 0).ToList();
            if (tracks.Count > 0)
            {
                hasLyrics = true;
                if (vocalAssignments is null)
                {
                    return VocalAssignmentNeeded(singingModels, tracks);
                }

                if (vocalAssignments.TryGetValue("all", out var allTrack))
                {
                    foreach (var name in singingModels.Keys)
                    {
                        resolvedAssignments[name] = allTrack;
                    }
                }
                else
                {
                    foreach (var (name, track) in vocalAssignments)
                    {
                        resolvedAssignments[name] = track;
                    }
                }

                var trackLookup = new Dictionary<string, LyricTrack>();
                foreach (var track in tracks)
                {
                    trackLookup[track.TrackName] = track;
                }

                foreach (var track in tracks)
                {
                    var words = track.Words.Select(w => new TimingTrackLabel(w.Word, (long)(w.StartTime * 1000), (long)(w.EndTime * 1000))).ToList();
                    var phonemes = track.Phonemes.Select(p => new TimingTrackLabel(p.Phoneme, p.StartTimeMs, p.EndTimeMs)).ToList();
                    timingTracks.Add(new TimingTrack(track.TrackName, [words, words, phonemes]));
                }

                foreach (var (modelName, faceDefinition) in singingModels)
                {
                    var assignedName = resolvedAssignments.GetValueOrDefault(modelName);
                    var assigned = !string.IsNullOrEmpty(assignedName) ? trackLookup.GetValueOrDefault(assignedName) : null;
                    if (assigned is null)
                    {
                        // No (known) assignment: the first track.
                        assigned = tracks[0];
                        assignedName = assigned.TrackName;
                    }

                    var random = new PythonRandom(PythonSeed.Crc32(modelName + stem));

                    // Layer 0: a background that lights the whole model, section by section.
                    for (int sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
                    {
                        var section = sections[sectionIndex];
                        string bedKey = section.EnergyLevel >= HighEnergyThreshold ? "Twinkle_dense"
                            : section.EnergyLevel < LowEnergyThreshold ? "ColorWash_slow"
                            : random.Choice(["Twinkle_ambient", "ColorWash_cycling", "Butterfly_gentle"]);
                        allEffects.Add(new EffectPlacement(
                            modelName, 0, EffectName(bedKey), (long)(section.StartTime * 1000), (long)(section.EndTime * 1000),
                            Settings(bedKey), palettePool[sectionIndex % palettePool.Count]));
                    }

                    // Layer 1: the Faces effect, singing the assigned track for the whole song.
                    var faces = new OrderedDictionary<string, string>
                    {
                        ["E_CHECKBOX_Faces_Outline"] = "1",
                        ["E_CHOICE_Faces_EyeBlinkDuration"] = "Normal",
                        ["E_CHOICE_Faces_EyeBlinkFrequency"] = "Normal",
                        ["E_CHOICE_Faces_Eyes"] = "Auto",
                        ["E_CHOICE_Faces_FaceDefinition"] = faceDefinition,
                        ["E_CHOICE_Faces_TimingTrack"] = assignedName!,
                        ["T_TEXTCTRL_Fadein"] = "0.5",
                        ["T_TEXTCTRL_Fadeout"] = "0.5",
                    };
                    allEffects.Add(new EffectPlacement(
                        modelName, 1, "Faces", 0, (long)(analysis.DurationSeconds * 1000), faces, palettePool[0]));
                }
            }
            else
            {
                // Lyrics unavailable: singing models are sequenced as custom props.
                foreach (var name in singingModels.Keys)
                {
                    GenerateFor([name], "custom", name);
                }
            }
        }

        var spec = new SequenceSpec(
            stem, audioPath, (long)(analysis.DurationSeconds * 1000), palettePool, allEffects, timingTracks);

        // Never overwrite: "Song.xsq", then "Song (generated 1).xsq" and so on.
        var outputPath = PythonPath.Join(show.ShowPath, $"{stem}.xsq");
        for (int counter = 1; File.Exists(outputPath) || Directory.Exists(outputPath); counter++)
        {
            outputPath = PythonPath.Join(show.ShowPath, $"{stem} (generated {counter}).xsq");
        }

        XsqWriter.Write(spec, show.Models.Select(m => m.Name), outputPath);

        return new JsonObject
        {
            ["success"] = true,
            ["output_path"] = outputPath,
            ["song"] = stem,
            ["duration"] = Seconds(analysis.DurationSeconds),
            ["tempo"] = Bpm(analysis.Beats.Tempo),
            ["sections"] = sections.Length,
            ["models_with_effects"] = show.Models.Count,
            ["total_effects"] = allEffects.Count,
            ["layers_used"] = allEffects.Select(e => e.Layer).Distinct().Count(),
            ["unique_palettes"] = palettePool.Count,
            ["model_groups"] = groups.Count,
            ["has_lyrics"] = hasLyrics,
            ["timing_tracks"] = new JsonArray([.. timingTracks.Select(t => JsonValue.Create(t.Name))]),
            ["singing_models"] = hasLyrics ? new JsonArray([.. singingModels.Keys.Select(n => JsonValue.Create(n))]) : new JsonArray(),
            ["vocal_assignments"] = hasLyrics ? ToJson(resolvedAssignments) : new JsonObject(),
            ["message"] = $"Sequence created: {Path.GetFileName(outputPath)}. Open in xLights to preview and render.",
        };
    }

    /// <summary>
    /// Upstream's answer when the show has singing models and lyrics but no vocal assignments: the models and tracks,
    /// so the agent can ask the user which track each model sings. No sequence is written.
    /// </summary>
    private static JsonObject VocalAssignmentNeeded(OrderedDictionary<string, string> singingModels, List<LyricTrack> tracks) => new()
    {
        ["needs_vocal_assignment"] = true,
        ["singing_models"] = new JsonArray([.. singingModels.Select(m => new JsonObject { ["model_name"] = m.Key, ["face_definition"] = m.Value })]),
        ["vocal_tracks"] = new JsonArray([.. tracks.Select(t => new JsonObject
        {
            ["track_name"] = t.TrackName,
            ["source"] = t.Source,
            ["word_count"] = t.Words.Count,
        })]),
        ["message"] =
            "Singing face models and vocal tracks detected. " +
            "Please assign vocal tracks to models using the vocal_assignments parameter. " +
            "Pass a dict mapping model names to track names, " +
            "or use {\"all\": \"<track_name>\"} to assign one track to all singing models.",
    };

    private static JsonObject ToJson(OrderedDictionary<string, string> map)
    {
        var o = new JsonObject();
        foreach (var (k, v) in map)
        {
            o[k] = v;
        }

        return o;
    }

    /// <summary>
    /// Upstream <c>_detect_model_groups</c>: the show's own model groups with at least two known members; failing
    /// that, models whose names differ only by a trailing number (e.g. "Arch 1", "Arch 2" become "arch").
    /// A group's category is its members' most common one.
    /// </summary>
    internal static (OrderedDictionary<string, List<LightModel>> Groups, List<LightModel> Ungrouped, Dictionary<string, string> Categories)
        DetectModelGroups(ShowConfig show)
    {
        var byName = new Dictionary<string, LightModel>();
        foreach (var m in show.Models)
        {
            byName[m.Name] = m;
        }

        var groups = new OrderedDictionary<string, List<LightModel>>();
        var categories = new Dictionary<string, string>();
        var grouped = new HashSet<string>();

        void AddGroup(string name, List<LightModel> members)
        {
            groups[name] = members;
            grouped.UnionWith(members.Select(m => m.Name));
            categories[name] = PythonSeed.MostCommon([.. members.Select(m => m.ModelCategory)]);
        }

        if (show.ModelGroups.Count > 0)
        {
            foreach (var group in show.ModelGroups)
            {
                var members = group.Members.Where(byName.ContainsKey).Select(n => byName[n]).ToList();
                if (members.Count >= 2)
                {
                    AddGroup(group.Name, members);
                }
            }

            if (groups.Count > 0)
            {
                return (groups, [.. show.Models.Where(m => !grouped.Contains(m.Name))], categories);
            }
        }

        var buckets = new OrderedDictionary<string, List<LightModel>>();
        foreach (var m in show.Models)
        {
            var prefix = m.Name.TrimEnd("0123456789 -".ToCharArray());
            if (prefix.Length > 0 && prefix != m.Name)
            {
                if (!buckets.TryGetValue(prefix, out var list))
                {
                    buckets[prefix] = list = [];
                }

                list.Add(m);
            }
        }

        foreach (var (prefix, members) in buckets)
        {
            if (members.Count >= 2)
            {
                AddGroup(PythonText.Strip(prefix).ToLowerInvariant().Replace(" ", "_"), members);
            }
        }

        return (groups, [.. show.Models.Where(m => !grouped.Contains(m.Name))], categories);
    }

    /// <summary>Upstream <c>_get_settings</c>: the first variant's settings, or none for an unknown key.</summary>
    private static IReadOnlyDictionary<string, string> Settings(string key) =>
        EffectVariants.TryGetValue(key, out var variants) && variants.Length > 0 ? variants[0] : new Dictionary<string, string>();

    /// <summary>Upstream <c>_effect_name_from_key</c>: e.g. Chase_left is a SingleStrand effect.</summary>
    private static string EffectName(string key) => EffectNames.GetValueOrDefault(key, key.Split('_')[0]);

    private static string Seconds(double s) => PythonText.FormatFixed(s, 1) + "s";

    private static string Bpm(double tempo) => PythonText.FormatFixed(tempo, 0) + " BPM";

    private static JsonObject Error(string message) => new() { ["error"] = message };
}
