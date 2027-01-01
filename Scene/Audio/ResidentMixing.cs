using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Toy3D.Assets;

namespace Toy3D.Scenes;

public sealed partial class AudioMixer
{
    // Integer phase and unit step let us consume contiguous runs without
    // interpolation, stream checks or a loop-boundary test per sample.
    private void MixContiguousStereo(AudioSource voice, AudioClip? clip, AudioStream? stream,
        int channels, Span<float> output, Span<float> send, bool realtime)
    {
        var state = voice.Parameters;
        var binaural = state.Spatial ? voice.Binaural : null;
        float gain = 0;
        if (binaural != null)
        {
            binaural.Aim(_hrtf!, state.Azimuth, state.Elevation);
            gain = MathF.Sqrt(state.Left * state.Left + state.Right * state.Right);
        }
        int position = (int)voice.Cursor;
        voice.BassA = voice.BassB = 0;
        while (!output.IsEmpty && position < voice.SectionEnd)
        {
            int frames = Math.Min(output.Length / 2, voice.SectionEnd - position);
            ReadOnlySpan<float> input;
            if (stream == null) input = clip!.Samples.AsSpan(position * channels, frames * channels);
            else
            {
                var available = stream.ReadFrames(position, realtime, state.Loop);
                if (available.IsEmpty)
                {
                    Starve(voice, output.Length / 2);
                    break;
                }
                frames = Math.Min(frames, available.Length / channels);
                input = available[..(frames * channels)];
            }
            var block = output[..(2 * frames)];
            var room = state.ReverbSend > 0 ? send[..frames] : default;
            if (binaural != null)
                binaural.MixRun(input, channels, state, ref voice.LowPass, gain, block, room);
            else if (!room.IsEmpty)
                MixRoom(input, channels, state, ref voice.LowPass, block, room);
            else if (state.Spatial)
            {
                var stereo = MemoryMarshal.Cast<float, Vector2>(block);
                var gains = new Vector2(state.Left, state.Right);
                float filter = voice.LowPass, coefficient = state.Occluded ? .12f : 1;
                for (int i = 0; i < frames; i++)
                {
                    float mono = channels == 1 ? input[i] : (input[i * 2] + input[i * 2 + 1]) * .5f;
                    filter += (mono - filter) * coefficient;
                    stereo[i] += filter * gains;
                }
                voice.LowPass = filter;
            }
            else if (channels == 1) MixMono(input, block, state.Left);
            else MixStereo(input, block, state.Left);

            if (!room.IsEmpty) send = send[frames..];
            output = output[block.Length..];
            position += frames;
            if (position == voice.SectionEnd && state.Loop) position = 0;
        }
        Volatile.Write(ref voice.Cursor, position);
        if (position == voice.SectionEnd && (binaural == null || binaural.Drain(output))) voice.Completed = true;
    }

    private static void MixRoom(ReadOnlySpan<float> input, int channels, in MixParameters state, ref float lowPass,
        Span<float> output, Span<float> send)
    {
        var stereo = MemoryMarshal.Cast<float, Vector2>(output);
        var gains = new Vector2(state.Left, state.Right);
        float filter = lowPass, coefficient = state.Occluded ? .12f : 1;
        for (int i = 0; i < send.Length; i++)
        {
            float left = input[i * channels], right = channels == 1 ? left : input[i * 2 + 1];
            if (state.Spatial)
            {
                filter += ((left + right) * .5f - filter) * coefficient;
                left = right = filter;
            }
            // Feed the room from this voice after panning, before summing other voices.
            var contribution = new Vector2(left, right) * gains;
            stereo[i] += contribution;
            send[i] += (contribution.X + contribution.Y) * .5f * state.ReverbSend;
        }
        lowPass = filter;
    }

    private static void MixStereo(ReadOnlySpan<float> input, Span<float> output, float gain)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var src = MemoryMarshal.Cast<float, Vector<float>>(input);
            var dst = MemoryMarshal.Cast<float, Vector<float>>(output);
            for (int j = 0; j < src.Length; j++) dst[j] += src[j] * gain;
            i = src.Length * Vector<float>.Count;
        }
        for (; i < input.Length; i++) output[i] += input[i] * gain;
    }

    private static void MixMono(ReadOnlySpan<float> input, Span<float> output, float gain)
    {
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var src = MemoryMarshal.Cast<float, Vector128<float>>(input);
            var dst = MemoryMarshal.Cast<float, Vector128<float>>(output);
            for (int j = 0; j < src.Length; j++)
            {
                var scaled = src[j] * gain;
                dst[2 * j] += Vector128.Shuffle(scaled, Vector128.Create(0, 0, 1, 1));
                dst[2 * j + 1] += Vector128.Shuffle(scaled, Vector128.Create(2, 2, 3, 3));
            }
            i = src.Length * Vector128<float>.Count;
        }
        for (; i < input.Length; i++)
        {
            float sample = input[i] * gain;
            output[2 * i] += sample;
            output[2 * i + 1] += sample;
        }
    }
}
