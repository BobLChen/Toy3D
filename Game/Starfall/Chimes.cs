using System.Text;

namespace Starfall;

internal static class Chimes
{
    private const int Rate = 24000;
    private static readonly int[] Steps = [0, 2, 4, 7, 9, 12, 14, 16, 19];
    internal static int Variations => Steps.Length;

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
        byte[] bytes = new byte[44 + 2 * samples];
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
        var hz = notes.Select(n => 293.665 * Math.Pow(2, n / 12.0)).ToArray();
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
}
