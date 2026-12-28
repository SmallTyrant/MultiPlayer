package com.smalltyrant.multiplayer.engine

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.OutputStreamWriter
import java.net.HttpURLConnection
import java.net.URL

data class ExtractedYouTubeStream(
    val videoId: String,
    val title: String,
    val hlsUrl: String? = null,
    val videoUrl: String? = null,
    val audioUrl: String? = null,
    val isLive: Boolean = false,
    val userAgent: String = DEFAULT_UA
) {
    val hasPlayableStream: Boolean
        get() = !hlsUrl.isNullOrBlank() || !videoUrl.isNullOrBlank()

    companion object {
        const val DEFAULT_UA = "com.google.ios.youtube/19.29.1 (iPhone16,2; U; CPU iOS 17_5_1 like Mac OS X;)"
    }
}

/**
 * Pure-Kotlin YouTube stream extractor using InnerTube API (no external binary / Python required).
 * Prefers native HLS manifest or separate high-resolution adaptive video+audio streams so
 * Media3 ExoPlayer can mix audio from multiple simultaneous streams cleanly.
 */
object YouTubeStreamExtractor {

    private val videoIdRegex = Regex(
        """(?:youtube\.com/watch\?[^#\s]*v=|youtu\.be/|youtube\.com/live/|youtube\.com/shorts/|holodex\.net/watch/|/watch/)([A-Za-z0-9_-]{11})""",
        RegexOption.IGNORE_CASE
    )
    private val plainIdRegex = Regex("""^[A-Za-z0-9_-]{11}$""")

    fun extractVideoId(input: String?): String? {
        if (input.isNullOrBlank()) return null
        val trimmed = input.trim()
        if (plainIdRegex.matches(trimmed)) return trimmed
        return videoIdRegex.find(trimmed)?.groupValues?.getOrNull(1)
    }

    suspend fun extractStream(videoId: String): Result<ExtractedYouTubeStream> = withContext(Dispatchers.IO) {
        val clients = listOf(
            ClientProfile(
                name = "IOS",
                version = "19.29.1",
                deviceModel = "iPhone16,2",
                osName = "iPhone",
                osVersion = "17.5.1.21F90",
                userAgent = ExtractedYouTubeStream.DEFAULT_UA
            ),
            ClientProfile(
                name = "ANDROID_VR",
                version = "1.60.19",
                deviceModel = "Quest 3",
                osName = "Android",
                osVersion = "12L",
                userAgent = "com.google.android.apps.youtube.vr.oculus/1.60.19 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip"
            )
        )

        var lastError: Throwable = IllegalStateException("Stream extraction failed")
        for (client in clients) {
            runCatching { queryInnerTube(videoId, client) }
                .onSuccess { stream ->
                    if (stream.hasPlayableStream) {
                        return@withContext Result.success(stream)
                    }
                }
                .onFailure { lastError = it }
        }

        Result.failure(lastError)
    }

    private data class ClientProfile(
        val name: String,
        val version: String,
        val deviceModel: String,
        val osName: String,
        val osVersion: String,
        val userAgent: String
    )

