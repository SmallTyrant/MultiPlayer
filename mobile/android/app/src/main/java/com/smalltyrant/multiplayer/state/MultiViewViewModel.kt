package com.smalltyrant.multiplayer.state

import android.app.Application
import android.content.Context
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.smalltyrant.multiplayer.engine.MultiAudioPlayerPool
import com.smalltyrant.multiplayer.engine.YouTubeStreamExtractor
import com.smalltyrant.multiplayer.model.ChatTabMode
import com.smalltyrant.multiplayer.model.DeviceFormFactor
import com.smalltyrant.multiplayer.model.MultiViewUiState
import com.smalltyrant.multiplayer.model.PanePlaybackMode
import com.smalltyrant.multiplayer.model.StreamSlot
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

class MultiViewViewModel(application: Application) : AndroidViewModel(application) {

    private val prefs = application.getSharedPreferences("multiplayer_mobile_prefs", Context.MODE_PRIVATE)
    val playerPool = MultiAudioPlayerPool(application.applicationContext)

    init {
        playerPool.onSlotPlaybackError = { slotIndex, errCode ->
            // If native ExoPlayer fails at runtime (e.g. expired/403 stream), auto-fallback to Error-153-safe official embed
            viewModelScope.launch {
                playerPool.stopSlot(slotIndex)
                _uiState.update { state ->
                    val cur = state.slots.getOrNull(slotIndex) ?: return@update state
                    if (cur.mode != PanePlaybackMode.NATIVE_EXOPLAYER || !cur.hasStream) return@update state
                    val updated = state.slots.toMutableList()
                    updated[slotIndex] = cur.copy(
                        mode = PanePlaybackMode.WEBVIEW_FALLBACK,
                        errorMessage = "ExoPlayer $errCode"
                    )
                    state.copy(
                        slots = updated,
                        toastMessage = "셀 #${slotIndex + 1}: 공식 Web 임베드로 자동 전환됨"
                    )
                }
            }
        }
    }

    private val loadJobs = mutableMapOf<Int, Job>()

    private val _uiState = MutableStateFlow(
        MultiViewUiState(
            preferredDexOrg = prefs.getString("preferred_dex_org", "Hololive") ?: "Hololive"
        )
    )
    val uiState: StateFlow<MultiViewUiState> = _uiState.asStateFlow()

    fun updateFormFactor(formFactor: DeviceFormFactor) {
        _uiState.update { state ->
            val max = if (formFactor == DeviceFormFactor.FOLD_OR_TABLET) 4 else 2
            val adjustedSplit = state.splitCount.coerceIn(1, max)
            // On Fold/Tablet with < 4 active splits, auto-target the first active stream for empty-space chat
            val autoChat = if (formFactor == DeviceFormFactor.FOLD_OR_TABLET && state.activeChatSlotIndex == null) {
                state.slots.take(adjustedSplit).firstOrNull { it.hasStream }?.slotIndex
            } else {
                state.activeChatSlotIndex
            }
            state.copy(
                formFactor = formFactor,
                splitCount = adjustedSplit,
                activeChatSlotIndex = autoChat
            )
        }
        applyAudioMix()
    }

    fun setSplitCount(count: Int) {
        val current = _uiState.value
        val clamped = count.coerceIn(1, current.maxSplits)
        for (i in clamped until 4) {
            loadJobs.remove(i)?.cancel()
            playerPool.stopSlot(i)
        }
        _uiState.update { state ->
            val cleanedSlots = state.slots.mapIndexed { idx, slot ->
                if (idx >= clamped) StreamSlot(slotIndex = idx) else slot
            }
            val nextChat = state.activeChatSlotIndex?.takeIf { it < clamped && cleanedSlots[it].hasStream }
            state.copy(
                splitCount = clamped,
                slots = cleanedSlots,
                activeChatSlotIndex = nextChat
            )
        }
        applyAudioMix()
    }

    fun openPickerForSlot(slotIndex: Int) {
        _uiState.update { it.copy(pickerTargetSlotIndex = slotIndex) }
    }

    fun closePicker() {
        _uiState.update { it.copy(pickerTargetSlotIndex = null) }
    }

    fun setPreferredDexOrg(org: String) {
        val normalized = if (org.equals("Nijisanji", ignoreCase = true)) "Nijisanji" else "Hololive"
        prefs.edit().putString("preferred_dex_org", normalized).apply()
        _uiState.update { it.copy(preferredDexOrg = normalized) }
    }

