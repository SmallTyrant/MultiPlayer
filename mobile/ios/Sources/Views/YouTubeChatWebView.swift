import SwiftUI
import WebKit
import UIKit

/// Keeps up to 3 warm WKWebView instances cached in memory so moving the Chat panel
/// between an empty grid slot and the right-docked panel (or switching streams) is instant
/// without reloading or losing typed input!
@MainActor
final class ChatWebViewCache {
    static let shared = ChatWebViewCache()

    private struct Entry {
        let key: String
        let webView: WKWebView
        let delegate: NavigationCoordinator
    }

    private var entries: [Entry] = []
    private let maxEntries = 3

    private static let mobileSafariUA =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.3 Mobile/15E148 Safari/604.1"

    /// Injects a responsive mobile `<meta name="viewport">` (YouTube's `/live_chat` omits viewport meta,
    /// which otherwise causes iPad WKWebView to lay out at 980px and shrink chat text to ~4pt!)
    /// AND applies live user-adjustable font sizing (`window.__mpSetChatFontPx`).
    private static func makeReadabilityScript(initialFontPx: Int) -> String {
        """
        (function() {
            window.__mpChatFontPx = window.__mpChatFontPx || \(initialFontPx);

            function ensureViewportAndStyle() {
                var head = document.head || document.documentElement;
                if (!head) return;

                var vp = document.querySelector('meta[name="viewport"]');
                if (!vp) {
                    vp = document.createElement('meta');
                    vp.name = 'viewport';
                    head.appendChild(vp);
                }
                var desiredVp = 'width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no';
                if (vp.getAttribute('content') !== desiredVp) {
                    vp.setAttribute('content', desiredVp);
                }

                var style = document.getElementById('mp-ios-chat-readability');
                if (!style) {
                    style = document.createElement('style');
                    style.id = 'mp-ios-chat-readability';
                    head.appendChild(style);
                }
                var px = window.__mpChatFontPx || 16;
                var authorPx = Math.max(12, px - 1);
                var inputPx = Math.max(16, px); // >=16px also prevents iOS Safari auto-zoom on input focus!
                var css = ''
                    + 'html, body, yt-live-chat-app, yt-live-chat-renderer {'
                    + '  min-width: 0 !important; width: 100% !important; max-width: 100vw !important;'
                    + '  overflow-x: hidden !important; -webkit-text-size-adjust: 100% !important;'
                    + '}'
                    + 'yt-live-chat-text-message-renderer,'
                    + 'yt-live-chat-paid-message-renderer,'
                    + 'yt-live-chat-membership-item-renderer,'
                    + 'yt-live-chat-legacy-paid-message-renderer {'
                    + '  font-size: ' + px + 'px !important; line-height: 1.42 !important; padding-top: 5px !important; padding-bottom: 5px !important;'
                    + '}'
                    + 'yt-live-chat-text-message-renderer #message,'
                    + 'yt-live-chat-paid-message-renderer #message {'
                    + '  font-size: ' + px + 'px !important; line-height: 1.42 !important;'
                    + '}'
                    + 'yt-live-chat-author-chip #author-name,'
                    + '#author-name {'
                    + '  font-size: ' + authorPx + 'px !important; line-height: 1.35 !important;'
                    + '}'
                    + 'yt-live-chat-text-message-renderer #author-photo,'
                    + 'yt-img-shadow#author-photo {'
                    + '  width: ' + Math.max(22, px + 6) + 'px !important; height: ' + Math.max(22, px + 6) + 'px !important;'
                    + '}'
                    + 'yt-live-chat-text-input-field-renderer #input,'
                    + 'yt-live-chat-message-input-renderer,'
                    + 'input, textarea {'
                    + '  font-size: ' + inputPx + 'px !important;'
                    + '}'
                    + '.ytm-comment-renderer, .comment-content, ytm-comment-simplebox-renderer {'
                    + '  font-size: ' + px + 'px !important; line-height: 1.42 !important;'
                    + '}';
                if (style.textContent !== css) {
                    style.textContent = css;
                }
            }

            window.__mpSetChatFontPx = function(px) {
                window.__mpChatFontPx = px;
                ensureViewportAndStyle();
            };

            if (document.documentElement) {
                ensureViewportAndStyle();
            }
            document.addEventListener('DOMContentLoaded', ensureViewportAndStyle);
            window.addEventListener('load', ensureViewportAndStyle);
            setInterval(ensureViewportAndStyle, 1200);
        })();
        """
    }

