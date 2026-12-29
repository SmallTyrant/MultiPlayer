import Foundation

enum MobileFormFactor: Equatable {
    case barPhone
    case tabletOrFold

    var maxPanes: Int {
        switch self {
        case .barPhone: return 2
        case .tabletOrFold: return 4
        }
    }
}

enum PanePlaybackMode: Equatable {
    case empty
    case loading
    case nativeAvPlayer
    case webViewFallback
    case error
}

enum ChatTabMode: String, CaseIterable, Equatable {
    case liveChat = "실시간 채팅"
    case comments = "댓글"
}

enum HolodexOrg: String, CaseIterable, Equatable {
    case hololive = "Hololive"
    case nijisanji = "Nijisanji"

    var displayName: String {
        switch self {
        case .hololive: return "Holodex"
        case .nijisanji: return "Nijidex"
        }
    }

    var homeURL: String {
        switch self {
        case .hololive: return "https://holodex.net/home?org=Hololive"
        case .nijisanji: return "https://holodex.net/home?org=Nijisanji"
        }
    }
}

struct StreamSlot: Identifiable, Equatable {
    let id: Int
    var videoId: String? = nil
    var title: String = ""
    var channelName: String = ""
    var isLive: Bool = true
    var mode: PanePlaybackMode = .empty
    var volume: Float = 1.0
    var isMuted: Bool = false
    var isPaused: Bool = false
    var qualityBadge: String = ""
    var errorMessage: String? = nil

    var hasVideo: Bool {
        guard let vid = videoId else { return false }
        return !vid.isEmpty
    }
}
