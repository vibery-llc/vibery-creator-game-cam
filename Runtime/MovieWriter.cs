using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Vibery.CreatorGameCam
{
    internal sealed class MovieWriter
    {
        readonly struct Frame
        {
            public readonly byte[] Bytes;
            public readonly long Time;
            public Frame(byte[] bytes, long time) { Bytes = bytes; Time = time; }
        }

        readonly BlockingCollection<Frame> queue = new(2);
        readonly ConcurrentQueue<byte[]> pool = new();
        readonly int width, height, fps;
        readonly string folder;
        readonly Thread worker;
        public volatile bool Done;
        public string Result { get; private set; }

        public MovieWriter(string folder, int width, int height, int fps)
        {
            this.folder = folder;
            this.width = width;
            this.height = height;
            this.fps = fps;
            for (int i = 0; i < 3; i++) pool.Enqueue(new byte[width * height * 4]);
            worker = new Thread(Run) { IsBackground = true, Name = "Vibery movie encoder" };
            worker.Start();
        }

        public bool TryBuffer(out byte[] bytes) => pool.TryDequeue(out bytes);
        public void Submit(byte[] bytes, long time)
        {
            if (!queue.TryAdd(new Frame(bytes, time))) pool.Enqueue(bytes);
        }
        public void Stop() => queue.CompleteAdding();

        void Run()
        {
            string file = Path.Combine(folder, "Cam-" + Guid.NewGuid().ToString("N") + ".mp4");
            string temp = file + ".partial";
            try
            {
                Directory.CreateDirectory(folder);
#if UNITY_ANDROID && !UNITY_EDITOR
                AndroidJNI.AttachCurrentThread();
                try
                {
                    using var codec = new AndroidJavaObject("com.vibery.gamecam.QuestMovie", temp, width, height, fps);
                    long end = 0;
                    try
                    {
                        foreach (var frame in queue.GetConsumingEnumerable())
                        {
                            codec.Call("frame", frame.Bytes, frame.Time);
                            end = frame.Time + 1000000 / fps;
                            pool.Enqueue(frame.Bytes);
                        }
                        if (end == 0) throw new IOException("No frames captured");
                        codec.Call("finish", end);
                    }
                    finally { codec.Call("close"); }
                    File.Move(temp, file);
                    Publish(file, "video/mp4");
                }
                finally { AndroidJNI.DetachCurrentThread(); }
#elif UNITY_EDITOR || UNITY_STANDALONE
                var exe = Environment.GetEnvironmentVariable("VIBERY_FFMPEG") ?? "ffmpeg";
                if (exe == "ffmpeg" && File.Exists("/opt/homebrew/bin/ffmpeg")) exe = "/opt/homebrew/bin/ffmpeg";
                var start = new System.Diagnostics.ProcessStartInfo(exe,
                    $"-hide_banner -loglevel error -f rawvideo -pixel_format rgba -video_size {width}x{height} -framerate {fps} -i pipe:0 -vf vflip -c:v libx264 -pix_fmt yuv420p -movflags +faststart -f mp4 \"{temp}\"")
                    { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true };
                using var process = System.Diagnostics.Process.Start(start);
                try
                {
                    long written = 0;
                    foreach (var frame in queue.GetConsumingEnumerable())
                    {
                        long target = frame.Time * fps / 1000000;
                        while (written <= target)
                        {
                            process.StandardInput.BaseStream.Write(frame.Bytes, 0, frame.Bytes.Length);
                            written++;
                        }
                        pool.Enqueue(frame.Bytes);
                    }
                    process.StandardInput.Close();
                    process.WaitForExit();
                    if (written == 0 || process.ExitCode != 0) throw new IOException("Video encoding failed");
                }
                finally { if (!process.HasExited) process.Kill(); }
                File.Move(temp, file);
#else
                throw new PlatformNotSupportedException("Recording requires Android or desktop");
#endif
                Result = "Saved " + Path.GetFileName(file);
            }
            catch (Exception e) { Result = File.Exists(file) ? "Saved locally; gallery export failed: " + e.Message : "Recording failed: " + e.Message; }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                Done = true;
            }
        }

        internal static void Publish(string file, string type)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var bridge = new AndroidJavaClass("com.vibery.gamecam.QuestMovie");
            bridge.CallStatic("publish", activity, file, type);
#endif
        }
    }
}