    private fun queryInnerTube(videoId: String, client: ClientProfile): ExtractedYouTubeStream {
        val endpoint = URL("https://www.youtube.com/youtubei/v1/player?prettyPrint=false")
        val conn = (endpoint.openConnection() as HttpURLConnection).apply {
            requestMethod = "POST"
            connectTimeout = 12_000
            readTimeout = 12_000
            doOutput = true
            setRequestProperty("Content-Type", "application/json")
            setRequestProperty("User-Agent", client.userAgent)
            setRequestProperty("Origin", "https://www.youtube.com")
        }

        val body = JSONObject().apply {
            put("videoId", videoId)
            put("contentCheckOk", true)
            put("racyCheckOk", true)
            put("context", JSONObject().apply {
                put("client", JSONObject().apply {
                    put("clientName", client.name)
                    put("clientVersion", client.version)
                    put("deviceModel", client.deviceModel)
                    put("osName", client.osName)
                    put("osVersion", client.osVersion)
                    put("hl", "ko")
                    put("gl", "KR")
                })
            })
        }

        try {
            OutputStreamWriter(conn.outputStream, Charsets.UTF_8).use { writer ->
                writer.write(body.toString())
            }

            val code = conn.responseCode
            val stream = if (code in 200..299) conn.inputStream else conn.errorStream
            val responseText = stream?.bufferedReader()?.use { it.readText() } ?: ""
            if (code !in 200..299) {
                throw IllegalStateException("InnerTube HTTP $code")
            }

            val root = JSONObject(responseText)
            val playability = root.optJSONObject("playabilityStatus")
            val status = playability?.optString("status", "") ?: ""
            if (!status.equals("OK", ignoreCase = true)) {
                val reason = playability?.optString("reason") ?: "Playability: $status"
                throw IllegalStateException(reason)
            }

            val videoDetails = root.optJSONObject("videoDetails")
            val title = videoDetails?.optString("title")?.takeIf { it.isNotBlank() } ?: videoId
            val isLive = videoDetails?.optBoolean("isLiveContent", false) == true

            val streamingData = root.optJSONObject("streamingData")
                ?: throw IllegalStateException("No streamingData returned")

            val hlsUrl = streamingData.optString("hlsManifestUrl").takeIf { it.isNotBlank() }
            if (!hlsUrl.isNullOrBlank()) {
                return ExtractedYouTubeStream(
                    videoId = videoId,
                    title = title,
                    hlsUrl = hlsUrl,
                    isLive = isLive,
                    userAgent = client.userAgent
                )
            }

            // Pick highest resolution adaptive video + highest bitrate audio (supports 1080p/1440p/4K)
            var bestVideoUrl: String? = null
            var bestVideoHeight = -1
            var bestAudioUrl: String? = null
            var bestAudioBitrate = -1

            val adaptive = streamingData.optJSONArray("adaptiveFormats")
            if (adaptive != null) {
                for (i in 0 until adaptive.length()) {
                    val fmt = adaptive.optJSONObject(i) ?: continue
                    val url = fmt.optString("url").takeIf { it.isNotBlank() } ?: continue
                    val mime = fmt.optString("mimeType", "")
                    if (mime.startsWith("video/", ignoreCase = true)) {
                        val height = fmt.optInt("height", 0)
                        if (height > bestVideoHeight) {
                            bestVideoHeight = height
                            bestVideoUrl = url
                        }
                    } else if (mime.startsWith("audio/", ignoreCase = true)) {
                        val bitrate = fmt.optInt("bitrate", 0)
                        if (bitrate > bestAudioBitrate) {
                            bestAudioBitrate = bitrate
                            bestAudioUrl = url
                        }
                    }
                }
            }

            if (!bestVideoUrl.isNullOrBlank() && !bestAudioUrl.isNullOrBlank()) {
                return ExtractedYouTubeStream(
                    videoId = videoId,
                    title = title,
                    videoUrl = bestVideoUrl,
                    audioUrl = bestAudioUrl,
                    isLive = isLive,
                    userAgent = client.userAgent
                )
            }

            // Fallback to progressive muxed formats
            val formats = streamingData.optJSONArray("formats")
            if (formats != null) {
                for (i in formats.length() - 1 downTo 0) {
                    val fmt = formats.optJSONObject(i) ?: continue
                    val url = fmt.optString("url").takeIf { it.isNotBlank() } ?: continue
                    return ExtractedYouTubeStream(
                        videoId = videoId,
                        title = title,
                        videoUrl = url,
                        isLive = isLive,
                        userAgent = client.userAgent
                    )
                }
            }

            throw IllegalStateException("No direct stream URLs available")
        } finally {
            conn.disconnect()
        }
    }
}
