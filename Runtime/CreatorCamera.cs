using System;
using System.IO;
using UnityEngine;

namespace Vibery.CreatorGameCam
{
    public enum Shot { Selfie, Handheld, TrackingTripod, Orbit }

    [DefaultExecutionOrder(220)]
    public sealed class CreatorCamera : MonoBehaviour
    {
        const int Fps = 24;
        Camera lens;
        readonly RaycastHit[] obstacles = new RaycastHit[32];
        public Transform IgnoreCollisionsUnder { get; set; }
        public LayerMask ObstacleLayers { get; set; } = 1;
        Transform subject;
        Pose hand;
        Texture2D pixels;
        MovieWriter writer;
        GameAudioTap tap;
        float orbitAngle;
        AudioClip microphone;
        string microphoneDevice;
        int microphoneCursor;
        float[] microphoneSamples = Array.Empty<float>();
        float[] voiceSamples = Array.Empty<float>();
        double voicePhase;
        public bool IncludeGameAudio { get; set; } = true;
        RenderTexture target;
        double nextFrame, started;
        bool recording, fresh;
        public bool IsOpen => lens && lens.gameObject.activeSelf;
        public bool IsRecording => recording;
        public double RecordingSeconds => recording ? Time.realtimeSinceStartupAsDouble - started : 0;
        public bool Portrait { get; private set; }
        /// <summary>Renders and records at 1280 × 720 (720 × 1280 in portrait) instead of 640 × 360.</summary>
        public bool HighDefinition { get; private set; }
        /// <summary>True while a microphone is set and its voice is mixed into recordings.</summary>
        public bool HasMicrophone => microphone;
        public Shot Mode { get; private set; }
        public Texture Preview => target;
        public Camera Lens => lens;
        public string Status { get; private set; } = "";
        public string Folder => Path.Combine(Application.persistentDataPath, "CreatorCam");

        public void SetHand(Pose pose) => hand = pose;

        public void Open(Transform subjectHead, Pose handPose, int layers)
        {
            if (!subjectHead) throw new ArgumentNullException(nameof(subjectHead));
            subject = subjectHead;
            hand = handPose;
            if (!lens)
            {
                lens = new GameObject("Creator camera lens").AddComponent<Camera>();
                lens.transform.SetParent(transform, false);
                lens.enabled = false;
                lens.stereoTargetEye = StereoTargetEyeMask.None;
                lens.nearClipPlane = .035f;
                lens.farClipPlane = 160;
                lens.fieldOfView = 68;
                lens.allowHDR = false;
                lens.allowMSAA = false;
            }
            lens.cullingMask = layers;
            lens.gameObject.SetActive(true);
            Mode = Shot.Selfie;
            Allocate();
            PositionLens();
            nextFrame = 0;
        }

        public void CycleShot()
        {
            if (!IsOpen) return;
            Mode = (Shot)(((int)Mode + 1) % 4);
            if (Mode == Shot.Orbit)
            {
                Vector3 offset = lens.transform.position - subject.position;
                orbitAngle = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
            }
            PositionLens();
        }

        public void TogglePortrait()
        {
            if (!IsOpen || recording) return;
            Portrait = !Portrait;
            Allocate();
        }

        /// <summary>Switches between 640 × 360 and 1280 × 720. Ignored while recording, like TogglePortrait.</summary>
        public void SetHighDefinition(bool on)
        {
            if (recording || HighDefinition == on) return;
            HighDefinition = on;
            if (IsOpen) Allocate();
        }

        /// <summary>
        /// Mixes a voice into recordings: a looping clip that Microphone.Start is filling, and its device. The
        /// host owns the microphone and its permission; pass null to record game audio only. Needs game audio.
        /// </summary>
        public void SetMicrophone(AudioClip clip, string device)
        {
            microphone = clip;
            microphoneDevice = device;
            if (clip) microphoneCursor = Microphone.GetPosition(device);
            // Turned on partway through a take: start mixing from now.
            if (recording && tap && tap.Target != null)
            {
                if (clip && tap.Voice == null) { voicePhase = 0; tap.Voice = new VoiceRing(tap.Target.Rate); }
                else if (!clip) tap.Voice = null;
            }
        }

        void Allocate()
        {
            int small = HighDefinition ? 720 : 360, large = HighDefinition ? 1280 : 640;
            int w = Portrait ? small : large, h = Portrait ? large : small;
            if (target && target.width == w && target.height == h) return;
            FreeTextures();
            target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            target.Create();
            lens.targetTexture = target;
            lens.aspect = w / (float)h;
            pixels = new Texture2D(w, h, TextureFormat.RGBA32, false);
            fresh = false;
        }

        void PositionLens()
        {
            if (Mode == Shot.Handheld) lens.transform.SetPositionAndRotation(hand.position, hand.rotation);
            else
            {
                if (Mode == Shot.Selfie)
                {
                    // A resting controller often points at the floor. Frame from in
                    // front of the subject while letting the user's wrist steer the stick.
                    Vector3 front = Vector3.ProjectOnPlane(subject.forward, Vector3.up).normalized;
                    if (front.sqrMagnitude < .01f) front = Vector3.forward;
                    Vector3 offset = Vector3.ClampMagnitude(hand.position - subject.position, .8f);
                    float side = Vector3.Dot(offset, Vector3.Cross(Vector3.up, front));
                    Vector3 aim = subject.position + front * (1.12f + .3f * Vector3.Dot(front, offset))
                        + Vector3.Cross(Vector3.up, front) * side + Vector3.up * (.1f + .32f * offset.y);
                    lens.transform.position = ClearPosition(aim);
                }
                if (Mode == Shot.Orbit)
                {
                    orbitAngle += 20f * Time.unscaledDeltaTime;
                    Vector3 offset = Quaternion.Euler(0, orbitAngle, 0) * Vector3.forward * 1.65f + Vector3.up * .16f;
                    Vector3 end = subject.position + offset;
                    lens.transform.position = ClearPosition(end);
                }
                var forward = subject.position - Vector3.up * .12f - lens.transform.position;
                if (forward.sqrMagnitude > .0001f) lens.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
            }
        }

