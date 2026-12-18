using XLightsMcp.Audio.Beats;
using XLightsMcp.Audio.Caching;
using XLightsMcp.Audio.Spectrum;
using XLightsMcp.Audio.Structure;

namespace XLightsMcp.Audio.Tests;

public sealed class AnalysisCacheTests : IDisposable
{
    private const int Sr = 22050;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"xlights-mcp-cache-{Guid.NewGuid():N}");
    private readonly string _audio = TestSignals.WriteWav(TestSignals.Sine(440, Sr, 0.5), 1, Sr, 16);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        File.Delete(_audio);
    }

    private static BeatMap SampleMap(double tempo) => new()
    {
        Tempo = tempo,
        BeatTimes = [0.5, 1.0, 1.5],
        DownbeatTimes = [0.5],
        OnsetTimes = [0.25, 0.5],
        BeatsPerBar = 3,
        MeterConfidence = 0.75,
        DownbeatConfidence = 0.75,
        TempoCurve = [new TempoPoint(0, tempo, 3)],
        TempoChanges = [new TempoChange(10, tempo, 140)],
        Warnings = ["note"],
    };

    [Fact]
    public void Second_call_is_served_from_disk_with_every_field_intact()
    {
        var cache = new AnalysisCache(_dir);
        int computed = 0;

        var first = cache.GetOrCompute(_audio, Sr, () => { computed++; return SampleMap(120); });
        var second = new AnalysisCache(_dir).GetOrCompute(_audio, Sr, () => { computed++; return SampleMap(999); });

        Assert.Equal(1, computed);
        Assert.Equal(first.Tempo, second.Tempo);
        Assert.Equal(first.BeatTimes, second.BeatTimes);
        Assert.Equal(first.DownbeatTimes, second.DownbeatTimes);
        Assert.Equal(first.OnsetTimes, second.OnsetTimes);
        Assert.Equal(first.BeatsPerBar, second.BeatsPerBar);
        Assert.Equal(first.MeterConfidence, second.MeterConfidence);
        Assert.Equal(first.TempoCurve, second.TempoCurve);
        Assert.Equal(first.TempoChanges, second.TempoChanges);
        Assert.Equal(first.Warnings, second.Warnings);
    }

    [Fact]
    public void Changing_the_audio_file_misses_the_cache()
    {
        var cache = new AnalysisCache(_dir);
        cache.GetOrCompute(_audio, Sr, () => SampleMap(120));

        var other = TestSignals.WriteWav(TestSignals.Sine(220, Sr, 0.5), 1, Sr, 16);
        File.Copy(other, _audio, overwrite: true);
        File.Delete(other);
        var result = cache.GetOrCompute(_audio, Sr, () => SampleMap(90));

        Assert.Equal(90, result.Tempo);
    }

    [Fact]
    public void Sample_rate_and_analysis_kind_get_separate_entries()
    {
        var cache = new AnalysisCache(_dir);
        cache.GetOrCompute(_audio, Sr, () => SampleMap(120));

        Assert.Equal(60, cache.GetOrCompute(_audio, 44100, () => SampleMap(60)).Tempo);
        Assert.NotEqual(AnalysisCache.Key("abc", "beats", Sr), AnalysisCache.Key("abc", "spectrum", Sr));

        var spectrum = cache.GetOrCompute(_audio, Sr, () => SpectrumAnalyzer.Analyze(_audio, Sr));
        Func<SpectrumAnalysis> mustNotRun = () => throw new InvalidOperationException("should be cached");
        var cached = cache.GetOrCompute(_audio, Sr, mustNotRun);
        Assert.Equal(spectrum.RmsEnergy, cached.RmsEnergy);
        Assert.Equal(spectrum.Bands.Select(b => b.Name), cached.Bands.Select(b => b.Name));
        Assert.Equal(3, Directory.GetFiles(_dir, "*.json").Length);
    }

    [Fact]
    public void Corrupt_entry_is_recomputed_and_replaced()
    {
        var cache = new AnalysisCache(_dir);
        cache.GetOrCompute(_audio, Sr, () => SampleMap(120));
        var entry = Assert.Single(Directory.GetFiles(_dir, "*.json"));
        File.WriteAllText(entry, "{ not json");

        Assert.Equal(100, cache.GetOrCompute(_audio, Sr, () => SampleMap(100)).Tempo);
        Assert.Equal(100, cache.GetOrCompute(_audio, Sr, () => SampleMap(1)).Tempo);
    }

    [Fact]
    public void Unwritable_cache_location_still_returns_results()
    {
        // A file where the cache directory should be makes every write fail.
        var blocker = Path.Combine(Path.GetTempPath(), $"xlights-mcp-blocker-{Guid.NewGuid():N}");
        File.WriteAllText(blocker, "");
        try
        {
            var cache = new AnalysisCache(Path.Combine(blocker, "cache"));
            Assert.Equal(120, cache.GetOrCompute(_audio, Sr, () => SampleMap(120)).Tempo);
            Assert.Equal(80, cache.GetOrCompute(_audio, Sr, () => SampleMap(80)).Tempo);
        }
        finally
        {
            File.Delete(blocker);
        }
    }

    [Fact]
    public void Missing_audio_file_throws_without_computing()
    {
        var cache = new AnalysisCache(_dir);
        Assert.Throws<FileNotFoundException>(() =>
            cache.GetOrCompute(Path.Combine(_dir, "missing.mp3"), Sr, () => SampleMap(1)));
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public void No_temporary_files_are_left_behind()
    {
        var cache = new AnalysisCache(_dir);
        cache.GetOrCompute(_audio, Sr, () => SampleMap(120));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void Core_analysis_is_stored_as_parts_that_the_single_tools_reuse()
    {
        var cache = new AnalysisCache(_dir);
        int computed = 0;
        var core = cache.GetOrCompute(_audio, Sr, () =>
        {
            computed++;
            return SongAnalyzer.AnalyzeCore(AudioLoader.Load(_audio, Sr));
        });

        Func<BeatMap> beatsMustNotRun = () => throw new InvalidOperationException("beats should be cached");
        Func<SpectrumAnalysis> spectrumMustNotRun = () => throw new InvalidOperationException("spectrum should be cached");
        Func<SongSection[]> sectionsMustNotRun = () => throw new InvalidOperationException("sections should be cached");
        Assert.Equal(core.Beats.Tempo, cache.GetOrCompute(_audio, Sr, beatsMustNotRun).Tempo);
        Assert.Equal(core.Spectrum.RmsEnergy, cache.GetOrCompute(_audio, Sr, spectrumMustNotRun).RmsEnergy);
        Assert.Equal(core.Sections.Select(s => s.Label), cache.GetOrCompute(_audio, Sr, sectionsMustNotRun).Select(s => s.Label));

        Func<CoreAnalysis> coreMustNotRun = () => throw new InvalidOperationException("core should be cached");
        cache.GetOrCompute(_audio, Sr, coreMustNotRun);
        Assert.Equal(1, computed);
    }

    [Fact]
    public void Core_analysis_with_warnings_is_not_stored()
    {
        var cache = new AnalysisCache(_dir);
        var core = SongAnalyzer.AnalyzeCore(AudioLoader.Load(_audio, Sr));
        var warned = core with { Beats = new BeatMap { Warnings = ["fallback used"] } };

        cache.GetOrCompute(_audio, Sr, () => warned);
        Assert.False(Directory.Exists(_dir) && Directory.GetFiles(_dir, "*.json").Length > 0);
    }

    [Fact]
    public void Missing_part_recomputes_the_whole_core()
    {
        var cache = new AnalysisCache(_dir);
        cache.GetOrCompute(_audio, Sr, () => SampleMap(120)); // beats only
        int computed = 0;
        cache.GetOrCompute(_audio, Sr, () =>
        {
            computed++;
            return SongAnalyzer.AnalyzeCore(AudioLoader.Load(_audio, Sr));
        });

        Assert.Equal(1, computed);
        Assert.Equal(3, Directory.GetFiles(_dir, "*.json").Length);
    }
}
