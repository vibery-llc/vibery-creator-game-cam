# vibery:CREATOR-GAME-CAM

A local in-game camera for Unity 6. Move from a hand-framed selfie to a forward-facing handheld shot, then leave the lens in place while it tracks the subject. The same lens supplies the preview, PNG photos and H.264 MP4 clips. Landscape and portrait are native render sizes. No account, network service or capture PC is required on Quest.

## Install

In Unity Package Manager, choose **Install package from git URL** and enter the repository URL with the commit or release ref you want to install. The package is at the repository root.

## Connect a rig

Add `Vibery.CreatorGameCam.CreatorCamera` to a local scene object. Call `Open(subjectHead, rightHandPose, cameraLayerMask)` when the player opens the camera, then call `SetHand` with a world-space pose every frame. Include the player's head mesh in the mask and exclude camera controls. Show `Preview` in your UI. Call `CycleShot`, `TogglePortrait`, `Photo`, `StartRecording`, `StopRecording` and `Close` from your own inputs. Display `Status` for save results. URP XR hosts should set `Lens.GetUniversalAdditionalCameraData().allowXRRendering = false` after opening.

The tripod stays at the last handheld position and aims at the subject. It returns to selfie mode beyond eight metres. Multiplayer games should close the local camera on role changes and teleports and enforce their own visibility rules.

## Output

The first release targets silent visual clips at 640 × 360 or 360 × 640 and up to 24 fps. Preview runs at up to 12 fps when idle. Quest uses the Android platform AVC encoder and publishes finished clips to **Movies/Vibery** and photos to **Pictures/Vibery** through MediaStore (Android 10+). App-local originals live under `Application.persistentDataPath/CreatorCam`. Stopping, closing or pausing finalizes an active clip. Wait for the save result before quitting the game.

Desktop recording requires an external FFmpeg with the libx264 encoder on PATH, or set `VIBERY_FFMPEG` to the executable. No FFmpeg binary is distributed with this package. Desktop files are saved to the same app-local folder. This release uses a GPU readback for captured frames and a bounded encoder queue. Profile the frame budget of your scene on your target headset.

MIT licensed. Independent of LIV.
