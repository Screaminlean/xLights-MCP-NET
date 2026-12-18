namespace XLightsMcp.Audio.Dsp;

internal static class Framing
{
    /// <summary><c>librosa.frames_to_time(np.arange(count), sr, hop_length)</c>.</summary>
    public static double[] FrameTimes(int count, int hopLength, int sampleRate)
    {
        var times = new double[count];
        for (int i = 0; i < count; i++)
        {
            times[i] = (double)i * hopLength / sampleRate;
        }

        return times;
    }
}
