import SwiftUI

struct MultiViewScreen: View {
    @ObservedObject var store: MultiViewStore
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass

    private let bgDark = Color(red: 0.04, green: 0.06, blue: 0.09)
    private let surfaceDark = Color(red: 0.08, green: 0.11, blue: 0.16)
    private let accentCyan = Color(red: 0.22, green: 0.74, blue: 0.97)

    var body: some View {
        GeometryReader { geo in
            let isLargeScreen = geo.size.width >= 600 || horizontalSizeClass == .regular
            let detectedFactor: MobileFormFactor = isLargeScreen ? .tabletOrFold : .barPhone

            VStack(spacing: 8) {
                topHeaderBar(maxPanes: detectedFactor.maxPanes)

                if detectedFactor == .barPhone {
                    barPhoneContent
                } else {
                    tabletOrFoldContent
                }
            }
            .padding(.horizontal, 8)
            .padding(.bottom, 8)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(bgDark.ignoresSafeArea())
            .onAppear {
                store.updateFormFactor(detectedFactor)
            }
            .onChange(of: isLargeScreen) { large in
                store.updateFormFactor(large ? .tabletOrFold : .barPhone)
            }
        }
        .sheet(
            isPresented: Binding(
                get: { store.pickerTargetSlotId != nil },
                set: { if !$0 { store.closePicker() } }
            )
        ) {
            if let targetId = store.pickerTargetSlotId {
                HolodexPickerSheet(
                    slotId: targetId,
                    selectedOrg: $store.preferredOrg,
                    onOrgChange: { store.setPreferredOrg($0) },
                    onSelectStream: { urlOrId, title in
                        store.loadYouTube(slotId: targetId, urlOrId: urlOrId, titleHint: title)
                    },
                    onDismiss: { store.closePicker() }
                )
            }
        }
        .sheet(isPresented: $store.isSettingsPresented) {
            SettingsSheet(
                store: store,
                onDismiss: { store.isSettingsPresented = false }
            )
        }
    }

    // MARK: - Top Modern Header Bar