        Vector3 ClearPosition(Vector3 desired)
        {
            Vector3 ray = desired - subject.position;
            float distance = ray.magnitude;
            if (distance < .001f) return desired;
            Vector3 direction = ray / distance;
            int count = Physics.RaycastNonAlloc(subject.position, direction, obstacles, distance, ObstacleLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (IgnoreCollisionsUnder && obstacles[i].transform.IsChildOf(IgnoreCollisionsUnder)) continue;
                distance = Mathf.Min(distance, Mathf.Max(.015f, obstacles[i].distance - .06f));
            }
            return subject.position + direction * distance;
        }

        public void StartRecording()
        {
            if (!IsOpen || writer != null) return;
            started = Time.realtimeSinceStartupAsDouble;
            PcmRing audio = null;
            if (IncludeGameAudio)
            {
                var listener = FindAnyObjectByType<AudioListener>();
                if (listener && listener.isActiveAndEnabled && AudioSettings.outputSampleRate > 0)
                {
                    if (!listener.TryGetComponent(out tap)) tap = listener.gameObject.AddComponent<GameAudioTap>();
                    audio = new PcmRing(AudioSettings.outputSampleRate);
                    tap.Voice = microphone ? new VoiceRing(AudioSettings.outputSampleRate) : null;
                    if (microphone) microphoneCursor = Microphone.GetPosition(microphoneDevice);
                    voicePhase = 0;
                    tap.Target = audio;
                }
            }
            writer = new MovieWriter(Folder, target.width, target.height, Fps, audio);
            recording = true;
            nextFrame = 0;
            Status = "Recording";
        }
        public void StopRecording()
        {
            if (!recording) return;
            recording = false;
            if (tap) { tap.Target = null; tap.Voice = null; }
            Status = "Saving clip…";
            writer.Stop();
        }
        void LateUpdate()
        {
            if (writer != null && writer.Done)
            {
                recording = false;
                if (tap) { tap.Target = null; tap.Voice = null; }
                Status = writer.Result;
                writer = null;
            }
            if (recording) FeedVoice();
            if (!IsOpen || !subject) return;
            if (Mode == Shot.TrackingTripod && Vector3.Distance(subject.position,lens.transform.position) > 8f)
                Mode = Shot.Selfie;
            PositionLens();
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextFrame) return;
            nextFrame = now + 1.0 / (recording ? Fps : 12);
            lens.Render();
            fresh = true;
            if (recording && writer.TryBuffer(out var bytes))
            {
                Read();
                pixels.GetRawTextureData<byte>().CopyTo(bytes);
                writer.Submit(bytes, (long)((now - started) * 1000000));
            }
        }

        // Reads what the microphone captured since last frame and hands it to the mixer thread at the output rate.
        void FeedVoice()
        {
            var voice = tap ? tap.Voice : null;
            if (voice == null || !microphone) return;
            int length = microphone.samples, position = Microphone.GetPosition(microphoneDevice);
            int count = (position - microphoneCursor + length) % length;
            if (count == 0) return;
            int channels = Math.Max(1, microphone.channels);
            // The whole looping clip is small (a second or so), so read all of it and walk from the cursor.
            if (microphoneSamples.Length != length * channels) microphoneSamples = new float[length * channels];
            if (!microphone.GetData(microphoneSamples, 0)) return;
            int start = microphoneCursor;
            microphoneCursor = position;
            // Linear resampling from the microphone's rate to the mixer's, carrying the fraction between frames.
            double step = microphone.frequency / (double)voice.Rate;
            if (voicePhase > count - 1) { voicePhase -= count; return; }
            int produced = (int)((count - 1 - voicePhase) / step) + 1;
            if (produced <= 0) return;
            if (voiceSamples.Length < produced) voiceSamples = new float[produced];
            double at = voicePhase;
            for (int i = 0; i < produced; i++, at += step)
            {
                int a = (int)at, b = Math.Min(a + 1, count - 1);
                float t = (float)(at - a);
                voiceSamples[i] = microphoneSamples[(start + a) % length * channels] * (1 - t)
                                + microphoneSamples[(start + b) % length * channels] * t;
            }
            voicePhase = Math.Max(0, at - count);
            voice.Push(voiceSamples, produced);
        }

        void Read()
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            }
            finally { RenderTexture.active = previous; }
        }

        public void Photo()
        {
            if (!IsOpen || !fresh) return;
            try
            {
                Read();
                Directory.CreateDirectory(Folder);
                string file = Path.Combine(Folder, "Cam-" + Guid.NewGuid().ToString("N") + ".png");
                File.WriteAllBytes(file, pixels.EncodeToPNG());
                MovieWriter.Publish(file, "image/png");
                Status = "Photo saved";
            }
            catch (Exception e) { Status = "Photo export: " + e.Message; }
        }
        public void Close()
        {
            StopRecording();
            if (lens) lens.gameObject.SetActive(false);
            FreeTextures();
        }
        void FreeTextures()
        {
            if (lens) lens.targetTexture = null;
            if (target) { target.Release(); Destroy(target); target = null; }
            if (pixels) { Destroy(pixels); pixels = null; }
        }
        void OnDisable() => Close();
        void OnApplicationPause(bool paused) { if (paused) StopRecording(); }
        void OnDestroy() { Close(); if (lens) Destroy(lens.gameObject); }
    }
}