    fun loadYouTubeInSlot(slotIndex: Int, urlOrId: String, titleHint: String? = null) {
        val videoId = YouTubeStreamExtractor.extractVideoId(urlOrId)
        if (videoId == null) {
            showToast("유효한 YouTube URL 또는 영상 ID가 아닙니다.")
            return
        }

        loadJobs.remove(slotIndex)?.cancel()

        _uiState.update { state ->
            val updatedSlots = state.slots.toMutableList()
            val prev = updatedSlots[slotIndex]
            updatedSlots[slotIndex] = prev.copy(
                videoId = videoId,
                title = titleHint?.takeIf { it.isNotBlank() } ?: videoId,
                mode = PanePlaybackMode.LOADING,
                isPaused = false,
                errorMessage = null
            )
            // On Fold/Tablet with an empty chat space, automatically show chat for the newly loaded stream if none selected yet
            val nextChat = if (state.formFactor == DeviceFormFactor.FOLD_OR_TABLET && state.activeChatSlotIndex == null) {
                slotIndex
            } else {
                state.activeChatSlotIndex
            }
            state.copy(
                slots = updatedSlots,
                pickerTargetSlotIndex = null,
                activeChatSlotIndex = nextChat
            )
        }

        loadJobs[slotIndex] = viewModelScope.launch {
            val result = YouTubeStreamExtractor.extractStream(videoId)
            result.onSuccess { stream ->
                playerPool.loadStream(slotIndex, stream)
                _uiState.update { state ->
                    val updatedSlots = state.slots.toMutableList()
                    val cur = updatedSlots[slotIndex]
                    if (cur.videoId == videoId) {
                        updatedSlots[slotIndex] = cur.copy(
                            title = stream.title,
                            mode = PanePlaybackMode.NATIVE_EXOPLAYER,
                            isLive = stream.isLive,
                            errorMessage = null
                        )
                    }
                    state.copy(slots = updatedSlots)
                }
                applyAudioMix()
            }.onFailure { err ->
                // Automatic WebView official embed fallback if stream extraction is blocked/restricted
                playerPool.stopSlot(slotIndex)
                _uiState.update { state ->
                    val updatedSlots = state.slots.toMutableList()
                    val cur = updatedSlots[slotIndex]
                    if (cur.videoId == videoId) {
                        updatedSlots[slotIndex] = cur.copy(
                            mode = PanePlaybackMode.WEBVIEW_FALLBACK,
                            errorMessage = err.message
                        )
                    }
                    state.copy(
                        slots = updatedSlots,
                        toastMessage = "셀 #${slotIndex + 1}: 웹 모드로 전환됨 (${err.message?.take(40) ?: "제한된 스트림"})"
                    )
                }
            }
        }
    }

    fun retryNativeSlot(slotIndex: Int) {
        val cur = _uiState.value.slots.getOrNull(slotIndex) ?: return
        val vid = cur.videoId ?: return
        loadYouTubeInSlot(slotIndex, vid, cur.title)
    }

    fun clearSlot(slotIndex: Int) {
        loadJobs.remove(slotIndex)?.cancel()
        playerPool.stopSlot(slotIndex)
        _uiState.update { state ->
            val updated = state.slots.toMutableList()
            updated[slotIndex] = StreamSlot(slotIndex = slotIndex)
            val nextChat = if (state.activeChatSlotIndex == slotIndex) {
                if (state.formFactor == DeviceFormFactor.FOLD_OR_TABLET) {
                    updated.take(state.effectiveSplitCount).firstOrNull { it.hasStream }?.slotIndex
                } else null
            } else state.activeChatSlotIndex

            state.copy(slots = updated, activeChatSlotIndex = nextChat)
        }
        applyAudioMix()
    }

    /**
     * Opens Live Chat for the requested slot.
     * - Bar phone: moves target slot to Top and displays Chat on Bottom while keeping ALL slots' audio playing!
     * - Fold/Tablet: switches the empty-space (or overlay) Chat panel to the requested slot!
     */
    fun openChatForSlot(slotIndex: Int) {
        val slot = _uiState.value.slots.getOrNull(slotIndex) ?: return
        if (!slot.hasStream) {
            showToast("먼저 방송을 열어주세요.")
            return
        }
        _uiState.update { it.copy(activeChatSlotIndex = slotIndex) }
    }

    fun closeChat() {
        _uiState.update { it.copy(activeChatSlotIndex = null) }
    }

    fun setChatTabMode(mode: ChatTabMode) {
        _uiState.update { it.copy(chatTabMode = mode) }
    }

    fun togglePlayPause(slotIndex: Int) {
        _uiState.update { state ->
            val updated = state.slots.toMutableList()
            val cur = updated[slotIndex]
            val nextPaused = !cur.isPaused
            updated[slotIndex] = cur.copy(isPaused = nextPaused)
            playerPool.setPaused(slotIndex, nextPaused)
            state.copy(slots = updated)
        }
    }

    fun setVolume(slotIndex: Int, volume: Float) {
        _uiState.update { state ->
            val updated = state.slots.toMutableList()
            updated[slotIndex] = updated[slotIndex].copy(volume = volume.coerceIn(0f, 1f))
            state.copy(slots = updated)
        }
        applyAudioMix()
    }

    fun toggleMute(slotIndex: Int) {
        _uiState.update { state ->
            val updated = state.slots.toMutableList()
            val cur = updated[slotIndex]
            updated[slotIndex] = cur.copy(isMuted = !cur.isMuted)
            state.copy(slots = updated)
        }
        applyAudioMix()
    }

    fun toggleSolo(slotIndex: Int) {
        _uiState.update { state ->
            val updated = state.slots.toMutableList()
            val cur = updated[slotIndex]
            updated[slotIndex] = cur.copy(isSolo = !cur.isSolo)
            state.copy(slots = updated)
        }
        applyAudioMix()
    }

    fun setShowSettings(show: Boolean) {
        _uiState.update { it.copy(showSettingsSheet = show) }
    }

    fun setShowGoogleLogin(show: Boolean) {
        _uiState.update { it.copy(showGoogleLoginDialog = show) }
    }

    fun showToast(msg: String) {
        _uiState.update { it.copy(toastMessage = msg) }
    }

    fun consumeToast() {
        _uiState.update { it.copy(toastMessage = null) }
    }

    private fun applyAudioMix() {
        val activeSlots = _uiState.value.activeSlots
        val anySolo = activeSlots.any { it.hasStream && it.isSolo }
        for (slot in activeSlots) {
            val effectiveMute = slot.isMuted || (anySolo && !slot.isSolo)
            val vol = if (effectiveMute) 0f else slot.volume
            playerPool.setEffectiveVolume(slot.slotIndex, vol)
        }
    }

    override fun onCleared() {
        loadJobs.values.forEach { it.cancel() }
        playerPool.releaseAll()
        super.onCleared()
    }
}
