using System.Runtime.InteropServices;
using System.Text;

namespace Starfall;

// Short synthesized bell tones. The driver reads a pinned RIFF buffer asynchronously.
internal sealed class Chimes : IDisposable
{
    private const int Rate = 24000;
    private static readonly int[] Steps = [0, 2, 4, 7, 9, 12, 14, 16, 19];
    private readonly Dictionary<(Cue, int), byte[]> _tones = [];

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool PlaySoundW(nint data, nint module, uint flags);

    internal void Play(Cue cue, int rank)
    {
        if (!OperatingSystem.IsWindows()) return;
        var key = (cue, Math.Min(rank, Steps.Length - 1));
        if (!_tones.TryGetValue(key, out var tone)) _tones.Add(key, tone = Make(cue, key.Item2));
        const uint memory = 4, noDefault = 2, asyncPlay = 1;
        PlaySoundW(Marshal.UnsafeAddrOfPinnedArrayElement(tone, 0), 0, memory | noDefault | asyncPlay);
    }

    internal static byte[] Make(Cue cue, int index)
    {
        int[] notes = cue switch
        {
            Cue.Win => [0, 4, 7, 12, 16, 19],
            Cue.Swap => [12, 7, 14],
            Cue.Undo => [7, 0],
            Cue.Charge => [4, 7, 14],
            Cue.Merge => [Steps[index]],
            Cue.Step => [-5],
            _ => [12]
        };
        bool shortTone = cue is Cue.Step or Cue.Click;
        int interval = Rate / 14, sustain = Rate / (shortTone ? 14 : 3);
        int samples = sustain + interval * (notes.Length - 1);
        byte[] bytes = GC.AllocateArray<byte>(44 + 2 * samples, pinned: true);
        using var output = new BinaryWriter(new MemoryStream(bytes), Encoding.ASCII);
        output.Write("RIFF"u8);
        output.Write(bytes.Length - 8);
        output.Write("WAVEfmt "u8);
        output.Write(16);
        output.Write((short)1);
        output.Write((short)1);
        output.Write(Rate);
        output.Write(Rate * 2);
        output.Write((short)2);
        output.Write((short)16);
        output.Write("data"u8);
        output.Write(samples * 2);
        var hz = notes.Select(n => 329.63 * Math.Pow(2, n / 12.0)).ToArray();
        for (int i = 0; i < samples; ++i)
        {
            double pulse = 0;
            for (int j = 0; j < notes.Length; ++j)
            {
                int sample = i - j * interval;
                if (sample < 0 || sample >= sustain) continue;
                double phase = sample * Math.Tau * hz[j] / Rate;
                double envelope = Math.Min(1, sample / 70.0) * Math.Exp(-7.0 * sample / sustain);
                pulse += (Math.Sin(phase) + .23 * Math.Sin(2.01 * phase) + .09 * Math.Sin(3.98 * phase)) * envelope;
            }
            output.Write((short)(pulse * (shortTone ? 1900 : 4500)));
        }
        return bytes;
    }

    public void Dispose()
    {
        if (_tones.Count > 0) PlaySoundW(0, 0, 0);
        _tones.Clear();
    }
}
