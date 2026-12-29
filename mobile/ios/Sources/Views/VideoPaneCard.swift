import SwiftUI
import AVFoundation
import WebKit

struct VideoPaneCard: View {
    let slot: StreamSlot
    let player: AVPlayer?
    let isSolo: Bool
    let isChatTarget: Bool
    let showChatBadge: Bool
    let onOpenPicker: () -> Void
    let onOpenChat: () -> Void
    let onToggleMute: () -> Void
    let onToggleSolo: () -> Void
    let onTogglePlayPause: () -> Void
    let onVolumeChange: (Float) -> Void
    let onRetryNative: () -> Void
    let onClearSlot: () -> Void

    @State private var showControls = true
    @State private var showVolumeSlider = false

    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)
    private let cardBg = Color(red: 0.08, green: 0.11, blue: 0.16)

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(cardBg)

            switch slot.mode {
            case .empty:
                emptyStateView

            case .loading:
                loadingStateView

            case .nativeAvPlayer:
                if let avPlayer = player {
                    AVPlayerSurfaceView(player: avPlayer)
                        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                        .contentShape(Rectangle())
                        .onTapGesture {
                            withAnimation(.easeInOut(duration: 0.18)) {
                                showControls.toggle()
                                if !showControls { showVolumeSlider = false }
                            }
                        }
                }
                if showControls {
                    controlsOverlay
                } else {
                    // Always-accessible 1-tap slim Chat pill when overlay is hidden
                    VStack {
                        HStack {
                            if !slot.qualityBadge.isEmpty {
                                Text(slot.qualityBadge)
                                    .font(.system(size: 9, weight: .heavy))
                                    .foregroundColor(accentCyan)
                                    .padding(.horizontal, 6)
                                    .padding(.vertical, 3)
                                    .background(Color.black.opacity(0.60))
                                    .clipShape(Capsule())
                            }
                            Spacer()
                            Button(action: onOpenChat) {
                                HStack(spacing: 4) {
                                    Image(systemName: "bubble.left.and.bubble.right.fill")
                                        .font(.system(size: 10, weight: .semibold))
                                    Text("채팅")
                                        .font(.system(size: 11, weight: .bold))
                                }
                                .foregroundColor(isChatTarget ? .black : .white)
                                .padding(.horizontal, 10)
                                .padding(.vertical, 5)
                                .background(isChatTarget ? accentCyan : Color.black.opacity(0.62))
                                .clipShape(Capsule())
                            }
                        }
                        .padding(8)
                        Spacer()
                    }
                }

            case .webViewFallback:
                if let vid = slot.videoId {
                    YouTubeEmbedWebView(videoId: vid)
                        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                }
                controlsOverlay

            case .error:
                errorStateView
            }
        }
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(
                    isChatTarget ? accentCyan.opacity(0.95) : Color.white.opacity(0.10),
                    lineWidth: isChatTarget ? 1.8 : 1.0
                )
        )
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
    }

    private var emptyStateView: some View {
        VStack(spacing: 12) {
            ZStack {
                Circle()
                    .fill(accentCyan.opacity(0.14))
                    .frame(width: 52, height: 52)
                Image(systemName: "play.tv.fill")
                    .font(.system(size: 22, weight: .semibold))
                    .foregroundColor(accentCyan)
            }

            Text("슬롯 #\(slot.id + 1)")
                .font(.system(size: 13, weight: .semibold))
                .foregroundColor(.white.opacity(0.75))

            Button(action: onOpenPicker) {
                HStack(spacing: 6) {
                    Image(systemName: "sparkles.tv")
                        .font(.system(size: 12, weight: .semibold))
                    Text("방송목록 / YouTube")
                        .font(.system(size: 12, weight: .semibold))
                        .lineLimit(1)
                        .minimumScaleFactor(0.78)
                }
                .foregroundColor(.black)
                .padding(.horizontal, 13)
                .padding(.vertical, 8)
                .background(accentCyan)
                .clipShape(Capsule())
            }
        }
        .padding(16)
    }

    private var loadingStateView: some View {
        VStack(spacing: 10) {
            ProgressView()
                .tint(accentCyan)
                .scaleEffect(1.1)
            Text("스트림 연결 중...")
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.white.opacity(0.8))
        }
    }

    private var errorStateView: some View {
        VStack(spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.system(size: 24))
                .foregroundColor(.orange)
            Text(slot.errorMessage ?? "재생 오류")
                .font(.system(size: 12))
                .foregroundColor(.white.opacity(0.85))
                .multilineTextAlignment(.center)
                .padding(.horizontal, 12)
            HStack(spacing: 8) {
                Button("재시도", action: onRetryNative)
                    .font(.system(size: 12, weight: .semibold))
                    .padding(.horizontal, 12)
                    .padding(.vertical, 6)
                    .background(accentCyan)
                    .foregroundColor(.black)
                    .clipShape(Capsule())
                Button("방송목록", action: onOpenPicker)
                    .font(.system(size: 12, weight: .semibold))
                    .padding(.horizontal, 12)
                    .padding(.vertical, 6)
                    .background(Color.white.opacity(0.14))
                    .foregroundColor(.white)
                    .clipShape(Capsule())
            }
        }
        .padding(12)
    }

    private var controlsOverlay: some View {
        VStack(spacing: 0) {
            // Top bar: title + badges + quick actions
            HStack(spacing: 6) {
                Text("#\(slot.id + 1)")
                    .font(.system(size: 10, weight: .bold))
                    .foregroundColor(.black)
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(isChatTarget ? accentCyan : Color.white.opacity(0.82))
                    .clipShape(Capsule())

                if !slot.qualityBadge.isEmpty && slot.mode == .nativeAvPlayer {
                    Text(slot.qualityBadge)
                        .font(.system(size: 9, weight: .heavy))
                        .foregroundColor(accentCyan)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.black.opacity(0.65))
                        .overlay(Capsule().stroke(accentCyan.opacity(0.6), lineWidth: 0.8))
                        .clipShape(Capsule())
                }

                if slot.mode == .webViewFallback {
                    Text("WEB")
                        .font(.system(size: 9, weight: .bold))
                        .foregroundColor(.black)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 2)
                        .background(Color.orange)
                        .clipShape(Capsule())
                }

                Text(slot.title.isEmpty ? (slot.videoId ?? "") : slot.title)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(.white)
                    .lineLimit(1)

                Spacer(minLength: 4)

                Button(action: onOpenPicker) {
                    Image(systemName: "list.bullet.rectangle")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundColor(.white)
                        .padding(6)
                        .background(Color.black.opacity(0.55))
                        .clipShape(Circle())
                }

                Button(action: onClearSlot) {
                    Image(systemName: "xmark")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundColor(.white.opacity(0.9))
                        .padding(6)
                        .background(Color.black.opacity(0.55))
                        .clipShape(Circle())
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 6)
            .background(
                LinearGradient(
                    colors: [Color.black.opacity(0.75), Color.clear],
                    startPoint: .top,
                    endPoint: .bottom
                )
            )

            Spacer()

            // Optional floating volume slider
            if showVolumeSlider && slot.mode == .nativeAvPlayer {
                HStack(spacing: 8) {
                    Image(systemName: slot.isMuted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                        .font(.system(size: 11))
                        .foregroundColor(accentCyan)
                    Slider(
                        value: Binding(
                            get: { Double(slot.volume) },
                            set: { onVolumeChange(Float($0)) }
                        ),
                        in: 0...1
                    )
                    .tint(accentCyan)
                    Text("\(Int(slot.volume * 100))%")
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundColor(.white)
                        .frame(width: 34, alignment: .trailing)
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 4)
                .background(Color.black.opacity(0.72))
                .clipShape(Capsule())
                .padding(.horizontal, 10)
                .padding(.bottom, 4)
            }

            // Bottom floating pill controls: Play/Pause, Mute, Volume, Solo, Chat button
            HStack(spacing: 6) {
                if slot.mode == .nativeAvPlayer {
                    Button(action: onTogglePlayPause) {
                        Image(systemName: slot.isPaused ? "play.fill" : "pause.fill")
                            .font(.system(size: 12, weight: .bold))
                            .foregroundColor(.white)
                            .frame(width: 28, height: 28)
                            .background(Color.white.opacity(0.14))
                            .clipShape(Circle())
                    }

                    Button(action: onToggleMute) {
                        Image(systemName: slot.isMuted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                            .font(.system(size: 11, weight: .bold))
                            .foregroundColor(slot.isMuted ? .red : .white)
                            .frame(width: 28, height: 28)
                            .background(Color.white.opacity(0.14))
                            .clipShape(Circle())
                    }

                    Button(action: {
                        withAnimation(.easeInOut(duration: 0.15)) {
                            showVolumeSlider.toggle()
                        }
                    }) {
                        Image(systemName: "slider.horizontal.3")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundColor(showVolumeSlider ? accentCyan : .white)
                            .frame(width: 28, height: 28)
                            .background(Color.white.opacity(0.14))
                            .clipShape(Circle())
                    }

                    Button(action: onToggleSolo) {
                        Text("SOLO")
                            .font(.system(size: 10, weight: .heavy))
                            .foregroundColor(isSolo ? .black : .white)
                            .padding(.horizontal, 8)
                            .frame(height: 26)
                            .background(isSolo ? Color.yellow : Color.white.opacity(0.14))
                            .clipShape(Capsule())
                    }
                } else if slot.mode == .webViewFallback {
                    Button(action: onRetryNative) {
                        Text("네이티브 재시도")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundColor(.white)
                            .padding(.horizontal, 8)
                            .frame(height: 26)
                            .background(Color.white.opacity(0.16))
                            .clipShape(Capsule())
                    }
                }

                Spacer(minLength: 4)

                // Prominent Chat button requested by user
                Button(action: onOpenChat) {
                    HStack(spacing: 4) {
                        Image(systemName: "bubble.left.and.bubble.right.fill")
                            .font(.system(size: 11, weight: .semibold))
                        Text(showChatBadge && isChatTarget ? "채팅 중" : "채팅")
                            .font(.system(size: 11, weight: .bold))
                            .lineLimit(1)
                            .minimumScaleFactor(0.8)
                    }
                    .foregroundColor(isChatTarget ? .black : .white)
                    .padding(.horizontal, 10)
                    .frame(height: 28)
                    .background(isChatTarget ? accentCyan : Color.blue.opacity(0.85))
                    .clipShape(Capsule())
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 7)
            .background(
                LinearGradient(
                    colors: [Color.clear, Color.black.opacity(0.82)],
                    startPoint: .top,
                    endPoint: .bottom
                )
            )
        }
    }
}

/// Pure AVPlayerLayer UIViewRepresentable.
/// IMPORTANT: dismantleUIView detaches ONLY the visual layer (`playerLayer.player = nil`)
/// and NEVER calls `player.pause()` so audio continues uninterrupted when hidden/swapped.
struct AVPlayerSurfaceView: UIViewRepresentable {
    let player: AVPlayer

    func makeUIView(context: Context) -> PlayerContainerUIView {
        let view = PlayerContainerUIView()
        view.backgroundColor = .black
        view.contentScaleFactor = UIScreen.main.scale
        view.playerLayer.contentsScale = UIScreen.main.scale
        view.playerLayer.videoGravity = .resizeAspect
        view.playerLayer.player = player
        return view
    }

    func updateUIView(_ uiView: PlayerContainerUIView, context: Context) {
        if uiView.playerLayer.player !== player {
            uiView.playerLayer.player = player
        }
    }

    static func dismantleUIView(_ uiView: PlayerContainerUIView, coordinator: ()) {
        uiView.playerLayer.player = nil
    }
}

final class PlayerContainerUIView: UIView {
    override class var layerClass: AnyClass { AVPlayerLayer.self }
    var playerLayer: AVPlayerLayer { layer as! AVPlayerLayer }
}

/// Official YouTube Embed fallback WKWebView (used only when native extraction fails).
/// Uses loadHTMLString with an app-identity baseURL and strict-origin-when-cross-origin
/// referrerpolicy to prevent YouTube Error 153 ("Video player configuration error").
struct YouTubeEmbedWebView: UIViewRepresentable {
    let videoId: String

    func makeCoordinator() -> Coordinator {
        Coordinator()
    }

    func makeUIView(context: Context) -> WKWebView {
        let config = WKWebViewConfiguration()
        config.allowsInlineMediaPlayback = true
        config.mediaTypesRequiringUserActionForPlayback = []
        config.websiteDataStore = .default()
        let webView = WKWebView(frame: .zero, configuration: config)
        webView.isOpaque = false
        webView.backgroundColor = .black
        webView.scrollView.isScrollEnabled = false
        webView.customUserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.3 Mobile/15E148 Safari/604.1"
        loadEmbed(webView: webView, coordinator: context.coordinator, videoId: videoId)
        return webView
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {
        if context.coordinator.loadedVideoId != videoId {
            loadEmbed(webView: uiView, coordinator: context.coordinator, videoId: videoId)
        }
    }

    private func loadEmbed(webView: WKWebView, coordinator: Coordinator, videoId: String) {
        coordinator.loadedVideoId = videoId
        let appOrigin = "https://com.smalltyrant.multiplayer"
        let embedSrc = "https://www.youtube-nocookie.com/embed/\(videoId)?playsinline=1&autoplay=1&rel=0&modestbranding=1&enablejsapi=1&origin=\(appOrigin)"
        let html = """
        <!DOCTYPE html>
        <html>
        <head>
          <meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no">
          <meta name="referrer" content="strict-origin-when-cross-origin">
          <style>
            html, body { margin: 0; padding: 0; width: 100%; height: 100%; background: #000; overflow: hidden; }
            iframe { position: fixed; inset: 0; width: 100%; height: 100%; border: 0; }
          </style>
        </head>
        <body>
          <iframe
            src="\(embedSrc)"
            referrerpolicy="strict-origin-when-cross-origin"
            allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share; fullscreen"
            allowfullscreen>
          </iframe>
        </body>
        </html>
        """
        webView.loadHTMLString(html, baseURL: URL(string: appOrigin))
    }

    final class Coordinator {
        var loadedVideoId: String = ""
    }
}
