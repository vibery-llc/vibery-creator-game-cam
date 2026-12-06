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
        void OnAudioFilterRead(float[] data, int channels) => Target?.Push(data, channels);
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
