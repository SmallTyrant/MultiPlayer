import SwiftUI
import AVFoundation
import UIKit

@main
struct MultiPlayerApp: App {
    @StateObject private var store = MultiViewStore()

    init() {
        configureAudioSession()
    }

    var body: some Scene {
        WindowGroup {
            MultiViewScreen(store: store)
                .preferredColorScheme(.dark)
                .onAppear {
                    UIApplication.shared.isIdleTimerDisabled = true
                    configureAudioSession()
                }
        }
    }

    private func configureAudioSession() {
        do {
            let session = AVAudioSession.sharedInstance()
            try session.setCategory(
                .playback,
                mode: .default,
                options: [.mixWithOthers, .allowAirPlay, .allowBluetoothA2DP]
            )
            try session.setActive(true)
        } catch {
            print("[MultiPlayer] AVAudioSession config error: \(error)")
        }
    }
}
