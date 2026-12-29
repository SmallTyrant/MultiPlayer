import Foundation
import SwiftUI
import AVFoundation

@MainActor
final class MultiViewStore: ObservableObject {
    @Published var formFactor: MobileFormFactor = .barPhone
    @Published var splitCount: Int = 1
    @Published var slots: [StreamSlot] = (0..<4).map { StreamSlot(id: $0) }
    @Published var activeChatSlotId: Int? = nil
    @Published var chatTabMode: ChatTabMode = .liveChat
    @Published var soloSlotId: Int? = nil
    @Published var preferredOrg: HolodexOrg
    @Published var pickerTargetSlotId: Int? = nil
    @Published var isSettingsPresented: Bool = false

    let playerPool = MultiAudioPlayerPool()
    private var loadTasks: [Int: Task<Void, Never>] = [:]
    private let orgDefaultsKey = "multiplayer_preferred_org"

    init() {
        let savedRaw = UserDefaults.standard.string(forKey: "multiplayer_preferred_org")
        self.preferredOrg = HolodexOrg(rawValue: savedRaw ?? "") ?? .hololive
        self.playerPool.onResolutionChanged = { [weak self] slotId, label in
            self?.updateSlot(slotId) { slot in
                slot.qualityBadge = label
            }
        }
    }

    func updateFormFactor(_ newFactor: MobileFormFactor) {
        guard formFactor != newFactor else { return }
        formFactor = newFactor
        if splitCount > newFactor.maxPanes {
            setSplitCount(newFactor.maxPanes)
        }
        if newFactor == .tabletOrFold, splitCount < 4, activeChatSlotId == nil {
            activeChatSlotId = firstActiveVideoSlotId()
        }
    }

    func setSplitCount(_ count: Int) {
        let clamped = max(1, min(formFactor.maxPanes, count))
        splitCount = clamped

        // Stop any slots outside the visible range so hidden slots do not play unexpectedly
        for slotId in clamped..<4 {
            clearSlot(slotId)
        }

        if let chatId = activeChatSlotId, chatId >= clamped {
            activeChatSlotId = formFactor == .tabletOrFold && clamped < 4 ? firstActiveVideoSlotId() : nil
        }
        if formFactor == .tabletOrFold, clamped < 4, activeChatSlotId == nil {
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

        if formFactor == .tabletOrFold, splitCount < 4, activeChatSlotId == nil {
            activeChatSlotId = slotId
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
            if formFactor == .tabletOrFold && splitCount < 4 {
                activeChatSlotId = firstActiveVideoSlotId()
            } else {
                activeChatSlotId = nil
            }
        }
        applyAudioMix()
    }

    /// Opens chat for the requested slot.
    /// - Bar phone: moves that slot to the Top pane (even if it was Bottom), shows Chat in Bottom half.
    ///   Crucially, does NOT pause/mute any slot's audio!
    /// - Fold/Tablet: switches the chat target in the empty space (1-3 splits) or docked panel (4 splits).
    func openChat(for slotId: Int) {
        guard slots[safe: slotId]?.hasVideo == true else { return }
        if activeChatSlotId == slotId && formFactor == .barPhone {
            // Already chatting on this slot -> keep open (user closes via X)
            return
        }
        activeChatSlotId = slotId
        if let isLive = slots[safe: slotId]?.isLive {
            chatTabMode = isLive ? .liveChat : .comments
        }
    }

    /// Closes chat.
    /// - Bar phone: returns the swapped bottom video back to the bottom slot without interrupting audio.
    /// - Fold/Tablet 4-split: closes the docked right chat panel.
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

    func resolvedChatSlot() -> StreamSlot? {
        if let chatId = activeChatSlotId,
           let slot = slots[safe: chatId],
           slot.hasVideo {
            return slot
        }
        if formFactor == .tabletOrFold && splitCount < 4,
           let firstId = firstActiveVideoSlotId() {
            return slots[safe: firstId]
        }
        return nil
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
