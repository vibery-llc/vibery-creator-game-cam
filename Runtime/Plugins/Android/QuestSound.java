package com.vibery.gamecam;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaExtractor;
import android.media.MediaFormat;
import android.media.MediaMuxer;
import java.io.FileInputStream;
import java.io.IOException;
import java.nio.ByteBuffer;

/** Interleave an unchanged AVC track and AAC game audio after the player stops recording. */
public final class QuestSound {
    private QuestSound() {}

    public static void combine(String movie, String pcm, String result, int rate) throws Exception {
        MediaExtractor video = new MediaExtractor();
        MediaCodec encoder = null;
        MediaMuxer mux = null;
        try (FileInputStream samples = new FileInputStream(pcm)) {
            video.setDataSource(movie);
            MediaFormat picture = video.getTrackFormat(0);
            video.selectTrack(0);
            mux = new MediaMuxer(result, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4);
            int pictureTrack = mux.addTrack(picture);
            ByteBuffer videoBytes = ByteBuffer.allocateDirect(picture.containsKey(MediaFormat.KEY_MAX_INPUT_SIZE)
                ? Math.max(1048576, picture.getInteger(MediaFormat.KEY_MAX_INPUT_SIZE)) : 1048576);
            MediaCodec.BufferInfo pictureInfo = new MediaCodec.BufferInfo();
            MediaFormat sound = MediaFormat.createAudioFormat("audio/mp4a-latm", rate, 2);
            sound.setInteger(MediaFormat.KEY_AAC_PROFILE, MediaCodecInfo.CodecProfileLevel.AACObjectLC);
            sound.setInteger(MediaFormat.KEY_BIT_RATE, 128000);
            encoder = MediaCodec.createEncoderByType("audio/mp4a-latm");
            encoder.configure(sound, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
            encoder.start();
            byte[] block = new byte[4096];
            long queued = 0;
            long limit = samples.getChannel().size() / 4 * 4;
            if (picture.containsKey(MediaFormat.KEY_DURATION))
                limit = Math.min(limit, picture.getLong(MediaFormat.KEY_DURATION) * rate / 1000000L * 4);
            int audioTrack = -1;
            boolean eof = false, done = false;
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            long lastProgress = android.os.SystemClock.elapsedRealtime();
            while (!done) {
                if (!eof) {
                    int input = encoder.dequeueInputBuffer(5000);
                    if (input >= 0) {
                        ByteBuffer dst = encoder.getInputBuffer(input);
                        dst.clear();
                        int count = (int)Math.min(limit - queued, Math.min(block.length, dst.remaining()) / 4 * 4);
                        int n = count > 0 ? samples.read(block, 0, count) : -1;
                        long pts = queued / 4 * 1000000L / rate;
                        eof = n <= 0;
                        if (!eof) { dst.put(block, 0, n); queued += n; }
                        encoder.queueInputBuffer(input, 0, eof ? 0 : n, pts, eof ? MediaCodec.BUFFER_FLAG_END_OF_STREAM : 0);
                        lastProgress = android.os.SystemClock.elapsedRealtime();
                    }
                }
                int output = encoder.dequeueOutputBuffer(info, 5000);
                if (output == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    audioTrack = mux.addTrack(encoder.getOutputFormat());
                    mux.start();
                } else if (output >= 0) {
                    if (info.size > 0 && (info.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) == 0) {
                        copyUntil(video, mux, pictureTrack, videoBytes, pictureInfo, info.presentationTimeUs);
                        mux.writeSampleData(audioTrack, encoder.getOutputBuffer(output), info);
                    }
                    done = (info.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0;
                    encoder.releaseOutputBuffer(output, false);
                    lastProgress = android.os.SystemClock.elapsedRealtime();
                }
                if (android.os.SystemClock.elapsedRealtime() - lastProgress > 5000)
                    throw new IOException("AAC encoder timed out");
            }
            copyUntil(video, mux, pictureTrack, videoBytes, pictureInfo, Long.MAX_VALUE);
            mux.stop();
        } finally {
            video.release();
            if (encoder != null) encoder.release();
            if (mux != null) mux.release();
        }
    }

    private static void copyUntil(MediaExtractor video, MediaMuxer mux, int track, ByteBuffer buffer,
                                  MediaCodec.BufferInfo info, long until) {
        while (video.getSampleTime() >= 0 && video.getSampleTime() <= until) {
            buffer.clear();
            int size = video.readSampleData(buffer, 0);
            if (size < 0) break;
            int flags = (video.getSampleFlags() & MediaExtractor.SAMPLE_FLAG_SYNC) != 0 ? MediaCodec.BUFFER_FLAG_KEY_FRAME : 0;
            info.set(0, size, video.getSampleTime(), flags);
            mux.writeSampleData(track, buffer, info);
            video.advance();
        }
    }
}
