import Foundation
import AVFoundation

/// Manages up to 4 concurrent AVPlayer instances that mix audio simultaneously.
/// Crucially, detaching a video surface (AVPlayerLayer) does NOT pause or release
/// the underlying AVPlayer, so audio keeps playing while chatting on Bar-type iPhones.
@MainActor
final class MultiAudioPlayerPool {
    private var players: [Int: AVPlayer] = [:]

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
        item.preferredForwardBufferDuration = 4.0
        player.replaceCurrentItem(with: item)
        player.volume = isMuted ? 0.0 : max(0.0, min(1.0, volume))
        player.isMuted = isMuted
        player.play()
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
        guard let player = players[slotId] else { return }
        player.pause()
        player.replaceCurrentItem(with: nil)
    }

    func releaseAll() {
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
