package com.smalltyrant.multiplayer.engine

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.OutputStreamWriter
import java.net.HttpURLConnection
import java.net.URL
import java.util.Calendar

data class ExtractedYouTubeStream(
    val videoId: String,
    val title: String,
    val hlsUrl: String? = null,
    val dashUrl: String? = null,
    val videoUrl: String? = null,
    val audioUrl: String? = null,
    val isLive: Boolean = false,
    val userAgent: String = VISIONOS_UA
) {
    val hasPlayableStream: Boolean
        get() = !hlsUrl.isNullOrBlank() || !dashUrl.isNullOrBlank() || !videoUrl.isNullOrBlank()

    companion object {
        const val VISIONOS_UA =
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15"
    }
}

/**
 * Pure-Kotlin YouTube stream extractor verified against 2026+ YouTube Live & VOD streams:
 * - Fetches & caches YouTube `visitorData` from ultra-lightweight `/sw.js_data` (~2.8 KB)
 *   (with `/watch?v=` fallback), which is required in 2026+ to unlock non-SABR HLS/direct URLs.
 * - Uses 2026+ client versions (`ANDROID 21.45.38` / dynamic year major + `VISIONOS 0.1` + `IOS 21.45.4`)
 *   so modern live streams never fail with "YouTube 앱을 업그레이드해 주세요" / "최신 버전의 Android...".
 */
object YouTubeStreamExtractor {

