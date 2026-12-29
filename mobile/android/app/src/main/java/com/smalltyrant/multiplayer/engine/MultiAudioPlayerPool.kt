package com.smalltyrant.multiplayer.engine

import android.content.Context
import android.net.Uri
import androidx.annotation.OptIn
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.dash.DashMediaSource
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.exoplayer.source.MergingMediaSource
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector
import androidx.media3.exoplayer.upstream.DefaultBandwidthMeter

/**
 * Manages up to 4 simultaneous Media3 ExoPlayer instances.
 * - handleAudioFocus = false on every ExoPlayer so Android's AudioFlinger mixes audio
 *   from ALL active streams simultaneously!
 * - Prefer H.264 (avc1) + enableDecoderFallback = true so 2~4 simultaneous 1080p players
 *   never exhaust hardware VP9/AV1 decoder instance limits on mobile SoCs!
 */
@OptIn(UnstableApi::class)
class MultiAudioPlayerPool(private val appContext: Context) {

    var onSlotPlaybackError: ((slotIndex: Int, message: String) -> Unit)? = null
    private val players = mutableMapOf<Int, ExoPlayer>()

    fun getOrCreatePlayer(slotIndex: Int): ExoPlayer {
        return players.getOrPut(slotIndex) {
            val audioAttrs = AudioAttributes.Builder()
                .setUsage(C.USAGE_MEDIA)
                .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
                .build()

            val renderersFactory = DefaultRenderersFactory(appContext)
                .setEnableDecoderFallback(true)

            val trackSelector = DefaultTrackSelector(appContext).apply {
                setParameters(
                    buildUponParameters()
                        // Prefer H.264 (avc1) when available so 2~4 simultaneous 1080p streams decode effortlessly in hardware
                        .setPreferredVideoMimeTypes(MimeTypes.VIDEO_H264)
                )
            }

            val loadControl = DefaultLoadControl.Builder()
                .setBufferDurationsMs(
                    /* minBufferMs = */ 10_000,
                    /* maxBufferMs = */ 30_000,
                    /* bufferForPlaybackMs = */ 1_000,
                    /* bufferForPlaybackAfterRebufferMs = */ 2_000
                )
                .build()

            val bandwidthMeter = DefaultBandwidthMeter.Builder(appContext)
                // Start immediately at max resolution (1080p60/1440p/4K) instead of conservative 480p initial estimate
                .setInitialBitrateEstimate(20_000_000L)
                .build()

            ExoPlayer.Builder(appContext, renderersFactory)
                .setTrackSelector(trackSelector)
                .setLoadControl(loadControl)
                .setBandwidthMeter(bandwidthMeter)
                // Critical: disable per-player exclusive AudioFocus so multiple broadcasts mix simultaneously!
                .setAudioAttributes(audioAttrs, /* handleAudioFocus = */ false)
                .setHandleAudioBecomingNoisy(false)
                .build()
                .apply {
                    playWhenReady = true
                    addListener(object : Player.Listener {
                        override fun onPlayerError(error: PlaybackException) {
                            onSlotPlaybackError?.invoke(slotIndex, error.errorCodeName)
                        }
                    })
                }
        }
    }

    fun getPlayerOrNull(slotIndex: Int): ExoPlayer? = players[slotIndex]

    fun loadStream(slotIndex: Int, stream: ExtractedYouTubeStream) {
        val player = getOrCreatePlayer(slotIndex)
        val dsFactory = DefaultHttpDataSource.Factory()
            .setUserAgent(stream.userAgent)
            .setDefaultRequestProperties(mapOf("Origin" to "https://www.youtube.com", "Referer" to "https://www.youtube.com/"))
            .setAllowCrossProtocolRedirects(true)
            .setConnectTimeoutMs(10_000)
            .setReadTimeoutMs(15_000)

        val mediaSource = when {
            !stream.hlsUrl.isNullOrBlank() -> {
                HlsMediaSource.Factory(dsFactory)
                    .setAllowChunklessPreparation(true)
                    .createMediaSource(MediaItem.fromUri(Uri.parse(stream.hlsUrl)))
            }
            !stream.dashUrl.isNullOrBlank() -> {
                DashMediaSource.Factory(dsFactory)
                    .createMediaSource(MediaItem.fromUri(Uri.parse(stream.dashUrl)))
            }
            !stream.videoUrl.isNullOrBlank() && !stream.audioUrl.isNullOrBlank() -> {
                val videoSrc = ProgressiveMediaSource.Factory(dsFactory)
                    .createMediaSource(MediaItem.fromUri(Uri.parse(stream.videoUrl)))
                val audioSrc = ProgressiveMediaSource.Factory(dsFactory)
                    .createMediaSource(MediaItem.fromUri(Uri.parse(stream.audioUrl)))
                MergingMediaSource(videoSrc, audioSrc)
            }
            !stream.videoUrl.isNullOrBlank() -> {
                ProgressiveMediaSource.Factory(dsFactory)
                    .createMediaSource(MediaItem.fromUri(Uri.parse(stream.videoUrl)))
            }
            else -> return
        }

        player.setMediaSource(mediaSource)
        player.prepare()
        player.playWhenReady = true
    }

    fun setEffectiveVolume(slotIndex: Int, volume: Float) {
        players[slotIndex]?.volume = volume.coerceIn(0f, 1f)
    }

    fun setPaused(slotIndex: Int, paused: Boolean) {
        players[slotIndex]?.playWhenReady = !paused
    }

    fun stopSlot(slotIndex: Int) {
        players[slotIndex]?.apply {
            stop()
            clearMediaItems()
        }
    }

    fun releaseAll() {
        players.values.forEach { runCatching { it.release() } }
        players.clear()
    }
}