    private func topHeaderBar(maxPanes: Int) -> some View {
        HStack(spacing: 8) {
            HStack(spacing: 6) {
                Circle()
                    .fill(accentCyan)
                    .frame(width: 8, height: 8)
                Text("MultiPlayer v1.1.1")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundColor(.white)
            }

            Spacer(minLength: 4)

            // Split Count Segmented Chips (Bar: 1~2, Fold/iPad: 1~4)
            HStack(spacing: 4) {
                ForEach(1...maxPanes, id: \.self) { count in
                    Button(action: { store.setSplitCount(count) }) {
                        Text("\(count)분할")
                            .font(.system(size: 11, weight: .bold))
                            .foregroundColor(store.splitCount == count ? .black : .white.opacity(0.8))
                            .padding(.horizontal, 9)
                            .padding(.vertical, 5)
                            .background(store.splitCount == count ? accentCyan : Color.white.opacity(0.09))
                            .clipShape(Capsule())
                    }
                }
            }

            // Quick Holodex/Nijidex picker for first empty or slot 0
            Button(action: {
                let target = (0..<store.splitCount).first { !store.slots[$0].hasVideo } ?? 0
                store.openPicker(for: target)
            }) {
                Text(store.preferredOrg.displayName)
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(.white)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 5)
                    .background(Color.white.opacity(0.12))
                    .clipShape(Capsule())
            }

            // Settings (Google Login + Preferences)
            Button(action: { store.isSettingsPresented = true }) {
                Image(systemName: "gearshape.fill")
                    .font(.system(size: 15))
                    .foregroundColor(.white.opacity(0.9))
                    .frame(width: 30, height: 30)
                    .background(Color.white.opacity(0.10))
                    .clipShape(Circle())
            }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 8)
        .background(surfaceDark)
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
    }

    // MARK: - Bar Phone Layout (Up to 2 vertical splits + Chat Swap without interrupting audio)

    @ViewBuilder
    private var barPhoneContent: some View {
        if let chatSlotId = store.activeChatSlotId,
           let chatSlot = store.slots[safe: chatSlotId],
           chatSlot.hasVideo {
            // Chat mode on Bar phone:
            // - Selected video (whether slot 0 OR bottom slot 1!) moves to the TOP slot
            // - Bottom half displays the Live Chat / Comments panel
            // - The other slot's AVPlayer stays active in MultiAudioPlayerPool so BOTH audios play!
            VStack(spacing: 8) {
                if store.splitCount == 2 {
                    let otherId = chatSlotId == 0 ? 1 : 0
                    if store.slots[otherId].hasVideo {
                        HStack(spacing: 6) {
                            Image(systemName: "waveform")
                                .font(.system(size: 11, weight: .bold))
                                .foregroundColor(accentCyan)
                            Text("동시 오디오 재생 중: #\(otherId + 1) \(store.slots[otherId].title)")
                                .font(.system(size: 11, weight: .medium))
                                .foregroundColor(.white.opacity(0.85))
                                .lineLimit(1)
                            Spacer()
                            Button("전환") {
                                store.openChat(for: otherId)
                            }
                            .font(.system(size: 10, weight: .bold))
                            .foregroundColor(accentCyan)
                        }
                        .padding(.horizontal, 10)
                        .padding(.vertical, 5)
                        .background(surfaceDark)
                        .clipShape(Capsule())
                    }
                }

                GeometryReader { innerGeo in
                    VStack(spacing: 8) {
                        paneCard(for: chatSlotId, showChatBadge: true)
                            .frame(height: max(180, innerGeo.size.height * 0.42))

                        YouTubeChatPanel(
                            slot: chatSlot,
                            tabMode: $store.chatTabMode,
                            showCloseButton: true,
                            onClose: { store.closeChat() },
                            onOpenSettings: { store.isSettingsPresented = true }
                        )
                        .frame(maxHeight: .infinity)
                    }
                }
            }
        } else {
            // Normal Bar phone view (1 full pane or 2 vertical panes Top/Bottom)
            VStack(spacing: 8) {
                paneCard(for: 0, showChatBadge: false)
                if store.splitCount >= 2 {
                    paneCard(for: 1, showChatBadge: false)
                }
            }
        }
    }

    // MARK: - Fold / Tablet Layout (Up to 4 splits + Chat in Empty Space for 1/2/3 splits)

    @ViewBuilder
    private var tabletOrFoldContent: some View {
        let chatSlot = store.resolvedChatSlot()

        switch store.splitCount {
        case 1:
            // 1 video on left + Chat automatically in right empty space
            HStack(spacing: 8) {
                paneCard(for: 0, showChatBadge: true)
                    .frame(maxWidth: .infinity)
                YouTubeChatPanel(
                    slot: chatSlot,
                    tabMode: $store.chatTabMode,
                    showCloseButton: false,
                    onClose: {},
                    onOpenSettings: { store.isSettingsPresented = true }
                )
                .frame(width: 340)
            }

        case 2:
            // 2 videos stacked on left + Chat automatically in right empty space
            HStack(spacing: 8) {
                VStack(spacing: 8) {
                    paneCard(for: 0, showChatBadge: true)
                    paneCard(for: 1, showChatBadge: true)
                }
                .frame(maxWidth: .infinity)

                YouTubeChatPanel(
                    slot: chatSlot,
                    tabMode: $store.chatTabMode,
                    showCloseButton: false,
                    onClose: {},
                    onOpenSettings: { store.isSettingsPresented = true }
                )
                .frame(width: 340)
            }

        case 3:
            // 2x2 grid: Slots 0, 1, 2 + Chat automatically in the 4th empty cell!
            VStack(spacing: 8) {
                HStack(spacing: 8) {
                    paneCard(for: 0, showChatBadge: true)
                    paneCard(for: 1, showChatBadge: true)
                }
                HStack(spacing: 8) {
                    paneCard(for: 2, showChatBadge: true)
                    YouTubeChatPanel(
                        slot: chatSlot,
                        tabMode: $store.chatTabMode,
                        showCloseButton: false,
                        onClose: {},
                        onOpenSettings: { store.isSettingsPresented = true }
                    )
                }
            }

        default:
            // 4 splits (2x2) + optional docked right chat panel when user clicks Chat on any stream
            HStack(spacing: 8) {
                VStack(spacing: 8) {
                    HStack(spacing: 8) {
                        paneCard(for: 0, showChatBadge: true)
                        paneCard(for: 1, showChatBadge: true)
                    }
                    HStack(spacing: 8) {
                        paneCard(for: 2, showChatBadge: true)
                        paneCard(for: 3, showChatBadge: true)
                    }
                }
                .frame(maxWidth: .infinity)

                if let activeId = store.activeChatSlotId,
                   let activeSlot = store.slots[safe: activeId],
                   activeSlot.hasVideo {
                    YouTubeChatPanel(
                        slot: activeSlot,
                        tabMode: $store.chatTabMode,
                        showCloseButton: true,
                        onClose: { store.closeChat() },
                        onOpenSettings: { store.isSettingsPresented = true }
                    )
                    .frame(width: 320)
                }
            }
        }
    }

    private func paneCard(for slotId: Int, showChatBadge: Bool) -> some View {
        let slot = store.slots[slotId]
        let isChatTarget = store.resolvedChatSlot()?.id == slotId && (store.activeChatSlotId != nil || (store.formFactor == .tabletOrFold && store.splitCount < 4))
        return VideoPaneCard(
            slot: slot,
            player: store.playerPool.existingPlayer(slotId: slotId),
            isSolo: store.soloSlotId == slotId,
            isChatTarget: isChatTarget,
            showChatBadge: showChatBadge,
            onOpenPicker: { store.openPicker(for: slotId) },
            onOpenChat: { store.openChat(for: slotId) },
            onToggleMute: { store.toggleMute(slotId: slotId) },
            onToggleSolo: { store.toggleSolo(slotId: slotId) },
            onTogglePlayPause: { store.togglePlayPause(slotId: slotId) },
            onVolumeChange: { store.setVolume(slotId: slotId, volume: $0) },
            onRetryNative: { store.retryNative(slotId: slotId) },
            onClearSlot: { store.clearSlot(slotId) }
        )
    }
}
