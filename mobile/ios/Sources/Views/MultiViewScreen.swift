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
            let isPortrait = geo.size.height > geo.size.width
            let detectedFactor: MobileFormFactor = isLargeScreen ? .tabletOrFold : .barPhone

            VStack(spacing: 8) {
                topHeaderBar(maxPanes: detectedFactor.maxPanes, isLargeScreen: isLargeScreen)

                if detectedFactor == .barPhone {
                    barPhoneContent
                } else {
                    tabletOrFoldContent(containerSize: geo.size, isPortrait: isPortrait)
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

    private func topHeaderBar(maxPanes: Int, isLargeScreen: Bool) -> some View {
        HStack(spacing: 8) {
            HStack(spacing: 6) {
                Circle()
                    .fill(accentCyan)
                    .frame(width: 8, height: 8)
                Text("MultiPlayer v1.1.2")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundColor(.white)
                    .lineLimit(1)
            }

            Spacer(minLength: 4)

            // Split Count Chips:
            // - Bar iPhone: 1분할, 2분할
            // - iPad: 1 ~ 9 분할 pills (compact numbered chips so all 9 splits are 1-tap!)
            if isLargeScreen {
                HStack(spacing: 4) {
                    Text("분할")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundColor(.white.opacity(0.65))
                        .padding(.trailing, 2)

                    ForEach(1...maxPanes, id: \.self) { count in
                        Button(action: { store.setSplitCount(count) }) {
                            Text("\(count)")
                                .font(.system(size: 12, weight: .bold))
                                .foregroundColor(store.splitCount == count ? .black : .white.opacity(0.85))
                                .frame(width: 27, height: 26)
                                .background(store.splitCount == count ? accentCyan : Color.white.opacity(0.09))
                                .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
                        }
                    }
                }
            } else {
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
            }

            // Quick Holodex/Nijidex picker for first empty slot (or slot 0)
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
        if let chatSlot = store.activeChatSlot() {
            let chatSlotId = chatSlot.id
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
                            fontSizePx: store.chatFontSizePx,
                            showCloseButton: true,
                            onAdjustFontSize: { store.adjustChatFontSize(delta: $0) },
                            onClose: { store.closeChat() },
                            onOpenSettings: { store.isSettingsPresented = true }
                        )
                        .frame(maxHeight: .infinity)
                    }
                }
            }
        } else {
            VStack(spacing: 8) {
                paneCard(for: 0, showChatBadge: false)
                if store.splitCount >= 2 {
                    paneCard(for: 1, showChatBadge: false)
                }
            }
        }
    }

    // MARK: - iPad / Tablet / Fold Layout (1 ~ 9 Splits + Empty-Space Chat OR Wide Readable Right Sidebar!)

    @ViewBuilder
    private func tabletOrFoldContent(containerSize: CGSize, isPortrait: Bool) -> some View {
        let count = store.splitCount
        let dims = gridDimensions(for: count, isPortrait: isPortrait)
        let totalCells = dims.cols * dims.rows
        let chatTarget = store.activeChatSlot()

        // Placement rule requested by user:
        // 1. If chat is active (`chatTarget != nil`) AND there is an empty space in the grid:
        //    - First prefer any unused rectangular grid cell (`index >= count`, e.g. 4th cell in 3-split, 6th in 5-split, 8th/9th in 7/8-split).
        //    - Otherwise, if any active video slot `0..<count` is currently EMPTY (`!hasVideo`) — e.g., 9-split (3x3) with 8 videos playing
        //      and 1 empty slot — place the Chat panel RIGHT INSIDE that empty slot!
        // 2. If ALL `count` slots are actively playing videos AND `totalCells == count` (e.g. all 9 of 9 videos playing in 3x3!),
        //    show the Chat panel as a wide, comfortable, readable Right Docked Panel!
        let extraUnusedGridCellIndex: Int? = (chatTarget != nil && totalCells > count) ? count : nil
        let emptyActiveSlotForChat: Int? = {
            guard chatTarget != nil, extraUnusedGridCellIndex == nil else { return nil }
            return (0..<count).last(where: { !store.slots[$0].hasVideo })
        }()

        let inlineChatCellIndex: Int? = extraUnusedGridCellIndex ?? emptyActiveSlotForChat
        let showRightDockedChat: Bool = (chatTarget != nil && inlineChatCellIndex == nil)

        // Wide, comfortable right-docked chat width so text is large and crystal clear even with 9 active videos!
        let rightChatWidth: CGFloat = isPortrait
            ? min(360, max(315, containerSize.width * 0.40))
            : min(430, max(365, containerSize.width * 0.32))

        HStack(spacing: 8) {
            VStack(spacing: 8) {
                ForEach(0..<dims.rows, id: \.self) { row in
                    HStack(spacing: 8) {
                        let rowStart = row * dims.cols
                        // Special clean span: in 7-split (3x3), cells 7 & 8 are both unused on the bottom row —
                        // if chat is placed at cell 7, let it span both empty cells 7+8 for extra reading comfort!
                        if count == 7, row == 2, inlineChatCellIndex == 7, let chatSlot = chatTarget {
                            GeometryReader { rowGeo in
                                let colWidth = max(60, (rowGeo.size.width - 16) / 3)
                                HStack(spacing: 8) {
                                    paneCard(for: 6, showChatBadge: true)
                                        .frame(width: colWidth, height: rowGeo.size.height)

                                    YouTubeChatPanel(
                                        slot: chatSlot,
                                        tabMode: $store.chatTabMode,
                                        fontSizePx: store.chatFontSizePx,
                                        showCloseButton: true,
                                        occupiedEmptySlotId: nil,
                                        onAdjustFontSize: { store.adjustChatFontSize(delta: $0) },
                                        onAddStreamToEmptySlot: nil,
                                        onClose: { store.closeChat() },
                                        onOpenSettings: { store.isSettingsPresented = true }
                                    )
                                    .frame(width: colWidth * 2 + 8, height: rowGeo.size.height)
                                }
                            }
                            .frame(maxWidth: .infinity, maxHeight: .infinity)
                        } else {
                            ForEach(0..<dims.cols, id: \.self) { col in
                                let cellIndex = rowStart + col
                                gridCellView(
                                    cellIndex: cellIndex,
                                    activeSplitCount: count,
                                    inlineChatCellIndex: inlineChatCellIndex,
                                    occupiedEmptySlotId: emptyActiveSlotForChat,
                                    chatTarget: chatTarget
                                )
                                .frame(maxWidth: .infinity, maxHeight: .infinity)
                            }
                        }
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)

            if showRightDockedChat, let chatSlot = chatTarget {
                YouTubeChatPanel(
                    slot: chatSlot,
                    tabMode: $store.chatTabMode,
                    fontSizePx: store.chatFontSizePx,
                    showCloseButton: true,
                    occupiedEmptySlotId: nil,
                    onAdjustFontSize: { store.adjustChatFontSize(delta: $0) },
                    onAddStreamToEmptySlot: nil,
                    onClose: { store.closeChat() },
                    onOpenSettings: { store.isSettingsPresented = true }
                )
                .frame(width: rightChatWidth)
                .frame(maxHeight: .infinity)
            }
        }
    }

    @ViewBuilder
    private func gridCellView(
        cellIndex: Int,
        activeSplitCount: Int,
        inlineChatCellIndex: Int?,
        occupiedEmptySlotId: Int?,
        chatTarget: StreamSlot?
    ) -> some View {
        if cellIndex == inlineChatCellIndex, let chatSlot = chatTarget {
            YouTubeChatPanel(
                slot: chatSlot,
                tabMode: $store.chatTabMode,
                fontSizePx: store.chatFontSizePx,
                showCloseButton: true,
                occupiedEmptySlotId: occupiedEmptySlotId,
                onAdjustFontSize: { store.adjustChatFontSize(delta: $0) },
                onAddStreamToEmptySlot: { slotId in
                    store.openPicker(for: slotId)
                },
                onClose: { store.closeChat() },
                onOpenSettings: { store.isSettingsPresented = true }
            )
        } else if cellIndex < activeSplitCount {
            paneCard(for: cellIndex, showChatBadge: true)
        } else {
            // Unused trailing grid cell when chat is closed (subtle empty glass placeholder)
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(surfaceDark.opacity(0.45))
                .overlay(
                    VStack(spacing: 6) {
                        Image(systemName: "bubble.left.and.bubble.right")
                            .font(.system(size: 20))
                            .foregroundColor(.white.opacity(0.22))
                        Text("방송의 '채팅'을 누르면\n이 빈 공간에 표시됩니다")
                            .font(.system(size: 11))
                            .foregroundColor(.white.opacity(0.35))
                            .multilineTextAlignment(.center)
                    }
                    .padding(8)
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 14, style: .continuous)
                        .stroke(Color.white.opacity(0.06), lineWidth: 1)
                )
        }
    }

    private func gridDimensions(for count: Int, isPortrait: Bool) -> (cols: Int, rows: Int) {
        switch count {
        case 1:
            return (1, 1)
        case 2:
            return isPortrait ? (1, 2) : (2, 1)
        case 3, 4:
            return (2, 2)
        case 5, 6:
            return isPortrait ? (2, 3) : (3, 2)
        default: // 7, 8, 9 -> 3x3
            return (3, 3)
        }
    }

    private func paneCard(for slotId: Int, showChatBadge: Bool) -> some View {
        let slot = store.slots[slotId]
        let isChatTarget = store.activeChatSlot()?.id == slotId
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