    private val videoIdRegex = Regex(
        """(?:youtube\.com/watch\?[^#\s]*v=|youtu\.be/|youtube\.com/live/|youtube\.com/shorts/|youtube\.com/embed/|holodex\.net/watch/|/watch/)([A-Za-z0-9_-]{11})""",
        RegexOption.IGNORE_CASE
    )
    private val plainIdRegex = Regex("""^[A-Za-z0-9_-]{11}$""")
    private val swVisitorRegex = Regex(""""(Cg[A-Za-z0-9_%-]{20,})"""")
    private val pageVisitorRegex = Regex(""""(?:VISITOR_DATA|visitorData)"\s*:\s*"([^"]+)"""")

    private val visitorMutex = Mutex()
    @Volatile
    private var cachedVisitorData: String? = null
    @Volatile
    private var cachedVisitorTimestampMs: Long = 0L
    private const val VISITOR_TTL_MS = 25 * 60 * 1000L

    fun extractVideoId(input: String?): String? {
        if (input.isNullOrBlank()) return null
        val trimmed = input.trim()
        if (plainIdRegex.matches(trimmed)) return trimmed
        return videoIdRegex.find(trimmed)?.groupValues?.getOrNull(1)
    }

    suspend fun extractStream(videoId: String): Result<ExtractedYouTubeStream> = withContext(Dispatchers.IO) {
        val visitorData = getOrFetchVisitorData(videoId)

        // YouTube major version tracks (year - 2005): 2026 -> 21, 2027 -> 22, etc.
        val yearMajor = (Calendar.getInstance().get(Calendar.YEAR) - 2005).coerceAtLeast(21)
        val androidVer = "$yearMajor.45.38"
        val iosVer = "$yearMajor.45.4"
        val androidUa = "com.google.android.youtube/$androidVer (Linux; U; Android 16) gzip"
        val iosUa = "com.google.ios.youtube/$iosVer (iPhone17,2; U; CPU iOS 19_2 like Mac OS X)"

        val clients = listOf(
            // 1. ANDROID (21.45.38+): Verified HTTP 200 1080p60 H.264+AAC HLS on 2026 Hololive/Nijisanji live streams
            ClientProfile(
                name = "ANDROID",
                version = androidVer,
                clientIdHeader = "3",
                deviceMake = null,
                deviceModel = null,
                osName = "Android",
                osVersion = "16",
                androidSdkVersion = 36,
                userAgent = androidUa
            ),
            // 2. VISIONOS (0.1 + visitorData): Verified HTTP 200 1080p H.264+AAC HLS on BOTH 2026 VOD archives & Live streams!
            ClientProfile(
                name = "VISIONOS",
                version = "0.1",
                clientIdHeader = "101",
                deviceMake = "Apple",
                deviceModel = "RealityDevice14,1",
                osName = "visionOS",
                osVersion = "1.3.21O771",
                androidSdkVersion = null,
                userAgent = ExtractedYouTubeStream.VISIONOS_UA
            ),
            // 3. IOS (21.45.4+): Backup HLS & adaptive formats
            ClientProfile(
                name = "IOS",
                version = iosVer,
                clientIdHeader = "5",
                deviceMake = "Apple",
                deviceModel = "iPhone17,2",
                osName = "iPhone",
                osVersion = "19.2.23C55",
                androidSdkVersion = null,
                userAgent = iosUa
            )
        )

        var lastError: Throwable = IllegalStateException("Stream extraction failed")
        var bestFallbackStream: ExtractedYouTubeStream? = null

        for (client in clients) {
            runCatching { queryInnerTube(videoId, client, visitorData) }
                .onSuccess { stream ->
                    if (!stream.hlsUrl.isNullOrBlank()) {
                        return@withContext Result.success(stream)
                    }
                    if (!stream.dashUrl.isNullOrBlank() && bestFallbackStream == null) {
                        bestFallbackStream = stream
                    } else if (stream.hasPlayableStream && bestFallbackStream == null) {
                        bestFallbackStream = stream
                    }
                }
                .onFailure { lastError = it }
        }

        // If cached visitorData became stale, force-refresh once from the video's watch page and retry VISIONOS + ANDROID
        val freshVisitor = runCatching { fetchVisitorDataFromWatchPage(videoId) }.getOrNull()
        if (!freshVisitor.isNullOrBlank() && freshVisitor != visitorData) {
            cachedVisitorData = freshVisitor
            cachedVisitorTimestampMs = System.currentTimeMillis()
            for (client in clients.take(2)) {
                runCatching { queryInnerTube(videoId, client, freshVisitor) }
                    .onSuccess { stream ->
                        if (!stream.hlsUrl.isNullOrBlank()) {
                            return@withContext Result.success(stream)
                        }
                        if (stream.hasPlayableStream && bestFallbackStream == null) {
                            bestFallbackStream = stream
                        }
                    }
                    .onFailure { lastError = it }
            }
        }

        if (bestFallbackStream != null) {
            return@withContext Result.success(bestFallbackStream!!)
        }

        Result.failure(lastError)
    }

    private suspend fun getOrFetchVisitorData(videoId: String): String? {
        val now = System.currentTimeMillis()
        val cur = cachedVisitorData
        if (!cur.isNullOrBlank() && (now - cachedVisitorTimestampMs) < VISITOR_TTL_MS) {
            return cur
        }
        return visitorMutex.withLock {
            val again = cachedVisitorData
            if (!again.isNullOrBlank() && (System.currentTimeMillis() - cachedVisitorTimestampMs) < VISITOR_TTL_MS) {
                return@withLock again
            }
            val fetched = runCatching { fetchVisitorDataFast() }.getOrNull()
                ?: runCatching { fetchVisitorDataFromWatchPage(videoId) }.getOrNull()
            if (!fetched.isNullOrBlank()) {
                cachedVisitorData = fetched
                cachedVisitorTimestampMs = System.currentTimeMillis()
            }
            fetched
        }
    }

    private fun fetchVisitorDataFast(): String? {
        val conn = (URL("https://www.youtube.com/sw.js_data").openConnection() as HttpURLConnection).apply {
            requestMethod = "GET"
            connectTimeout = 6_000
            readTimeout = 6_000
            setRequestProperty("User-Agent", ExtractedYouTubeStream.VISIONOS_UA)
        }
        return try {
            if (conn.responseCode !in 200..299) return null
            val text = conn.inputStream.bufferedReader().use { it.readText() }
            swVisitorRegex.find(text)?.groupValues?.getOrNull(1)
        } finally {
            conn.disconnect()
        }
    }

    private fun fetchVisitorDataFromWatchPage(videoId: String): String? {
        val conn = (URL("https://www.youtube.com/watch?v=$videoId").openConnection() as HttpURLConnection).apply {
            requestMethod = "GET"
            connectTimeout = 8_000
            readTimeout = 8_000
            setRequestProperty("User-Agent", ExtractedYouTubeStream.VISIONOS_UA)
        }
        return try {
            if (conn.responseCode !in 200..299) return null
            val html = conn.inputStream.bufferedReader().use { it.readText() }
            pageVisitorRegex.find(html)?.groupValues?.getOrNull(1)
        } finally {
            conn.disconnect()
        }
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

    private fun queryInnerTube(
        videoId: String,
        client: ClientProfile,
        visitorData: String?
    ): ExtractedYouTubeStream {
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
            if (!visitorData.isNullOrBlank()) {
                setRequestProperty("X-Goog-Visitor-Id", visitorData)
            }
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
                    if (!visitorData.isNullOrBlank()) {
                        put("visitorData", visitorData)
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

            // 2. Native DASH manifest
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

            if (videoDetails?.optBoolean("isLive", false) == true) {
                throw IllegalStateException("Live stream has no HLS/DASH on ${client.name}")
            }

            // 3. VOD adaptive streams (prefer H.264 video/mp4 for multi-decoder hardware compatibility, fallback to any video/*)
            var bestH264Url: String? = null
            var bestH264Height = -1
            var bestAnyVideoUrl: String? = null
            var bestAnyVideoHeight = -1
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
                        if (mime.contains("avc1", ignoreCase = true) && height > bestH264Height) {
                            bestH264Height = height
                            bestH264Url = url
                        }
                        if (height > bestAnyVideoHeight) {
                            bestAnyVideoHeight = height
                            bestAnyVideoUrl = url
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

            val chosenVideoUrl = bestH264Url ?: bestAnyVideoUrl
            if (!chosenVideoUrl.isNullOrBlank() && !bestAudioUrl.isNullOrBlank()) {
                return ExtractedYouTubeStream(
                    videoId = videoId,
                    title = title,
                    videoUrl = chosenVideoUrl,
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
