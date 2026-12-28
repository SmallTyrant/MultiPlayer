import SwiftUI
import WebKit
import UIKit

struct HolodexPickerSheet: View {
    let slotId: Int
    @Binding var selectedOrg: HolodexOrg
    let onOrgChange: (HolodexOrg) -> Void
    let onSelectStream: (String, String?) -> Void
    let onDismiss: () -> Void

    @State private var urlInput: String = ""
    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                // Holodex / Nijidex switcher + direct YouTube URL bar
                VStack(spacing: 10) {
                    HStack(spacing: 8) {
                        ForEach(HolodexOrg.allCases, id: \.self) { org in
                            Button(action: {
                                selectedOrg = org
                                onOrgChange(org)
                            }) {
                                Text(org.displayName)
                                    .font(.system(size: 13, weight: .bold))
                                    .foregroundColor(selectedOrg == org ? .black : .white.opacity(0.85))
                                    .frame(maxWidth: .infinity)
                                    .padding(.vertical, 8)
                                    .background(selectedOrg == org ? accentCyan : Color.white.opacity(0.10))
                                    .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                            }
                        }
                    }

                    HStack(spacing: 8) {
                        TextField("YouTube URL 또는 11자리 영상 ID 붙여넣기", text: $urlInput)
                            .textFieldStyle(.plain)
                            .font(.system(size: 13))
                            .foregroundColor(.white)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(Color.white.opacity(0.09))
                            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)

                        Button(action: {
                            if let clip = UIPasteboard.general.string {
                                urlInput = clip
                            }
                        }) {
                            Image(systemName: "doc.on.clipboard")
                                .font(.system(size: 14, weight: .semibold))
                                .foregroundColor(.white)
                                .frame(width: 36, height: 36)
                                .background(Color.white.opacity(0.12))
                                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                        }

                        Button(action: {
                            let trimmed = urlInput.trimmingCharacters(in: .whitespacesAndNewlines)
                            if !trimmed.isEmpty {
                                onSelectStream(trimmed, nil)
                            }
                        }) {
                            Text("재생")
                                .font(.system(size: 13, weight: .bold))
                                .foregroundColor(.black)
                                .padding(.horizontal, 14)
                                .frame(height: 36)
                                .background(accentCyan)
                                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                        }
                    }
                }
                .padding(12)
                .background(Color(red: 0.08, green: 0.11, blue: 0.16))

                Divider().background(Color.white.opacity(0.12))

                HolodexBrowserWebView(
                    org: selectedOrg,
                    onPickVideo: { videoId, title in
                        onSelectStream(videoId, title)
                    }
                )
            }
            .background(Color(red: 0.05, green: 0.07, blue: 0.10))
            .navigationTitle("슬롯 #\(slotId + 1) 방송목록")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("닫기", action: onDismiss)
                        .foregroundColor(accentCyan)
                }
            }
        }
        .preferredColorScheme(.dark)
    }
}

struct HolodexBrowserWebView: UIViewRepresentable {
    let org: HolodexOrg
    let onPickVideo: (String, String?) -> Void

    func makeCoordinator() -> Coordinator {
        Coordinator(onPickVideo: onPickVideo)
    }

    func makeUIView(context: Context) -> WKWebView {
        let controller = WKUserContentController()
        controller.add(context.coordinator, name: "multiPlayerPick")

        let hookJS = """
        (function() {
            if (window.__mpHolodexHooked) return;
            window.__mpHolodexHooked = true;
            document.addEventListener('click', function(e) {
                var target = e.target;
                if (!target) return;
                // Keep native Holodex menu buttons (e.g. 3-dots) working
                var btn = target.closest('button, [role="button"], .v-btn');
                if (btn) {
                    var icon = btn.querySelector('svg, i, .v-icon');
                    if (icon && !btn.closest('a[href*="/watch/"]')) return;
                    if (btn.classList && btn.classList.contains('v-btn--icon')) return;
                }
                var a = target.closest('a[href*="/watch/"]');
                if (!a) return;
                var href = a.getAttribute('href') || '';
                var m = href.match(/\\/watch\\/([A-Za-z0-9_-]{11})/);
                if (m && m[1]) {
                    e.preventDefault();
                    e.stopPropagation();
                    var title = (a.getAttribute('title') || a.innerText || '').trim().split('\\n')[0] || '';
                    window.webkit.messageHandlers.multiPlayerPick.postMessage({ id: m[1], title: title });
                }
            }, true);
        })();
        """
        controller.addUserScript(WKUserScript(source: hookJS, injectionTime: .atDocumentEnd, forMainFrameOnly: false))

        let config = WKWebViewConfiguration()
        config.userContentController = controller
        config.websiteDataStore = .default()
        config.allowsInlineMediaPlayback = true

        let webView = WKWebView(frame: .zero, configuration: config)
        webView.navigationDelegate = context.coordinator
        webView.isOpaque = false
        webView.backgroundColor = UIColor(red: 0.06, green: 0.08, blue: 0.12, alpha: 1)

        if let url = URL(string: org.homeURL) {
            context.coordinator.currentOrg = org
            webView.load(URLRequest(url: url))
        }
        return webView
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {
        if context.coordinator.currentOrg != org {
            context.coordinator.currentOrg = org
            if let url = URL(string: org.homeURL) {
                uiView.load(URLRequest(url: url))
            }
        }
    }

    final class Coordinator: NSObject, WKNavigationDelegate, WKScriptMessageHandler {
        let onPickVideo: (String, String?) -> Void
        var currentOrg: HolodexOrg = .hololive

        init(onPickVideo: @escaping (String, String?) -> Void) {
            self.onPickVideo = onPickVideo
        }

        func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
            guard message.name == "multiPlayerPick",
                  let dict = message.body as? [String: Any],
                  let videoId = dict["id"] as? String else { return }
            let title = dict["title"] as? String
            DispatchQueue.main.async {
                self.onPickVideo(videoId, title)
            }
        }

        func webView(
            _ webView: WKWebView,
            decidePolicyFor navigationAction: WKNavigationAction,
            decisionHandler: @escaping (WKNavigationActionPolicy) -> Void
        ) {
            if let urlStr = navigationAction.request.url?.absoluteString,
               urlStr.contains("holodex.net/watch/"),
               let range = urlStr.range(of: "/watch/") {
                let tail = String(urlStr[range.upperBound...])
                let candidate = String(tail.prefix(11))
                if candidate.count == 11 {
                    DispatchQueue.main.async {
                        self.onPickVideo(candidate, nil)
                    }
                    decisionHandler(.cancel)
                    return
                }
            }
            decisionHandler(.allow)
        }
    }
}
