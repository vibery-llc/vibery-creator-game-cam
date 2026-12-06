package com.vibery.gamecam;

import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.media.Image;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import android.media.MediaMuxer;
import android.net.Uri;
import android.provider.MediaStore;
import java.io.File;
import java.io.FileInputStream;
import java.io.OutputStream;
import java.nio.ByteBuffer;

/** Single-owner encoder. All codec and file operations run on the recorder worker. */
public final class QuestMovie {
    private final int width, height;
    private final byte[][] rows;
    private MediaCodec codec;
    private MediaMuxer mux;
    private int track = -1;
    private boolean ended;
    private final MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();

    public QuestMovie(String path, int width, int height, int fps) throws Exception {
        this.width = width;
        this.height = height;
        rows = new byte[3][width * 2];
        try {
            MediaFormat format = MediaFormat.createVideoFormat("video/avc", width, height);
            format.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible);
            format.setInteger(MediaFormat.KEY_BIT_RATE, 3000000);
            format.setInteger(MediaFormat.KEY_FRAME_RATE, fps);
            format.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1);
            codec = MediaCodec.createEncoderByType("video/avc");
            codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
            codec.start();
            mux = new MediaMuxer(path, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4);
        } catch (Exception e) { close(); throw e; }
    }

    private int input() throws Exception {
        for (int i = 0; i < 100; i++) {
            drain(false);
            int slot = codec.dequeueInputBuffer(10000);
            if (slot >= 0) return slot;
        }
        throw new IllegalStateException("Timed out waiting for video encoder input");
    }

    public void frame(byte[] rgba, long timeUs) throws Exception {
        int slot = input();
        try (Image image = codec.getInputImage(slot)) {
            if (image == null) throw new IllegalStateException("Encoder requires YUV image input");
            Image.Plane[] planes = image.getPlanes();
            // Unity's canonical RGBA readback starts at the lower left.
            for (int y = 0; y < height; y++) {
                int src = (height - 1 - y) * width * 4;
                for (int x = 0; x < width; x++, src += 4) {
                    int r = rgba[src] & 255, g = rgba[src + 1] & 255, b = rgba[src + 2] & 255;
                    rows[0][x] = (byte)(16 + ((66*r + 129*g + 25*b + 128) >> 8));
                    if (((x | y) & 1) == 0) {
                        rows[1][x/2] = (byte)(128 + ((-38*r - 74*g + 112*b + 128) >> 8));
                        rows[2][x/2] = (byte)(128 + ((112*r - 94*g - 18*b + 128) >> 8));
                    }
                }
                writeRow(planes[0], y, rows[0], width);
                if ((y & 1) == 0) {
                    writeRow(planes[1], y/2, rows[1], width/2);
                    writeRow(planes[2], y/2, rows[2], width/2);
                }
            }
        }
        codec.queueInputBuffer(slot, 0, width * height * 3 / 2, timeUs, 0);
        drain(false);
    }

    private static void writeRow(Image.Plane plane, int y, byte[] values, int count) {
        ByteBuffer buffer = plane.getBuffer();
        int offset = y * plane.getRowStride();
        int step = plane.getPixelStride();
        if (step == 1) {
            buffer.position(offset);
            buffer.put(values, 0, count);
        } else {
            for (int i = 0; i < count; i++) buffer.put(offset + step*i, values[i]);
        }
    }

    private void drain(boolean wait) throws Exception {
        int retries = 0;
        while (!ended) {
            int index = codec.dequeueOutputBuffer(info, wait ? 10000 : 0);
            if (index == MediaCodec.INFO_TRY_AGAIN_LATER) {
                if (!wait) return;
                if (++retries > 150) throw new IllegalStateException("Video encoder did not finish");
            } else if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                track = mux.addTrack(codec.getOutputFormat());
                mux.start();
            } else if (index >= 0) {
                if (info.size > 0 && (info.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) == 0)
                    mux.writeSampleData(track, codec.getOutputBuffer(index), info);
                ended = (info.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0;
                codec.releaseOutputBuffer(index, false);
            }
        }
    }

    public void finish(long timeUs) throws Exception {
        codec.queueInputBuffer(input(), 0, 0, timeUs, MediaCodec.BUFFER_FLAG_END_OF_STREAM);
        drain(true);
        if (track < 0) throw new IllegalStateException("No encoded frames");
        mux.stop();
    }

    public void close() {
        try { if (codec != null) codec.release(); }
        finally { if (mux != null) mux.release(); codec = null; mux = null; }
    }

    public static void publish(Context context, String path, String type) throws Exception {
        File file = new File(path);
        boolean photo = type.startsWith("image/");
        ContentResolver resolver = context.getContentResolver();
        ContentValues values = new ContentValues();
        values.put(MediaStore.MediaColumns.DISPLAY_NAME, file.getName());
        values.put(MediaStore.MediaColumns.MIME_TYPE, type);
        values.put(MediaStore.MediaColumns.RELATIVE_PATH, (photo ? "Pictures/" : "Movies/") + "Vibery");
        values.put(MediaStore.MediaColumns.IS_PENDING, 1);
        Uri uri = resolver.insert(photo ? MediaStore.Images.Media.EXTERNAL_CONTENT_URI : MediaStore.Video.Media.EXTERNAL_CONTENT_URI, values);
        if (uri == null) throw new IllegalStateException("Could not create gallery item");
        try {
            try (FileInputStream in = new FileInputStream(file); OutputStream out = resolver.openOutputStream(uri)) {
                byte[] chunk = new byte[65536];
                int n;
                while ((n = in.read(chunk)) != -1) out.write(chunk, 0, n);
            }
            values.clear();
            values.put(MediaStore.MediaColumns.IS_PENDING, 0);
            if (resolver.update(uri, values, null, null) != 1) throw new IllegalStateException("Could not publish gallery item");
        } catch (Exception e) { resolver.delete(uri, null, null); throw e; }
    }
}
