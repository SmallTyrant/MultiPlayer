import SwiftUI
import WebKit

struct SettingsSheet: View {
    @ObservedObject var store: MultiViewStore
    let onDismiss: () -> Void

    @State private var isGoogleLoggedIn = false
    @State private var showGoogleLoginSheet = false
    @State private var statusBanner: String? = nil

    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)

    var body: some View {
        NavigationStack {
            List {
                Section {
                    HStack {
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Google / YouTube 계정")
                                .font(.system(size: 15, weight: .semibold))
                                .foregroundColor(.white)
                            Text(isGoogleLoggedIn ? "로그인됨 — 실시간 채팅 및 댓글 작성 가능" : "로그인 필요 — 채팅/댓글 작성을 위해 로그인하세요")
                                .font(.system(size: 12))
                                .foregroundColor(isGoogleLoggedIn ? .green : .white.opacity(0.65))
                        }
                        Spacer()
                        Image(systemName: isGoogleLoggedIn ? "checkmark.seal.fill" : "person.crop.circle.badge.exclamationmark")
                            .font(.system(size: 20))
                            .foregroundColor(isGoogleLoggedIn ? .green : .orange)
                    }
                    .padding(.vertical, 4)

                    Button(action: { showGoogleLoginSheet = true }) {
                        HStack {
                            Image(systemName: "person.badge.key.fill")
                                .foregroundColor(accentCyan)
                            Text(isGoogleLoggedIn ? "Google 계정 다시 로그인 / 전환" : "Google 로그인 (YouTube 채팅용)")
                                .font(.system(size: 14, weight: .semibold))
                                .foregroundColor(accentCyan)
                        }
                    }

                    if isGoogleLoggedIn {
                        Button(role: .destructive, action: clearGoogleCookies) {
                            HStack {
                                Image(systemName: "rectangle.portrait.and.arrow.right")
                                Text("로그아웃 (웹 쿠키 초기화)")
                                    .font(.system(size: 14, weight: .medium))
                            }
                        }
                    }

                    if let statusBanner {
                        Text(statusBanner)
                            .font(.system(size: 12))
                            .foregroundColor(accentCyan)
                    }
                } header: {
                    Text("채팅 계정")
                } footer: {
                    Text("로그인 쿠키는 기기 내 Safari WebKit 저장소에만 안전하게 보관되며 YouTube 실시간 채팅과 댓글 창에 자동 공유됩니다.")
                }

                Section("기본 방송목록") {
                    Picker("기본 사이트", selection: Binding(
                        get: { store.preferredOrg },
                        set: { store.setPreferredOrg($0) }
                    )) {
                        ForEach(HolodexOrg.allCases, id: \.self) { org in
                            Text(org.displayName).tag(org)
                        }
                    }
                    .pickerStyle(.segmented)
                }

                Section("멀티 오디오 및 모바일 정책") {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("• 바형 iPhone: 최대 2분할(상/하) 동시 재생 및 동시 음성 믹싱")
                        Text("• 채팅 모드: 하단 방송의 '채팅' 클릭 시 영상이 상단으로 이동하며, × 버튼으로 닫으면 하단으로 복귀 (모든 방송 음성 유지)")
                        Text("• iPad / 대화면: 최대 9분할(3×3) 지원 — 빈 슬롯이 있으면 빈 칸에 채팅창 노출, 모든 칸 재생 중이면 우측 도킹 채팅 패널 노출 (A-/A+ 글자 크기 조절 지원)")
                        Text("• 모바일 전용: YouTube / Holodex / Nijidex 스트리밍 전용 (로컬 파일 재생 제외)")
                    }
                    .font(.system(size: 12))
                    .foregroundColor(.white.opacity(0.75))
                    .padding(.vertical, 4)
                }
            }
            .scrollContentBackground(.hidden)
            .background(Color(red: 0.05, green: 0.07, blue: 0.10))
            .navigationTitle("설정")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("완료", action: onDismiss)
                        .foregroundColor(accentCyan)
                }
            }
            .onAppear {
                refreshGoogleLoginStatus()
            }
            .sheet(isPresented: $showGoogleLoginSheet, onDismiss: {
                refreshGoogleLoginStatus()
            }) {
                GoogleLoginWebSheet(onDone: {
                    showGoogleLoginSheet = false
                    refreshGoogleLoginStatus()
                })
            }
        }
        .preferredColorScheme(.dark)
    }

    private func refreshGoogleLoginStatus() {
        WKWebsiteDataStore.default().httpCookieStore.getAllCookies { cookies in
            let loggedIn = cookies.contains { cookie in
                let domain = cookie.domain.lowercased()
                let isGoogleOrYt = domain.contains("youtube.com") || domain.contains("google.com")
                let isAuthCookie = cookie.name == "SID" || cookie.name == "SAPISID" || cookie.name == "__Secure-3PSID"
                return isGoogleOrYt && isAuthCookie
            }
            DispatchQueue.main.async {
                self.isGoogleLoggedIn = loggedIn
            }
        }
    }

    private func clearGoogleCookies() {
        let store = WKWebsiteDataStore.default()
        let types: Set<String> = [WKWebsiteDataTypeCookies, WKWebsiteDataTypeLocalStorage, WKWebsiteDataTypeSessionStorage]
        store.removeData(ofTypes: types, modifiedSince: .distantPast) {
            DispatchQueue.main.async {
                self.isGoogleLoggedIn = false
                self.statusBanner = "Google / YouTube 로그인 세션이 초기화되었습니다."
            }
        }
    }
}

struct GoogleLoginWebSheet: View {
    let onDone: () -> Void
    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)

    var body: some View {
        NavigationStack {
            GoogleLoginWebView()
                .navigationTitle("Google 로그인")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .topBarTrailing) {
                        Button("완료", action: onDone)
                            .fontWeight(.bold)
                            .foregroundColor(accentCyan)
                    }
                }
        }
        .preferredColorScheme(.dark)
    }
}

struct GoogleLoginWebView: UIViewRepresentable {
    func makeUIView(context: Context) -> WKWebView {
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .default()
        config.preferences.javaScriptCanOpenWindowsAutomatically = true

        let webView = WKWebView(frame: .zero, configuration: config)
        webView.customUserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.3 Mobile/15E148 Safari/604.1"
        if let url = URL(string: "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F") {
            webView.load(URLRequest(url: url))
        }
        return webView
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {}
}
