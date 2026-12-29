import Foundation
import SwiftUI
import AVFoundation

@MainActor
final class MultiViewStore: ObservableObject {
    @Published var formFactor: MobileFormFactor = .barPhone
    @Published var splitCount: Int = 1
    @Published var slots: [StreamSlot] = (0..<9).map { StreamSlot(id: $0) }
    @Published var activeChatSlotId: Int? = nil
    @Published var chatTabMode: ChatTabMode = .liveChat
    @Published var chatFontSizePx: Int
    @Published var soloSlotId: Int? = nil
    @Published var preferredOrg: HolodexOrg
    @Published var pickerTargetSlotId: Int? = nil
    @Published var isSettingsPresented: Bool = false

    let playerPool = MultiAudioPlayerPool()
    private var loadTasks: [Int: Task<Void, Never>] = [:]
    private let orgDefaultsKey = "multiplayer_preferred_org"
    private let chatFontDefaultsKey = "multiplayer_chat_font_px"

    init() {
        let savedRaw = UserDefaults.standard.string(forKey: "multiplayer_preferred_org")
        self.preferredOrg = HolodexOrg(rawValue: savedRaw ?? "") ?? .hololive

        let savedFont = UserDefaults.standard.integer(forKey: "multiplayer_chat_font_px")
        self.chatFontSizePx = (12...26).contains(savedFont) ? savedFont : 16

        self.playerPool.onResolutionChanged = { [weak self] slotId, label in
            self?.updateSlot(slotId) { slot in
                slot.qualityBadge = label
            }
        }
    }

    func adjustChatFontSize(delta: Int) {
        let next = max(12, min(26, chatFontSizePx + delta))
        chatFontSizePx = next
        UserDefaults.standard.set(next, forKey: chatFontDefaultsKey)
    }

    func updateFormFactor(_ newFactor: MobileFormFactor) {
        guard formFactor != newFactor else { return }
        formFactor = newFactor
        if splitCount > newFactor.maxPanes {
            setSplitCount(newFactor.maxPanes)
        }
    }

    func setSplitCount(_ count: Int) {
        let clamped = max(1, min(formFactor.maxPanes, count))
        splitCount = clamped

        // Stop any slots outside the visible range so hidden slots do not play unexpectedly
        for slotId in clamped..<slots.count {
            clearSlot(slotId)
        }

        if let chatId = activeChatSlotId, chatId >= clamped {
            activeChatSlotId = firstActiveVideoSlotId()
        }
        applyAudioMix()
    }

    func setPreferredOrg(_ org: HolodexOrg) {
        preferredOrg = org
        UserDefaults.standard.set(org.rawValue, forKey: orgDefaultsKey)
    }

    func openPicker(for slotId: Int) {
        pickerTargetSlotId = slotId
    }

    func closePicker() {
        pickerTargetSlotId = nil
    }

    func loadYouTube(slotId: Int, urlOrId: String, titleHint: String? = nil) {
        guard let videoId = YouTubeStreamExtractor.extractVideoId(from: urlOrId) else {
            updateSlot(slotId) { slot in
                slot.mode = .error
                slot.errorMessage = "올바른 YouTube URL 또는 영상 ID가 아닙니다."
            }
            return
        }

        loadTasks[slotId]?.cancel()
        pickerTargetSlotId = nil

        updateSlot(slotId) { slot in
            slot.videoId = videoId
            slot.title = (titleHint?.isEmpty == false ? titleHint! : videoId)
            slot.channelName = ""
            slot.qualityBadge = ""
            slot.mode = .loading
            slot.isPaused = false
            slot.errorMessage = nil
        }

        let task = Task { [weak self] in
            let extracted = await YouTubeStreamExtractor.extract(videoId: videoId)
            guard !Task.isCancelled, let self else { return }

            if let stream = extracted {
                self.updateSlot(slotId) { slot in
                    slot.videoId = stream.videoId
                    slot.title = stream.title
                    slot.channelName = stream.channelName
                    slot.isLive = stream.isLive
                    slot.qualityBadge = stream.qualityHint
                    slot.mode = .nativeAvPlayer
                    slot.errorMessage = nil
                }
                let effective = self.effectiveAudio(for: slotId)
                self.playerPool.play(
                    slotId: slotId,
                    url: stream.streamURL,
                    volume: effective.volume,
                    isMuted: effective.isMuted
                )
            } else {
                // Automatic WebView official embed fallback
                self.playerPool.clear(slotId: slotId)
                self.updateSlot(slotId) { slot in
                    slot.videoId = videoId
                    slot.mode = .webViewFallback
                    slot.errorMessage = "네이티브 추출 실패 — 공식 웹 임베드 모드"
                }
            }
            self.applyAudioMix()
        }
        loadTasks[slotId] = task
    }