    func obtainWebView(videoId: String, tabMode: ChatTabMode, fontPx: Int) -> WKWebView {
        let key = "\(videoId)|\(tabMode.rawValue)"
        if let idx = entries.firstIndex(where: { $0.key == key }) {
            let entry = entries.remove(at: idx)
            entries.append(entry)
            entry.webView.removeFromSuperview()
            applyFontSize(fontPx, to: entry.webView)
            return entry.webView
        }

        while entries.count >= maxEntries {
            let evicted = entries.removeFirst()
            evicted.webView.removeFromSuperview()
            evicted.webView.stopLoading()
        }

        let controller = WKUserContentController()
        let scriptSource = Self.makeReadabilityScript(initialFontPx: fontPx)
        controller.addUserScript(WKUserScript(source: scriptSource, injectionTime: .atDocumentStart, forMainFrameOnly: false))
        controller.addUserScript(WKUserScript(source: scriptSource, injectionTime: .atDocumentEnd, forMainFrameOnly: false))

        let config = WKWebViewConfiguration()
        config.userContentController = controller
        config.websiteDataStore = .default() // Shared Google login cookies!
        config.allowsInlineMediaPlayback = true
        config.preferences.javaScriptCanOpenWindowsAutomatically = true

        // CRITICAL FOR iPAD: iPadOS defaults WKWebView preferredContentMode to .desktop (980px virtual width),
        // which shrinks YouTube live_chat by ~0.32x into microscopic text. Forcing .mobile lays out 1:1!
        let pagePrefs = WKWebpagePreferences()
        pagePrefs.preferredContentMode = .mobile
        config.defaultWebpagePreferences = pagePrefs

        let coordinator = NavigationCoordinator(fontPx: fontPx)
        let webView = WKWebView(frame: .zero, configuration: config)
        webView.navigationDelegate = coordinator
        webView.uiDelegate = coordinator
        webView.isOpaque = false
        webView.backgroundColor = UIColor(red: 0.06, green: 0.07, blue: 0.09, alpha: 1)
        webView.scrollView.backgroundColor = UIColor(red: 0.06, green: 0.07, blue: 0.09, alpha: 1)
        webView.customUserAgent = Self.mobileSafariUA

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

        entries.append(Entry(key: key, webView: webView, delegate: coordinator))
        return webView
    }

    func reload(videoId: String, tabMode: ChatTabMode) {
        let key = "\(videoId)|\(tabMode.rawValue)"
        if let entry = entries.first(where: { $0.key == key }) {
            entry.webView.reload()
        }
    }

    func applyFontSizeToAll(_ fontPx: Int) {
        for entry in entries {
            entry.delegate.fontPx = fontPx
            applyFontSize(fontPx, to: entry.webView)
        }
    }

    private func applyFontSize(_ fontPx: Int, to webView: WKWebView) {
        webView.evaluateJavaScript("if (window.__mpSetChatFontPx) { window.__mpSetChatFontPx(\(fontPx)); }", completionHandler: nil)
    }

    final class NavigationCoordinator: NSObject, WKNavigationDelegate, WKUIDelegate {
        var fontPx: Int

        init(fontPx: Int) {
            self.fontPx = fontPx
        }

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
            webView.evaluateJavaScript("if (window.__mpSetChatFontPx) { window.__mpSetChatFontPx(\(fontPx)); }", completionHandler: nil)
            if let url = webView.url?.absoluteString, url.contains("m.youtube.com/watch") {
                let js = """
                (function() {
                    var hideVideo = function() {
                        document.querySelectorAll('video').forEach(function(v) {
                            v.muted = true;
                            try { v.pause(); } catch(e) {}
                        });
                        var p = document.querySelector('#player-container-id, .player-container');
                        if (p) p.style.display = 'none';
                    };
                    hideVideo();
                    setInterval(hideVideo, 1000);
                })();
                """
                webView.evaluateJavaScript(js, completionHandler: nil)
            }
        }
    }
}

