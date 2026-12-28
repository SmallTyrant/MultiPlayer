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
    val dashUrl: String? = null,
    val videoUrl: String? = null,
    val audioUrl: String? = null,
    val isLive: Boolean = false,
    val userAgent: String = ANDROID_UA
) {
    val hasPlayableStream: Boolean
        get() = !hlsUrl.isNullOrBlank() || !dashUrl.isNullOrBlank() || !videoUrl.isNullOrBlank()

    companion object {
        const val ANDROID_UA = "com.google.android.youtube/20.10.38 (Linux; U; Android 14) gzip"
        const val IOS_UA = "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X)"
        const val VISIONOS_UA = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15"
    }
}

/**
 * Pure-Kotlin YouTube stream extractor (verified HTTP 200 media segments on live & VOD):
 * 1. ANDROID 20.10.38  -> returns HTTP 200 live HLS (.m3u8) + DASH manifests directly!
 * 2. IOS 20.10.4       -> returns HTTP 200 VOD HLS (.m3u8) + 4K/1080p adaptive streams!
 * 3. VISIONOS 0.1      -> backup HTTP 200 VOD HLS (.m3u8)!
 * 4. ANDROID_VR 1.65.10 -> backup adaptive/progressive!
 */
object YouTubeStreamExtractor {

    private val videoIdRegex = Regex(
        """(?:youtube\.com/watch\?[^#\s]*v=|youtu\.be/|youtube\.com/live/|youtube\.com/shorts/|youtube\.com/embed/|holodex\.net/watch/|/watch/)([A-Za-z0-9_-]{11})""",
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
            // 1. ANDROID 20.10.38: Verified HTTP 200 live 1080p HLS (.ts segments) & DASH
            ClientProfile(
                name = "ANDROID",
                version = "20.10.38",
                clientIdHeader = "3",
                deviceMake = null,
                deviceModel = null,
                osName = "Android",
                osVersion = "14",
                androidSdkVersion = 34,
                userAgent = ExtractedYouTubeStream.ANDROID_UA
            ),
            // 2. IOS 20.10.4: Verified HTTP 200 VOD HLS + 4K/1080p adaptive streams
            ClientProfile(
                name = "IOS",
                version = "20.10.4",
                clientIdHeader = "5",
                deviceMake = "Apple",
                deviceModel = "iPhone16,2",
                osName = "iPhone",
                osVersion = "18.3.2.22D82",
                androidSdkVersion = null,
                userAgent = ExtractedYouTubeStream.IOS_UA
            ),
            // 3. VISIONOS 0.1: Backup HTTP 200 VOD HLS
            ClientProfile(
                name = "VISIONOS",
                version = "0.1",
                clientIdHeader = "101",
                deviceMake = null,
                deviceModel = null,
                osName = "visionOS",
                osVersion = "2.0",
                androidSdkVersion = null,
                userAgent = ExtractedYouTubeStream.VISIONOS_UA
            ),
            // 4. ANDROID_VR 1.65.10: Backup adaptive/progressive
            ClientProfile(
                name = "ANDROID_VR",
                version = "1.65.10",
                clientIdHeader = "28",
                deviceMake = "Oculus",
                deviceModel = "Quest 3",
                osName = "Android",
                osVersion = "12L",
                androidSdkVersion = 32,
                userAgent = "com.google.android.apps.youtube.vr.oculus/1.65.10 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip"
            )
        )

        var lastError: Throwable = IllegalStateException("Stream extraction failed")
        var bestFallbackStream: ExtractedYouTubeStream? = null

        for (client in clients) {
            runCatching { queryInnerTube(videoId, client) }
                .onSuccess { stream ->
                    // Prefer native HLS manifest above all else (works seamlessly for Live + VOD + dual audio)
                    if (!stream.hlsUrl.isNullOrBlank()) {
                        return@withContext Result.success(stream)
                    }
                    // DASH manifest is also great for live/VOD in ExoPlayer
                    if (!stream.dashUrl.isNullOrBlank() && bestFallbackStream == null) {
                        bestFallbackStream = stream
                    } else if (stream.hasPlayableStream && bestFallbackStream == null) {
                        bestFallbackStream = stream
                    }
                }
                .onFailure { lastError = it }
        }

