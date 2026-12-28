import SwiftUI
import WebKit

struct YouTubeChatPanel: View {
    let slot: StreamSlot?
    @Binding var tabMode: ChatTabMode
    let showCloseButton: Bool
    let onClose: () -> Void
    let onOpenSettings: () -> Void

    @State private var reloadToken = UUID()
    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)

    var body: some View {
        VStack(spacing: 0) {
            // Modern Dark Header Bar
            HStack(spacing: 8) {
                if let slot {
                    Text("#\(slot.id + 1)")
                        .font(.system(size: 10, weight: .bold))
                        .foregroundColor(.black)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(accentCyan)
                        .clipShape(Capsule())
                }

                // Live Chat / Comments segmented toggle
                HStack(spacing: 4) {
                    ForEach(ChatTabMode.allCases, id: \.self) { mode in
                        Button(action: { tabMode = mode }) {
                            Text(mode.rawValue)
                                .font(.system(size: 11, weight: .semibold))
                                .foregroundColor(tabMode == mode ? .black : .white.opacity(0.8))
                                .padding(.horizontal, 9)
                                .padding(.vertical, 4)
                                .background(tabMode == mode ? accentCyan : Color.white.opacity(0.10))
                                .clipShape(Capsule())
                        }
                    }
                }

                Spacer(minLength: 4)

                Button(action: onOpenSettings) {
                    Image(systemName: "person.crop.circle")
                        .font(.system(size: 15))
                        .foregroundColor(.white.opacity(0.85))
                }

                Button(action: { reloadToken = UUID() }) {
                    Image(systemName: "arrow.clockwise")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(.white.opacity(0.85))
                }

                if showCloseButton {
                    Button(action: onClose) {
                        Image(systemName: "xmark")
                            .font(.system(size: 12, weight: .bold))
                            .foregroundColor(.white)
                            .frame(width: 26, height: 26)
                            .background(Color.white.opacity(0.14))
                            .clipShape(Circle())
                    }
                }
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .background(Color(red: 0.08, green: 0.11, blue: 0.16))

            Divider().background(Color.white.opacity(0.12))

            if let videoId = slot?.videoId, !videoId.isEmpty {
                YouTubeChatWebView(
                    videoId: videoId,
                    tabMode: tabMode,
                    reloadToken: reloadToken
                )
            } else {
                VStack(spacing: 10) {
                    Image(systemName: "bubble.left.and.bubble.right")
                        .font(.system(size: 28))
                        .foregroundColor(.white.opacity(0.35))
                    Text("방송을 선택하고 '채팅' 버튼을 누르면\n실시간 채팅과 댓글이 여기에 표시됩니다.")
                        .font(.system(size: 13))
                        .foregroundColor(.white.opacity(0.6))
                        .multilineTextAlignment(.center)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(Color(red: 0.05, green: 0.07, blue: 0.10))
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(Color.white.opacity(0.12), lineWidth: 1)
        )
    }
}

struct YouTubeChatWebView: UIViewRepresentable {
    let videoId: String
    let tabMode: ChatTabMode
    let reloadToken: UUID

    func makeCoordinator() -> Coordinator {
        Coordinator()
    }

    func makeUIView(context: Context) -> WKWebView {
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .default() // Shared Google login cookies!
        config.allowsInlineMediaPlayback = true
        config.preferences.javaScriptCanOpenWindowsAutomatically = true

        let webView = WKWebView(frame: .zero, configuration: config)
        webView.navigationDelegate = context.coordinator
        webView.uiDelegate = context.coordinator
        webView.isOpaque = false
        webView.backgroundColor = UIColor(red: 0.06, green: 0.06, blue: 0.06, alpha: 1)
        webView.customUserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.3 Mobile/15E148 Safari/604.1"
        loadTarget(webView: webView, coordinator: context.coordinator)
        return webView
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {
        let key = "\(videoId)|\(tabMode.rawValue)|\(reloadToken.uuidString)"
        if context.coordinator.lastLoadedKey != key {
            loadTarget(webView: uiView, coordinator: context.coordinator)
        }
    }

    private func loadTarget(webView: WKWebView, coordinator: Coordinator) {
        coordinator.lastLoadedKey = "\(videoId)|\(tabMode.rawValue)|\(reloadToken.uuidString)"
        let urlString: String
        switch tabMode {
        case .liveChat:
            urlString = "https://www.youtube.com/live_chat?is_popout=1&v=\(videoId)&dark_theme=1"
        case .comments:
            urlString = "https://m.youtube.com/watch?v=\(videoId)#comments"
        }
        if let url = URL(string: urlString) {
            webView.load(URLRequest(url: url))
        }
    }

    final class Coordinator: NSObject, WKNavigationDelegate, WKUIDelegate {
        var lastLoadedKey: String = ""

        func webView(
            _ webView: WKWebView,
            createWebViewWith configuration: WKWebViewConfiguration,
            for navigationAction: WKNavigationAction,
            windowFeatures: WKWindowFeatures
        ) -> WKWebView? {
            if let url = navigationAction.request.url, url.scheme == "https" {
                webView.load(URLRequest(url: url))
            }
            return nil
        }

        func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
            // In comments mode, pause any auto-playing mobile YouTube video so it never collides with native audio
            if let url = webView.url?.absoluteString, url.contains("m.youtube.com/watch") {
                let js = """
                (function() {
                    document.querySelectorAll('video').forEach(function(v) {
                        v.muted = true;
                        try { v.pause(); } catch(e) {}
                    });
                })();
                """
                webView.evaluateJavaScript(js, completionHandler: nil)
            }
        }
    }
}
