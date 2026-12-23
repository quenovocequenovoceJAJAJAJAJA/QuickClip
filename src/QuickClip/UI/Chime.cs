using System.IO;
using System.Media;

namespace QuickClip.UI;

/// <summary>Two soft notes, made on the spot.</summary>
public static class Chime
{
    private static readonly byte[] Wav = Build();

    public static void Play()
    {
        var player = new SoundPlayer(new MemoryStream(Wav));
        try { player.Play(); } catch (InvalidOperationException) { }
    }

    private static byte[] Build()
    {
        const int rate = 44100;
        var samples = new double[rate * 45 / 100];
        void Note(double at, double hz)
        {
            for (var i = (int)(at * rate); i < samples.Length; i++)
            {
                var t = i / (double)rate - at;
                samples[i] += Math.Sin(2 * Math.PI * hz * t) * Math.Min(1, t * 200) * Math.Exp(-t * 11) * 0.22;
            }
        }
        Note(0, 880);
        Note(0.09, 1318.5);
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write((short)(Math.Clamp(s, -1, 1) * 32767));
        return m.ToArray();
    }
}
