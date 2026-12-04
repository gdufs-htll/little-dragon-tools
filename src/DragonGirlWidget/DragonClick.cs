using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

internal sealed class DragonClick
{
    private readonly byte[] clickWave = MakeWave(0, 1);
    private readonly byte[] idleClickWave = MakeWave(280, 1);
    private readonly byte[] previewWave = MakeWave(280, 2);
    private readonly object playbackLock = new object();
    private readonly Stopwatch timeSincePlayback = new Stopwatch();
    private Task<bool> playback;
    private bool clickWaiting;

    internal Task<bool> PlayAsync()
    {
        lock (playbackLock)
        {
            if (clickWaiting)
                return playback;
            clickWaiting = true;
            return QueuePlayback(delegate
            {
                lock (playbackLock)
                    clickWaiting = false;
                bool outputWasIdle = !timeSincePlayback.IsRunning || timeSincePlayback.ElapsedMilliseconds >= 2500;
                return PlayClip(outputWasIdle ? idleClickWave : clickWave);
            });
        }
    }

    internal Task<bool> PreviewAsync()
    {
        lock (playbackLock)
            return QueuePlayback(() => PlayClip(previewWave));
    }

    private Task<bool> QueuePlayback(Func<bool> play)
    {
        Task<bool> previous = playback;
        playback = Task.Run(async delegate
        {
            if (previous != null)
                await previous.ConfigureAwait(false);
            return play();
        });
        return playback;
    }

    private bool PlayClip(byte[] wave)
    {
        if (!PlaySound(wave, IntPtr.Zero, SoundFromMemory | NoSystemFallback))
            return false;
        timeSincePlayback.Restart();
        return true;
    }

    private const uint SoundFromMemory = 0x0004;
    private const uint NoSystemFallback = 0x0002;

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound([In] byte[] data, IntPtr module, uint flags);

    private static byte[] MakeWave(int leadMilliseconds, int noteCount)
    {
        const int sampleRate = 44100;
        const int noteSamples = 6880;
        const int noteSpacing = 16538;
        int leadSamples = sampleRate * leadMilliseconds / 1000;
        int sampleCount = leadSamples + noteSpacing * (noteCount - 1) + noteSamples;
        using (var result = new MemoryStream(44 + sampleCount * 2))
        using (var writer = new BinaryWriter(result, Encoding.ASCII, true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + sampleCount * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(sampleCount * 2);
            // Let an idle output start receiving samples before the short click.
            for (int i = 0; i < leadSamples; i++)
            {
                double edge = Math.Min(1, Math.Min(i, leadSamples - 1 - i) / 300.0);
                writer.Write((short)(120 * edge * Math.Sin(2 * Math.PI * 510 * i / sampleRate)));
            }
            for (int note = 0; note < noteCount; note++)
            {
                if (note != 0)
                    writer.Write(new byte[(noteSpacing - noteSamples) * 2]);
                double phase = 0;
                for (int i = 0; i < noteSamples; i++)
                {
                    double t = (double)i / sampleRate;
                    double hz = 510 + 430 * Math.Exp(-38 * t);
                    phase += 2 * Math.PI * hz / sampleRate;
                    double attack = Math.Min(1, i / 176.0);
                    double release = Math.Min(1, (noteSamples - 1 - i) / 400.0);
                    double level = 14500 * attack * release * Math.Exp(-21 * t);
                    writer.Write((short)(level * (0.84 * Math.Sin(phase) + 0.16 * Math.Sin(phase * 2.02))));
                }
            }
            return result.ToArray();
        }
    }
}
