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
    val userAgent: String = IOS_UA
) {
    val hasPlayableStream: Boolean
        get() = !hlsUrl.isNullOrBlank() || !videoUrl.isNullOrBlank()

    companion object {
        const val IOS_UA = "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X)"
        const val SAFARI_MOBILE_UA = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.3 Mobile/15E148 Safari/604.1"
    }
}

/**
 * Pure-Kotlin YouTube stream extractor (no external binary / Python required).
 * 1. InnerTube IOS 20.10.4 client (VOD HLS + 4K/1080p adaptive streams + live metadata)
 * 2. Mobile Safari watch page HLS manifest extractor (reliable HTTP 200 live HLS .m3u8)
 * 3. InnerTube ANDROID_VR 1.65.10 client fallback
 */
object YouTubeStreamExtractor {

    private val videoIdRegex = Regex(
        """(?:youtube\.com/watch\?[^#\s]*v=|youtu\.be/|youtube\.com/live/|youtube\.com/shorts/|youtube\.com/embed/|holodex\.net/watch/|/watch/)([A-Za-z0-9_-]{11})""",
        RegexOption.IGNORE_CASE
    )
    private val plainIdRegex = Regex("""^[A-Za-z0-9_-]{11}$""")
    private val hlsManifestRegex = Regex("""hlsManifestUrl\\?":\\?"(https:[^"\\]+)""")
    private val titleMetaRegex = Regex("\"title\"\\s*:\\s*\"([^\"\\\\]{1,200})\"")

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
                version = "20.10.4",
                clientIdHeader = "5",
                deviceMake = "Apple",
                deviceModel = "iPhone16,2",
                osName = "iPhone",
                osVersion = "18.3.2.22D82",
                androidSdkVersion = null,
                userAgent = ExtractedYouTubeStream.IOS_UA
            ),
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
        var fallbackTitle: String? = null
        var fallbackIsLive = false
        var bestVodAdaptive: ExtractedYouTubeStream? = null

        for (client in clients) {
            runCatching { queryInnerTube(videoId, client) }
                .onSuccess { stream ->
                    if (fallbackTitle == null && stream.title != videoId) {
                        fallbackTitle = stream.title
                    }
                    if (stream.isLive) {
                        fallbackIsLive = true
                    }
                    // Immediate win if HLS manifest is returned!
                    if (!stream.hlsUrl.isNullOrBlank()) {
                        return@withContext Result.success(stream)
                    }
                    // For live streams without HLS, fetch the mobile Safari live HLS manifest immediately
                    if (stream.isLive) {
                        val liveHls = runCatching { fetchMobileSafariHls(videoId, stream.title) }.getOrNull()
                        if (liveHls != null && liveHls.hasPlayableStream) {
                            return@withContext Result.success(liveHls)
                        }
                    } else if (stream.hasPlayableStream && bestVodAdaptive == null) {
                        bestVodAdaptive = stream
                    }
                }
                .onFailure { lastError = it }
        }

        // If InnerTube returned a VOD adaptive/progressive stream, return it now
        if (bestVodAdaptive != null) {
            return@withContext Result.success(bestVodAdaptive!!)
        }

        // Final native attempt: fetch live HLS manifest directly from m.youtube.com with Safari UA
        runCatching { fetchMobileSafariHls(videoId, fallbackTitle ?: videoId) }
            .onSuccess { liveHls ->
                if (liveHls.hasPlayableStream) {
                    return@withContext Result.success(liveHls.copy(isLive = fallbackIsLive || liveHls.isLive))
                }
            }
            .onFailure { lastError = it }

        Result.failure(lastError)
    }

    private data class ClientProfile(
        val name: String,
        val version: String,
        val clientIdHeader: String,
        val deviceMake: String,
        val deviceModel: String,
        val osName: String,
        val osVersion: String,
        val androidSdkVersion: Int?,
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
                    put("deviceMake", client.deviceMake)
                    put("deviceModel", client.deviceModel)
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

            // For active live streams without HLS, return metadata so caller immediately grabs Safari Live HLS
            if (videoDetails?.optBoolean("isLive", false) == true) {
                return ExtractedYouTubeStream(
                    videoId = videoId,
                    title = title,
                    isLive = true,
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
                    // Skip unplayable live chunk URLs that require DASH/SABR segment sequencing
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

            // Fallback to progressive muxed formats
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

            throw IllegalStateException("No direct stream URLs available")
        } finally {
            conn.disconnect()
        }
    }

    /**
     * Fetches the native adaptive HLS live playlist (.m3u8) directly from m.youtube.com
     * using an iPhone Safari User-Agent. Works reliably on live YouTube streams without login.
     */
    private fun fetchMobileSafariHls(videoId: String, titleHint: String): ExtractedYouTubeStream {
        val url = URL("https://m.youtube.com/watch?v=$videoId")
        val conn = (url.openConnection() as HttpURLConnection).apply {
            requestMethod = "GET"
            connectTimeout = 12_000
            readTimeout = 12_000
            instanceFollowRedirects = true
            setRequestProperty("User-Agent", ExtractedYouTubeStream.SAFARI_MOBILE_UA)
            setRequestProperty("Accept-Language", "ko-KR,ko;q=0.9,en-US;q=0.8")
        }

        try {
            val code = conn.responseCode
            if (code !in 200..299) {
                throw IllegalStateException("m.youtube HTTP $code")
            }
            val html = conn.inputStream.bufferedReader().use { it.readText() }
            val match = hlsManifestRegex.find(html)
                ?: throw IllegalStateException("No HLS manifest in mobile watch page")
            val rawHls = match.groupValues[1]
                .replace("\\u0026", "&")
                .replace("\\/", "/")
                .replace("\\\\", "\\")

            val title = titleHint.takeIf { it.isNotBlank() && it != videoId }
                ?: titleMetaRegex.find(html)?.groupValues?.getOrNull(1)?.takeIf { it.isNotBlank() }
                ?: videoId

            return ExtractedYouTubeStream(
                videoId = videoId,
                title = title,
                hlsUrl = rawHls,
                isLive = true,
                userAgent = ExtractedYouTubeStream.SAFARI_MOBILE_UA
            )
        } finally {
            conn.disconnect()
        }
    }
}
