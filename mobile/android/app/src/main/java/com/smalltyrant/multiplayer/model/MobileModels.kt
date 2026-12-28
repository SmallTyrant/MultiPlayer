package com.smalltyrant.multiplayer.model

import java.util.UUID

enum class DeviceFormFactor {
    /** Compact bar phone (< 600dp width): max 2 vertical splits (Top/Bottom) */
    BAR_PHONE,
    /** Unfolded foldable or tablet (>= 600dp width): max 4 splits (2x2 grid) */
    FOLD_OR_TABLET
}

enum class PanePlaybackMode {
    EMPTY,
    LOADING,
    NATIVE_EXOPLAYER,
    WEBVIEW_FALLBACK,
    ERROR
}

enum class ChatTabMode {
    LIVE_CHAT,
    COMMENTS
}

data class StreamSlot(
    val slotIndex: Int,
    val paneId: String = UUID.randomUUID().toString(),
    val videoId: String? = null,
    val title: String = "",
    val mode: PanePlaybackMode = PanePlaybackMode.EMPTY,
    val volume: Float = 1.0f,
    val isMuted: Boolean = false,
    val isSolo: Boolean = false,
    val isPaused: Boolean = false,
    val isLive: Boolean = false,
    val errorMessage: String? = null
) {
    val hasStream: Boolean get() = !videoId.isNullOrBlank()
    val youtubeWatchUrl: String? get() = videoId?.let { "https://www.youtube.com/watch?v=$it" }
    val officialEmbedUrl: String? get() = videoId?.let {
        "https://www.youtube-nocookie.com/embed/$it?autoplay=1&playsinline=1&rel=0"
    }
}

data class MultiViewUiState(
    val formFactor: DeviceFormFactor = DeviceFormFactor.BAR_PHONE,
    val splitCount: Int = 2,
    val slots: List<StreamSlot> = List(4) { StreamSlot(slotIndex = it) },
    /** Which slot's chat is currently displayed (null = chat closed on Bar phone) */
    val activeChatSlotIndex: Int? = null,
    val chatTabMode: ChatTabMode = ChatTabMode.LIVE_CHAT,
    /** Remembered Holodex / Nijidex organization ("Hololive" or "Nijisanji") */
    val preferredDexOrg: String = "Hololive",
    val pickerTargetSlotIndex: Int? = null,
    val showSettingsSheet: Boolean = false,
    val showGoogleLoginDialog: Boolean = false,
    val toastMessage: String? = null
) {
    val maxSplits: Int
        get() = if (formFactor == DeviceFormFactor.FOLD_OR_TABLET) 4 else 2

    val effectiveSplitCount: Int
        get() = splitCount.coerceIn(1, maxSplits)

    val activeSlots: List<StreamSlot>
        get() = slots.take(effectiveSplitCount)
}