    func retryNative(slotId: Int) {
        guard let videoId = slots[safe: slotId]?.videoId else { return }
        loadYouTube(slotId: slotId, urlOrId: videoId, titleHint: slots[safe: slotId]?.title)
    }

    func clearSlot(_ slotId: Int) {
        loadTasks[slotId]?.cancel()
        loadTasks[slotId] = nil
        playerPool.clear(slotId: slotId)
        updateSlot(slotId) { slot in
            slot.videoId = nil
            slot.title = ""
            slot.channelName = ""
            slot.qualityBadge = ""
            slot.mode = .empty
            slot.isPaused = false
            slot.errorMessage = nil
        }
        if soloSlotId == slotId {
            soloSlotId = nil
        }
        if activeChatSlotId == slotId {
            activeChatSlotId = firstActiveVideoSlotId()
        }
        applyAudioMix()
    }

    /// Opens chat for the requested slot.
    /// - Bar phone: moves that slot to the Top pane (even if it was Bottom), shows Chat in Bottom half.
    ///   Crucially, does NOT pause/mute any slot's audio!
    /// - iPad / Tablet:
    ///   * If any grid slot / grid cell is empty (e.g. 9-split with 8 videos playing), displays Chat inside that empty cell!
    ///   * If all slots are playing (e.g. all 9 of 9 playing), displays Chat in the wide Right Docked Panel!
    func openChat(for slotId: Int) {
        guard slots[safe: slotId]?.hasVideo == true else { return }
        activeChatSlotId = slotId
        if let isLive = slots[safe: slotId]?.isLive {
            chatTabMode = isLive ? .liveChat : .comments
        }
    }

    func closeChat() {
        activeChatSlotId = nil
    }

    func setVolume(slotId: Int, volume: Float) {
        let clamped = max(0.0, min(1.0, volume))
        updateSlot(slotId) { slot in
            slot.volume = clamped
            if clamped > 0.01 && slot.isMuted {
                slot.isMuted = false
            }
        }
        applyAudioMix()
    }

    func toggleMute(slotId: Int) {
        updateSlot(slotId) { slot in
            slot.isMuted.toggle()
        }
        applyAudioMix()
    }

    func toggleSolo(slotId: Int) {
        if soloSlotId == slotId {
            soloSlotId = nil
        } else {
            soloSlotId = slotId
        }
        applyAudioMix()
    }

    func togglePlayPause(slotId: Int) {
        guard slots[safe: slotId]?.mode == .nativeAvPlayer else { return }
        let newPaused = !(slots[slotId].isPaused)
        updateSlot(slotId) { slot in
            slot.isPaused = newPaused
        }
        playerPool.setPlaying(slotId: slotId, shouldPlay: !newPaused)
    }

    func activeChatSlot() -> StreamSlot? {
        guard let chatId = activeChatSlotId,
              let slot = slots[safe: chatId],
              slot.hasVideo else {
            return nil
        }
        return slot
    }

    func firstActiveVideoSlotId() -> Int? {
        for idx in 0..<splitCount {
            if slots[idx].hasVideo { return idx }
        }
        return nil
    }

    private func effectiveAudio(for slotId: Int) -> (volume: Float, isMuted: Bool) {
        guard let slot = slots[safe: slotId] else { return (0, true) }
        let mutedBySolo = (soloSlotId != nil && soloSlotId != slotId)
        let isMuted = slot.isMuted || mutedBySolo
        return (slot.volume, isMuted)
    }

    private func applyAudioMix() {
        for slot in slots {
            let eff = effectiveAudio(for: slot.id)
            playerPool.setAudio(slotId: slot.id, volume: eff.volume, isMuted: eff.isMuted)
        }
    }

    private func updateSlot(_ slotId: Int, mutate: (inout StreamSlot) -> Void) {
        guard slots.indices.contains(slotId) else { return }
        var copy = slots
        mutate(&copy[slotId])
        slots = copy
    }
}

extension Array {
    subscript(safe index: Int) -> Element? {
        indices.contains(index) ? self[index] : nil
    }
}
