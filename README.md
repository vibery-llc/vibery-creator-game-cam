# vibery:CREATOR-GAME-CAM

A local in-game camera for Unity 6. Move from a hand-framed selfie to a forward-facing handheld shot, then leave the lens in place while it tracks the subject. Orbit mode circles the player for hands-free action shots and pulls in at walls. The same lens supplies the preview, PNG photos and H.264 MP4 clips. Landscape and portrait are native render sizes. No account, network service or capture PC is required on Quest.

## Install

In Unity Package Manager, choose **Install package from git URL** and enter the repository URL with the commit or release ref you want to install. The package is at the repository root.

## Connect a rig

Add `Vibery.CreatorGameCam.CreatorCamera` to a local scene object. Call `Open(subjectHead, rightHandPose, cameraLayerMask)` when the player opens the camera, then call `SetHand` with a world-space pose every frame. Include the player's head mesh in the mask and exclude camera controls. Show `Preview` in your UI. Call `CycleShot`, `TogglePortrait`, `SetHighDefinition`, `Photo`, `StartRecording`, `StopRecording` and `Close` from your own inputs. Display `Status` for save results. URP XR hosts should set `Lens.GetUniversalAdditionalCameraData().allowXRRendering = false` after opening.

The tripod stays at the last handheld position and aims at the subject. It returns to selfie mode beyond eight metres. Multiplayer games should close the local camera on role changes and teleports and enforce their own visibility rules.

## Output

Clips are H.264 with optional AAC game audio at 640 × 360 or 360 × 640, or 1280 × 720 or 720 × 1280 after `SetHighDefinition(true)`, and up to 24 fps. Size changes are ignored while recording. High definition reads back four times as many pixels per frame, so profile it on the headset. Set `IncludeGameAudio = false` before starting for a silent take. With game audio enabled the recorder taps the listener mix (including voices already audible in-game). It does not request microphone access. To add the player's voice, start the microphone yourself and pass its looping clip and device to `SetMicrophone`. The voice is mixed into the recording only, not into what the player hears. Pass null to stop. If no mixer samples arrive the clip is video-only. Preview runs at up to 12 fps when idle. Quest uses the Android platform AVC encoder and publishes finished clips to **Movies/Vibery** and photos to **Pictures/Vibery** through MediaStore (Android 10+). App-local originals live under `Application.persistentDataPath/CreatorCam`. Stopping, closing or pausing finalizes an active clip. Wait for the save result before quitting the game.

Desktop recording requires an external FFmpeg with the libx264 encoder on PATH, or set `VIBERY_FFMPEG` to the executable. No FFmpeg binary is distributed with this package. Desktop files are saved to the same app-local folder. This release uses a GPU readback for captured frames and a bounded encoder queue. Profile the frame budget of your scene on your target headset.

MIT licensed. Independent of LIV.
