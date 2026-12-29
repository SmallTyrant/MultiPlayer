import Foundation
import AVFoundation
import CoreGraphics

/// Manages up to 4 concurrent AVPlayer instances that mix audio simultaneously.
/// Unlocks full 4K / 1440p / 1080p60 resolution on every AVPlayerItem even inside small
/// split-screen AVPlayerLayer panes and over 5G/LTE ("expensive") networks.
@MainActor
final class MultiAudioPlayerPool {
    private var players: [Int: AVPlayer] = [:]
    private var sizeObservations: [Int: NSKeyValueObservation] = [:]
    var onResolutionChanged: ((Int, String) -> Void)?

    func getOrCreatePlayer(slotId: Int) -> AVPlayer {
        if let existing = players[slotId] {
            return existing
        }
        let player = AVPlayer()
        player.automaticallyWaitsToMinimizeStalling = true
        player.allowsExternalPlayback = false
        player.preventsDisplaySleepDuringVideoPlayback = true
        players[slotId] = player
        return player
    }

    func existingPlayer(slotId: Int) -> AVPlayer? {
        players[slotId]
    }

    func play(slotId: Int, url: URL, volume: Float, isMuted: Bool) {
        ensureMixAudioSession()
        let player = getOrCreatePlayer(slotId: slotId)
        let item = AVPlayerItem(url: url)

        // CRITICAL iOS HLS QUALITY FIXES:
        // 1. When preferredMaximumResolution is .zero (default), AVPlayer downscales HLS variants
        //    to match the small split-view AVPlayerLayer bounds (~360p-480p on split iPhone!).
        //    Explicitly setting 3840x2160 forces full 1080p/1440p/4K decoding regardless of pane size!
        let max4K = CGSize(width: 3840, height: 2160)
        item.preferredMaximumResolution = max4K
        item.preferredMaximumResolutionForExpensiveNetworks = max4K

        // 2. Remove bitrate & cellular caps and remove the old 4.0s buffer cap that choked ABR upshifts
        item.preferredPeakBitRate = 0
        item.preferredPeakBitRateForExpensiveNetworks = 0
        item.preferredForwardBufferDuration = 0

        // 3. Because YouTubeStreamExtractor places the highest-resolution variant FIRST in the master .m3u8,
        //    startsOnFirstEligibleVariant = true immediately starts at max resolution from Frame 1!
        item.startsOnFirstEligibleVariant = true

        observePresentationSize(slotId: slotId, item: item)

        player.replaceCurrentItem(with: item)
        player.volume = isMuted ? 0.0 : max(0.0, min(1.0, volume))
        player.isMuted = isMuted
        player.play()
    }

    private func observePresentationSize(slotId: Int, item: AVPlayerItem) {
        sizeObservations[slotId]?.invalidate()
        sizeObservations[slotId] = item.observe(\.presentationSize, options: [.initial, .new]) { [weak self] observedItem, _ in
            let size = observedItem.presentationSize
            let shortEdge = Int(min(size.width, size.height))
            let longEdge = Int(max(size.width, size.height))
            guard shortEdge > 0 && longEdge > 0 else { return }
            let label: String
            if longEdge >= 3800 || shortEdge >= 2100 {
                label = "4K"
            } else if longEdge >= 2500 || shortEdge >= 1400 {
                label = "1440p"
            } else {
                label = "\(shortEdge)p"
            }
            Task { @MainActor [weak self] in
                self?.onResolutionChanged?(slotId, label)
            }
        }
    }

    func setAudio(slotId: Int, volume: Float, isMuted: Bool) {
        guard let player = players[slotId] else { return }
        player.volume = isMuted ? 0.0 : max(0.0, min(1.0, volume))
        player.isMuted = isMuted
    }

    func setPlaying(slotId: Int, shouldPlay: Bool) {
        guard let player = players[slotId] else { return }
        if shouldPlay {
            ensureMixAudioSession()
            player.play()
        } else {
            player.pause()
        }
    }

    func clear(slotId: Int) {
        sizeObservations[slotId]?.invalidate()
        sizeObservations[slotId] = nil
        guard let player = players[slotId] else { return }
        player.pause()
        player.replaceCurrentItem(with: nil)
    }

    func releaseAll() {
        for (_, obs) in sizeObservations {
            obs.invalidate()
        }
        sizeObservations.removeAll()
        for (_, player) in players {
            player.pause()
            player.replaceCurrentItem(with: nil)
        }
        players.removeAll()
    }

    private func ensureMixAudioSession() {
        let session = AVAudioSession.sharedInstance()
        try? session.setCategory(
            .playback,
            mode: .default,
            options: [.mixWithOthers, .allowAirPlay, .allowBluetoothA2DP]
        )
        try? session.setActive(true)
    }
}
