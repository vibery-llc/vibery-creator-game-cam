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
        Transform subject;
        Pose hand;
        Texture2D pixels;
        MovieWriter writer;
        GameAudioTap tap;
        float orbitAngle;
        public bool IncludeGameAudio { get; set; } = true;
        RenderTexture target;
        double nextFrame, started;
        bool recording, fresh;
        public bool IsOpen => lens && lens.gameObject.activeSelf;
        public bool IsRecording => recording;
        public bool Portrait { get; private set; }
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

        void Allocate()
        {
            int w = Portrait ? 360 : 640, h = Portrait ? 640 : 360;
            if (target && target.width == w) return;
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
                    var direction = hand.position - subject.position;
                    if (direction.sqrMagnitude < .01f) direction = subject.forward;
                    var desired = hand.position + direction.normalized * .46f + Vector3.up * .13f;
                    var arm = desired - subject.position;
                    if (Physics.Linecast(subject.position, desired, out var hit, 1, QueryTriggerInteraction.Ignore))
                        desired = hit.point - arm.normalized * .05f;
                    lens.transform.position = desired;
                }
                if (Mode == Shot.Orbit)
                {
                    orbitAngle += 20f * Time.unscaledDeltaTime;
                    Vector3 offset = Quaternion.Euler(0, orbitAngle, 0) * Vector3.forward * 1.65f + Vector3.up * .16f;
                    Vector3 end = subject.position + offset;
                    if (Physics.Linecast(subject.position, end, out var wall, 1, QueryTriggerInteraction.Ignore))
                        end = wall.point - offset.normalized * .06f;
                    lens.transform.position = end;
                }
                var forward = subject.position - lens.transform.position;
                if (forward.sqrMagnitude > .0001f) lens.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
            }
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
            if (tap) tap.Target = null;
            Status = "Saving clip…";
            writer.Stop();
        }
        void LateUpdate()
        {
            if (writer != null && writer.Done)
            {
                recording = false;
                if (tap) tap.Target = null;
                Status = writer.Result;
                writer = null;
            }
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
