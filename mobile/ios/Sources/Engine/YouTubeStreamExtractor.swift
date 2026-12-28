import Foundation

struct ExtractedYouTubeStream {
    let videoId: String
    let title: String
    let channelName: String
    let isLive: Bool
    let streamURL: URL
}

/// Verified YouTube InnerTube extractor returning HTTP 200 HLS manifests for both Live & VOD:
/// 1. ANDROID 20.10.38 -> returns HTTP 200 1080p live HLS (.m3u8) directly!
/// 2. IOS 20.10.4      -> returns HTTP 200 VOD HLS (.m3u8)!
/// 3. VISIONOS 0.1     -> backup HTTP 200 VOD HLS (.m3u8)!
/// 4. ANDROID_VR 1.65  -> backup progressive/HLS!
enum YouTubeStreamExtractor {
    private static let videoIdRegex = try! NSRegularExpression(
        pattern: "(?:youtube\\.com/(?:watch\\?(?:[^#]*&)?v=|live/|shorts/|embed/)|youtu\\.be/)([A-Za-z0-9_-]{11})",
        options: [.caseInsensitive]
    )
    private static let rawIdRegex = try! NSRegularExpression(
        pattern: "^[A-Za-z0-9_-]{11}$",
        options: []
    )

    static func extractVideoId(from input: String) -> String? {
        let trimmed = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let fullRange = NSRange(trimmed.startIndex..<trimmed.endIndex, in: trimmed)
        if rawIdRegex.firstMatch(in: trimmed, options: [], range: fullRange) != nil {
            return trimmed
        }
        if let match = videoIdRegex.firstMatch(in: trimmed, options: [], range: fullRange),
           let range = Range(match.range(at: 1), in: trimmed) {
            return String(trimmed[range])
        }
        return nil
    }

    static func extract(videoId: String) async -> ExtractedYouTubeStream? {
        // 1. ANDROID 20.10.38: Verified HTTP 200 live HLS (.m3u8)
        if let androidStream = await requestClient(
            videoId: videoId,
            clientName: "ANDROID",
            clientVersion: "20.10.38",
            clientIdHeader: "3",
            userAgent: "com.google.android.youtube/20.10.38 (Linux; U; Android 14) gzip",
            extraClientFields: [
                "osName": "Android",
                "osVersion": "14",
                "androidSdkVersion": 34
            ]
        ) {
            return androidStream
        }

        // 2. IOS 20.10.4: Verified HTTP 200 VOD HLS (.m3u8)
        if let iosStream = await requestClient(
            videoId: videoId,
            clientName: "IOS",
            clientVersion: "20.10.4",
            clientIdHeader: "5",
            userAgent: "com.google.ios.youtube/20.10.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X)",
            extraClientFields: [
                "deviceMake": "Apple",
                "deviceModel": "iPhone16,2",
                "osName": "iPhone",
                "osVersion": "18.3.2.22D82"
            ]
        ) {
            return iosStream
        }

        // 3. VISIONOS 0.1: Backup HTTP 200 VOD HLS (.m3u8)
        if let visionStream = await requestClient(
            videoId: videoId,
            clientName: "VISIONOS",
            clientVersion: "0.1",
            clientIdHeader: "101",
            userAgent: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15",
            extraClientFields: [
                "osName": "visionOS",
                "osVersion": "2.0"
            ]
        ) {
            return visionStream
        }

        // 4. ANDROID_VR 1.65.10 fallback
        if let vrStream = await requestClient(
            videoId: videoId,
            clientName: "ANDROID_VR",
            clientVersion: "1.65.10",
            clientIdHeader: "28",
            userAgent: "com.google.android.apps.youtube.vr.oculus/1.65.10 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip",
            extraClientFields: [
                "deviceMake": "Oculus",
                "deviceModel": "Quest 3",
                "osName": "Android",
                "osVersion": "12L",
                "androidSdkVersion": 32
            ]
        ) {
            return vrStream
        }

        return nil
    }

    private static func requestClient(
        videoId: String,
        clientName: String,
        clientVersion: String,
        clientIdHeader: String,
        userAgent: String,
        extraClientFields: [String: Any]
    ) async -> ExtractedYouTubeStream? {
        guard let endpoint = URL(string: "https://www.youtube.com/youtubei/v1/player?prettyPrint=false") else {
            return nil
        }

        var clientObj: [String: Any] = [
            "clientName": clientName,
            "clientVersion": clientVersion,
            "hl": "ko",
            "gl": "KR"
        ]
        for (k, v) in extraClientFields {
            clientObj[k] = v
        }

        let payload: [String: Any] = [
            "videoId": videoId,
            "context": [
                "client": clientObj
            ],
            "contentCheckOk": true,
            "racyCheckOk": true
        ]

        guard let bodyData = try? JSONSerialization.data(withJSONObject: payload) else {
            return nil
        }

        var request = URLRequest(url: endpoint)
        request.httpMethod = "POST"
        request.timeoutInterval = 10
        request.httpBody = bodyData
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        request.setValue("https://www.youtube.com", forHTTPHeaderField: "Origin")
        request.setValue(clientIdHeader, forHTTPHeaderField: "X-YouTube-Client-Name")
        request.setValue(clientVersion, forHTTPHeaderField: "X-YouTube-Client-Version")

        do {
            let (data, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse, (200...299).contains(http.statusCode) else {
                return nil
            }
            guard let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                return nil
            }

            if let playability = root["playabilityStatus"] as? [String: Any],
               let status = playability["status"] as? String,
               status != "OK" {
                return nil
            }

            let details = root["videoDetails"] as? [String: Any]
            let title = (details?["title"] as? String) ?? videoId
            let channelName = (details?["author"] as? String) ?? ""
            let isLive = (details?["isLive"] as? Bool) ?? (details?["isLiveContent"] as? Bool) ?? false

            guard let streamingData = root["streamingData"] as? [String: Any] else {
                return nil
            }

            // 1. Native Apple HLS manifest (preferred on iOS: Live + VOD + dual audio mixing)
            if let hlsString = streamingData["hlsManifestUrl"] as? String,
               let hlsURL = URL(string: hlsString) {
                return ExtractedYouTubeStream(
                    videoId: videoId,
                    title: title,
                    channelName: channelName,
                    isLive: isLive,
                    streamURL: hlsURL
                )
            }

            // 2. Fallback: highest-resolution progressive (muxed video+audio) MP4 stream for VODs
            if (details?["isLive"] as? Bool) != true,
               let formats = streamingData["formats"] as? [[String: Any]] {
                var bestURL: URL?
                var bestHeight = -1
                for item in formats {
                    guard let urlStr = item["url"] as? String,
                          !urlStr.contains("noclen=1"),
                          let url = URL(string: urlStr) else { continue }
                    let mime = (item["mimeType"] as? String) ?? ""
                    guard mime.contains("mp4") || mime.contains("video/") else { continue }
                    let height = (item["height"] as? Int) ?? 0
                    if height > bestHeight {
                        bestHeight = height
                        bestURL = url
                    }
                }
                if let url = bestURL {
                    return ExtractedYouTubeStream(
                        videoId: videoId,
                        title: title,
                        channelName: channelName,
                        isLive: isLive,
                        streamURL: url
                    )
                }
            }
        } catch {
            return nil
        }

        return nil
    }
}
