using System.IO;
using System.Media;

namespace LuminaIsland.Services;

public static class SoundChimeService
{
    public static void PlayGlassChime()
    {
        Task.Run(() =>
        {
            try
            {
                const int sampleRate = 44100;
                const double durationSec = 1.1;
                int numSamples = (int)(sampleRate * durationSec);
                short[] samples = new short[numSamples];

                // Pleasant C6 + E6 + G6 soft glass chord arpeggio
                double[] freqs = [1046.50, 1318.51, 1567.98];
                double[] starts = [0.0, 0.12, 0.24];

                for (int i = 0; i < numSamples; i++)
                {
                    double t = (double)i / sampleRate;
                    double val = 0;
                    for (int n = 0; n < freqs.Length; n++)
                    {
                        double localT = t - starts[n];
                        if (localT < 0) continue;
                        double env = Math.Exp(-localT * 4.5) * Math.Min(1.0, localT / 0.012);
                        val += Math.Sin(2.0 * Math.PI * freqs[n] * localT) * env * 0.25;
                    }
                    samples[i] = (short)Math.Clamp(val * short.MaxValue, short.MinValue, short.MaxValue);
                }

                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);
                int byteRate = sampleRate * 2;
                int dataSize = numSamples * 2;

                bw.Write("RIFF".ToCharArray());
                bw.Write(36 + dataSize);
                bw.Write("WAVE".ToCharArray());
                bw.Write("fmt ".ToCharArray());
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(byteRate);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write("data".ToCharArray());
                bw.Write(dataSize);

                foreach (short s in samples)
                    bw.Write(s);

                ms.Position = 0;
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch
            {
                SystemSounds.Asterisk.Play();
            }
        });
    }
}