        if (bestFallbackStream != null) {
            return@withContext Result.success(bestFallbackStream!!)
        }

        Result.failure(lastError)
    }

    private data class ClientProfile(
        val name: String,
        val version: String,
        val clientIdHeader: String,
        val deviceMake: String?,
        val deviceModel: String?,
        val osName: String,
        val osVersion: String,
        val androidSdkVersion: Int?,
        val userAgent: String
    )

    private fun queryInnerTube(videoId: String, client: ClientProfile): ExtractedYouTubeStream {
        val endpoint = URL("https://www.youtube.com/youtubei/v1/player?prettyPrint=false")
        val conn = (endpoint.openConnection() as HttpURLConnection).apply {
            requestMethod = "POST"
            connectTimeout = 10_000
            readTimeout = 10_000
            doOutput = true
            setRequestProperty("Content-Type", "application/json")
            setRequestProperty("User-Agent", client.userAgent)
            setRequestProperty("Origin", "https://www.youtube.com")
            setRequestProperty("X-YouTube-Client-Name", client.clientIdHeader)
            setRequestProperty("X-YouTube-Client-Version", client.version)
        }

        val body = JSONObject().apply {
            put("videoId", videoId)
            put("contentCheckOk", true)
            put("racyCheckOk", true)
            put("context", JSONObject().apply {
                put("client", JSONObject().apply {
                    put("clientName", client.name)
                    put("clientVersion", client.version)
                    if (client.deviceMake != null) put("deviceMake", client.deviceMake)
                    if (client.deviceModel != null) put("deviceModel", client.deviceModel)
                    put("osName", client.osName)
                    put("osVersion", client.osVersion)
                    if (client.androidSdkVersion != null) {
                        put("androidSdkVersion", client.androidSdkVersion)
                    }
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
                throw IllegalStateException("InnerTube ${client.name} HTTP $code")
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
            val isLive = videoDetails?.optBoolean("isLive", false) == true ||
                videoDetails?.optBoolean("isLiveContent", false) == true

            val streamingData = root.optJSONObject("streamingData")
                ?: throw IllegalStateException("No streamingData returned")

            // 1. Native HLS manifest (best for both Live & VOD)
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

            // 2. Native DASH manifest (supported directly by Media3 DashMediaSource)
            val dashUrl = streamingData.optString("dashManifestUrl").takeIf { it.isNotBlank() }
            if (!dashUrl.isNullOrBlank()) {
                return ExtractedYouTubeStream(
                    videoId = videoId,
                    title = title,
                    dashUrl = dashUrl,
                    isLive = isLive,
                    userAgent = client.userAgent
                )
            }

            // If live and neither HLS nor DASH was provided by this client, let next client try
            if (videoDetails?.optBoolean("isLive", false) == true) {
                throw IllegalStateException("Live stream has no HLS/DASH on ${client.name}")
            }

            // 3. Pick highest resolution VOD adaptive video + highest bitrate audio (up to 4K/1440p/1080p)
            var bestVideoUrl: String? = null
            var bestVideoHeight = -1
            var bestAudioUrl: String? = null
            var bestAudioBitrate = -1

            val adaptive = streamingData.optJSONArray("adaptiveFormats")
            if (adaptive != null) {
                for (i in 0 until adaptive.length()) {
                    val fmt = adaptive.optJSONObject(i) ?: continue
                    val url = fmt.optString("url").takeIf { it.isNotBlank() } ?: continue
                    if (url.contains("noclen=1")) continue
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

            // 4. Fallback to progressive muxed formats
            val formats = streamingData.optJSONArray("formats")
            if (formats != null) {
                for (i in formats.length() - 1 downTo 0) {
                    val fmt = formats.optJSONObject(i) ?: continue
                    val url = fmt.optString("url").takeIf { it.isNotBlank() } ?: continue
                    if (url.contains("noclen=1")) continue
                    return ExtractedYouTubeStream(
                        videoId = videoId,
                        title = title,
                        videoUrl = url,
                        isLive = isLive,
                        userAgent = client.userAgent
                    )
                }
            }

            throw IllegalStateException("No direct stream URLs on ${client.name}")
        } finally {
            conn.disconnect()
        }
    }
}