struct YouTubeChatPanel: View {
    let slot: StreamSlot?
    @Binding var tabMode: ChatTabMode
    let fontSizePx: Int
    let showCloseButton: Bool
    /// Non-nil when this Chat panel is currently sitting inside an empty video slot (e.g. 9th empty slot in 3x3),
    /// allowing the user to add a broadcast directly to that slot (which automatically shifts Chat to the right panel!).
    var occupiedEmptySlotId: Int? = nil
    let onAdjustFontSize: (Int) -> Void
    var onAddStreamToEmptySlot: ((Int) -> Void)? = nil
    let onClose: () -> Void
    let onOpenSettings: () -> Void

    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)

    var body: some View {
        VStack(spacing: 0) {
            // Modern Dark Header Bar with Live Chat/Comments + A-/A+ Font Zoom + Optional "+방송" + Close
            HStack(spacing: 6) {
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
                HStack(spacing: 3) {
                    ForEach(ChatTabMode.allCases, id: \.self) { mode in
                        Button(action: { tabMode = mode }) {
                            Text(mode == .liveChat ? "채팅" : "댓글")
                                .font(.system(size: 11, weight: .semibold))
                                .foregroundColor(tabMode == mode ? .black : .white.opacity(0.82))
                                .padding(.horizontal, 8)
                                .padding(.vertical, 4)
                                .background(tabMode == mode ? accentCyan : Color.white.opacity(0.10))
                                .clipShape(Capsule())
                        }
                    }
                }

                // Font Size Controls (A- / px / A+) so chat is always comfortably readable on iPad!
                HStack(spacing: 2) {
                    Button(action: {
                        onAdjustFontSize(-1)
                        ChatWebViewCache.shared.applyFontSizeToAll(max(12, fontSizePx - 1))
                    }) {
                        Text("A-")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundColor(.white.opacity(0.9))
                            .frame(width: 24, height: 22)
                            .background(Color.white.opacity(0.10))
                            .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
                    }

                    Button(action: {
                        onAdjustFontSize(1)
                        ChatWebViewCache.shared.applyFontSizeToAll(min(26, fontSizePx + 1))
                    }) {
                        Text("A+")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundColor(accentCyan)
                            .frame(width: 24, height: 22)
                            .background(Color.white.opacity(0.12))
                            .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
                    }
                }

                Spacer(minLength: 2)

                // If occupying an empty video slot (e.g. 9th cell in 9-split when 8 videos are on),
                // allow adding the 9th stream directly — which automatically pops Chat to the right sidebar!
                if let emptyId = occupiedEmptySlotId, let onAdd = onAddStreamToEmptySlot {
                    Button(action: { onAdd(emptyId) }) {
                        HStack(spacing: 3) {
                            Image(systemName: "plus.tv")
                                .font(.system(size: 10, weight: .bold))
                            Text("#\(emptyId + 1) 방송")
                                .font(.system(size: 10, weight: .bold))
                        }
                        .foregroundColor(.white)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 4)
                        .background(Color.white.opacity(0.15))
                        .clipShape(Capsule())
                    }
                }

                Button(action: onOpenSettings) {
                    Image(systemName: "person.crop.circle")
                        .font(.system(size: 15))
                        .foregroundColor(.white.opacity(0.85))
                }

                Button(action: {
                    if let vid = slot?.videoId {
                        ChatWebViewCache.shared.reload(videoId: vid, tabMode: tabMode)
                    }
                }) {
                    Image(systemName: "arrow.clockwise")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundColor(.white.opacity(0.85))
                }

                if showCloseButton {
                    Button(action: onClose) {
                        Image(systemName: "xmark")
                            .font(.system(size: 11, weight: .bold))
                            .foregroundColor(.white)
                            .frame(width: 24, height: 24)
                            .background(Color.white.opacity(0.14))
                            .clipShape(Circle())
                    }
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 7)
            .background(Color(red: 0.08, green: 0.11, blue: 0.16))

            Divider().background(Color.white.opacity(0.12))

            if let videoId = slot?.videoId, !videoId.isEmpty {
                YouTubeChatWebView(
                    videoId: videoId,
                    tabMode: tabMode,
                    fontSizePx: fontSizePx
                )
            } else {
                VStack(spacing: 10) {
                    Image(systemName: "bubble.left.and.bubble.right")
                        .font(.system(size: 26))
                        .foregroundColor(.white.opacity(0.35))
                    Text("방송의 '채팅' 버튼을 누르면\n실시간 채팅과 댓글이 표시됩니다.")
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
                .stroke(accentCyan.opacity(0.35), lineWidth: 1.2)
        )
    }
}

struct YouTubeChatWebView: UIViewRepresentable {
    let videoId: String
    let tabMode: ChatTabMode
    let fontSizePx: Int

    func makeUIView(context: Context) -> ChatWebViewHostUIView {
        let host = ChatWebViewHostUIView()
        host.attach(videoId: videoId, tabMode: tabMode, fontSizePx: fontSizePx)
        return host
    }

    func updateUIView(_ uiView: ChatWebViewHostUIView, context: Context) {
        uiView.attach(videoId: videoId, tabMode: tabMode, fontSizePx: fontSizePx)
    }

    static func dismantleUIView(_ uiView: ChatWebViewHostUIView, coordinator: ()) {
        uiView.detachOnly()
    }
}

final class ChatWebViewHostUIView: UIView {
    private var currentKey: String = ""
    private weak var hostedWebView: WKWebView?

    func attach(videoId: String, tabMode: ChatTabMode, fontSizePx: Int) {
        let key = "\(videoId)|\(tabMode.rawValue)"
        if currentKey == key, let wv = hostedWebView, wv.superview === self {
            ChatWebViewCache.shared.applyFontSizeToAll(fontSizePx)
            return
        }

        hostedWebView?.removeFromSuperview()
        currentKey = key

        let webView = ChatWebViewCache.shared.obtainWebView(
            videoId: videoId,
            tabMode: tabMode,
            fontPx: fontSizePx
        )
        webView.translatesAutoresizingMaskIntoConstraints = false
        addSubview(webView)
        NSLayoutConstraint.activate([
            webView.leadingAnchor.constraint(equalTo: leadingAnchor),
            webView.trailingAnchor.constraint(equalTo: trailingAnchor),
            webView.topAnchor.constraint(equalTo: topAnchor),
            webView.bottomAnchor.constraint(equalTo: bottomAnchor)
        ])
        hostedWebView = webView
    }

    func detachOnly() {
        if hostedWebView?.superview === self {
            hostedWebView?.removeFromSuperview()
        }
        hostedWebView = nil
        currentKey = ""
    }
}
