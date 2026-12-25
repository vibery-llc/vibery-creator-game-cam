using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Vibery.CreatorGameCam
{
    // Unity invokes this on the mixer thread. Never wait for disk, JNI or the encoder here.
    [DisallowMultipleComponent]
    public sealed class GameAudioTap : MonoBehaviour
    {
        internal volatile PcmRing Target;
        internal volatile VoiceRing Voice;
        float[] mixed = Array.Empty<float>();

        void OnAudioFilterRead(float[] data, int channels)
        {
            var target = Target;
            if (target == null) return;
            var voice = Voice;
            if (voice == null || channels < 1) { target.Push(data, channels); return; }
            // The voice goes into the recording only; the player keeps hearing the game as it was.
            if (mixed.Length != data.Length) mixed = new float[data.Length];
            for (int n = 0; n + channels <= data.Length; n += channels)
            {
                float v = voice.Pop();
                for (int c = 0; c < channels; c++) mixed[n + c] = data[n + c] + v;
            }
            target.Push(mixed, channels);
        }
    }

    /// <summary>Mono voice samples at the mixer rate. One producer (main thread), one consumer (mixer).</summary>
    internal sealed class VoiceRing
    {
        readonly float[] ring = new float[1 << 16];
        long head, tail;
        public readonly int Rate;
        public VoiceRing(int rate) { Rate = rate; }

        public void Push(float[] samples, int count)
        {
            long cursor = head;
            // Keep at most a quarter second queued so the voice can't drift behind the picture.
            long lag = cursor - Volatile.Read(ref tail);
            if (lag + count > Rate / 4) return;
            for (int i = 0; i < count; i++) ring[(int)(cursor++ & (ring.Length - 1))] = samples[i];
            Volatile.Write(ref head, cursor);
        }

        public float Pop()
        {
            long cursor = tail;
            if (cursor >= Volatile.Read(ref head)) return 0;
            float value = ring[(int)(cursor & (ring.Length - 1))];
            Volatile.Write(ref tail, cursor + 1);
            return value;
        }
    }

    internal sealed class PcmRing
    {
        // One producer (mixer), one consumer (encoder). Stereo signed little-endian PCM.
        readonly byte[] ring = new byte[1 << 20];
        long head, tail;
        public readonly int Rate;
        public PcmRing(int rate) { Rate = rate; }

        public void Push(float[] samples, int channels)
        {
            if (channels < 1) return;
            int required = samples.Length / channels * 4;
            long cursor = head;
            if (required > ring.Length - (cursor - Volatile.Read(ref tail))) return;
            for (int n = 0; n + channels <= samples.Length; n += channels)
            {
                Put(ref cursor, samples[n]);
                Put(ref cursor, samples[n + (channels > 1 ? 1 : 0)]);
            }
            Volatile.Write(ref head, cursor);
        }

        void Put(ref long cursor, float value)
        {
            int sample = (int)(Math.Max(-1f, Math.Min(1f, value)) * 32767);
            ring[(int)(cursor++ & (ring.Length - 1))] = (byte)sample;
            ring[(int)(cursor++ & (ring.Length - 1))] = (byte)(sample >> 8);
        }

        public void Drain(Stream destination)
        {
            long end = Volatile.Read(ref head);
            long cursor = tail;
            while (cursor < end)
            {
                int index = (int)(cursor & (ring.Length - 1));
                int count = (int)Math.Min(end - cursor, ring.Length - index);
                destination.Write(ring, index, count);
                cursor += count;
            }
            Volatile.Write(ref tail, cursor);
        }
    }
}
