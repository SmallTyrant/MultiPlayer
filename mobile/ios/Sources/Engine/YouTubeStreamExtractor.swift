import Foundation

struct ExtractedYouTubeStream {
    let videoId: String
    let title: String
    let channelName: String
    let isLive: Bool
    let streamURL: URL
}

enum YouTubeStreamExtractor {
    private static let safariMobileUA = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.3 Mobile/15E148 Safari/604.1"

    private static let videoIdRegex = try! NSRegularExpression(
        pattern: "(?:youtube\\.com/(?:watch\\?(?:[^#]*&)?v=|live/|shorts/|embed/)|youtu\\.be/)([A-Za-z0-9_-]{11})",
        options: [.caseInsensitive]
    )
    private static let rawIdRegex = try! NSRegularExpression(
        pattern: "^[A-Za-z0-9_-]{11}$",
        options: []
    )
    private static let mobileHlsRegex = try! NSRegularExpression(
        pattern: "hlsManifestUrl\\\\?\":\\\\?\"(https:[^\"\\\\]+)",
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
        var metaTitle = videoId
        var metaChannel = ""
        var metaIsLive = false

        // 1. InnerTube IOS 20.10.4 (returns native HLS for VODs + live metadata)
        let iosOutcome = await requestClient(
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
        )
        if let stream = iosOutcome.stream {
            return stream
        }
        if let title = iosOutcome.title { metaTitle = title }
        if let channel = iosOutcome.channel { metaChannel = channel }
        if iosOutcome.isLive { metaIsLive = true }

        // 2. Mobile Safari watch page HLS manifest (reliable HTTP 200 adaptive HLS for live streams!)
        if let liveHls = await fetchMobileSafariHls(
            videoId: videoId,
            titleHint: metaTitle,
            channelHint: metaChannel
        ) {
            return liveHls
        }

        // 3. InnerTube ANDROID_VR 1.65.10 fallback (progressive/HLS)
        let vrOutcome = await requestClient(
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
        )
        if let stream = vrOutcome.stream {
            return stream
        }

        return nil
    }

    private struct ClientOutcome {
        let stream: ExtractedYouTubeStream?
        let title: String?
        let channel: String?
        let isLive: Bool
    }

    private static func requestClient(
        videoId: String,
        clientName: String,
        clientVersion: String,
        clientIdHeader: String,
        userAgent: String,
        extraClientFields: [String: Any]
    ) async -> ClientOutcome {
        guard let endpoint = URL(string: "https://www.youtube.com/youtubei/v1/player?prettyPrint=false") else {
            return ClientOutcome(stream: nil, title: nil, channel: nil, isLive: false)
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
            return ClientOutcome(stream: nil, title: nil, channel: nil, isLive: false)
        }

        var request = URLRequest(url: endpoint)
        request.httpMethod = "POST"
        request.timeoutInterval = 12
        request.httpBody = bodyData
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        request.setValue("https://www.youtube.com", forHTTPHeaderField: "Origin")
        request.setValue(clientIdHeader, forHTTPHeaderField: "X-YouTube-Client-Name")
        request.setValue(clientVersion, forHTTPHeaderField: "X-YouTube-Client-Version")

        do {
            let (data, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse, (200...299).contains(http.statusCode) else {
                return ClientOutcome(stream: nil, title: nil, channel: nil, isLive: false)
            }
            guard let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                return ClientOutcome(stream: nil, title: nil, channel: nil, isLive: false)
            }

            if let playability = root["playabilityStatus"] as? [String: Any],
               let status = playability["status"] as? String,
               status != "OK" {
                return ClientOutcome(stream: nil, title: nil, channel: nil, isLive: false)
            }

            let details = root["videoDetails"] as? [String: Any]
            let title = (details?["title"] as? String) ?? videoId
            let channelName = (details?["author"] as? String) ?? ""
            let isLive = (details?["isLive"] as? Bool) ?? (details?["isLiveContent"] as? Bool) ?? false

            guard let streamingData = root["streamingData"] as? [String: Any] else {
                return ClientOutcome(stream: nil, title: title, channel: channelName, isLive: isLive)
            }

            if let hlsString = streamingData["hlsManifestUrl"] as? String,
               let hlsURL = URL(string: hlsString) {
                return ClientOutcome(
                    stream: ExtractedYouTubeStream(
                        videoId: videoId,
                        title: title,
                        channelName: channelName,
                        isLive: isLive,
                        streamURL: hlsURL
                    ),
                    title: title,
                    channel: channelName,
                    isLive: isLive
                )
            }

            if let formats = streamingData["formats"] as? [[String: Any]] {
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
                    return ClientOutcome(
                        stream: ExtractedYouTubeStream(
                            videoId: videoId,
                            title: title,
                            channelName: channelName,
                            isLive: isLive,
                            streamURL: url
                        ),
                        title: title,
                        channel: channelName,
                        isLive: isLive
                    )
                }
            }

            return ClientOutcome(stream: nil, title: title, channel: channelName, isLive: isLive)
        } catch {
            return ClientOutcome(stream: nil, title: nil, channel: nil, isLive: false)
        }
    }

    private static func fetchMobileSafariHls(
        videoId: String,
        titleHint: String,
        channelHint: String
    ) async -> ExtractedYouTubeStream? {
        guard let url = URL(string: "https://m.youtube.com/watch?v=\(videoId)") else { return nil }
        var req = URLRequest(url: url)
        req.timeoutInterval = 12
        req.setValue(safariMobileUA, forHTTPHeaderField: "User-Agent")
        req.setValue("ko-KR,ko;q=0.9,en-US;q=0.8", forHTTPHeaderField: "Accept-Language")

        do {
            let (data, response) = try await URLSession.shared.data(for: req)
            guard let http = response as? HTTPURLResponse, (200...299).contains(http.statusCode),
                  let html = String(data: data, encoding: .utf8) else {
                return nil
            }
            let fullRange = NSRange(html.startIndex..<html.endIndex, in: html)
            guard let match = mobileHlsRegex.firstMatch(in: html, options: [], range: fullRange),
                  let range = Range(match.range(at: 1), in: html) else {
                return nil
            }
            let unescaped = String(html[range])
                .replacingOccurrences(of: "\\u0026", with: "&")
                .replacingOccurrences(of: "\\/", with: "/")
                .replacingOccurrences(of: "\\\\", with: "\\")
            guard let hlsURL = URL(string: unescaped) else { return nil }

            return ExtractedYouTubeStream(
                videoId: videoId,
                title: titleHint,
                channelName: channelHint,
                isLive: true,
                streamURL: hlsURL
            )
        } catch {
            return nil
        }
    }
}
