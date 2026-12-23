namespace QuickClip.Engine;

/// <summary>The last few minutes of 48 kHz stereo sound, addressed by time on <see cref="Clock"/>.</summary>
public sealed class AudioRing(int seconds)
{
    public const int Rate = 48000;
    private const int JumpTolerance = Rate / 25; // 40 ms

    private readonly object _gate = new();
    private readonly int _frames = seconds * Rate;
    private readonly short[] _data = new short[seconds * Rate * 2];
    private long _end = -1; // frame index one past the newest frame

    public void Write(double time, ReadOnlySpan<short> samples)
    {
        var count = samples.Length / 2;
        if (count == 0) return;
        lock (_gate)
        {
            var at = (long)Math.Round(time * Rate);
            if (_end < 0) _end = at;
            // Small timing jitter: keep the sound gapless. Large: silence was playing (Windows sends nothing) or the device changed.
            if (Math.Abs(at - _end) <= JumpTolerance) at = _end;
            for (var f = Math.Max(_end, at - _frames); f < at; f++) Set(f, 0, 0);
            for (var i = Math.Max(0, count - _frames); i < count; i++) Set(at + i, samples[i * 2], samples[i * 2 + 1]);
            _end = Math.Max(_end, at + count);
        }
    }

    /// <summary>Adds this recording into <paramref name="mix"/>, starting at <paramref name="time"/>. Missing parts stay silent.</summary>
    public void MixInto(double time, float[] mix, float gain)
    {
        lock (_gate)
        {
            if (_end < 0) return;
            var start = (long)Math.Round(time * Rate);
            var oldest = _end - _frames;
            for (var i = 0; i < mix.Length / 2; i++)
            {
                var f = start + i;
                if (f < oldest || f >= _end || f < 0) continue;
                var p = (int)(f % _frames) * 2;
                mix[i * 2] += _data[p] * gain;
                mix[i * 2 + 1] += _data[p + 1] * gain;
            }
        }
    }

    private void Set(long frame, short l, short r)
    {
        var p = (int)(frame % _frames) * 2;
        _data[p] = l;
        _data[p + 1] = r;
    }
}
