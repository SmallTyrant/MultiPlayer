package com.smalltyrant.multiplayer.ui

import android.webkit.CookieManager
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.smalltyrant.multiplayer.model.DeviceFormFactor
import com.smalltyrant.multiplayer.model.MultiViewUiState
import com.smalltyrant.multiplayer.state.MultiViewViewModel

@Composable
fun MultiViewScreen(viewModel: MultiViewViewModel) {
    val state by viewModel.uiState.collectAsState()
    val config = LocalConfiguration.current
    val context = androidx.compose.ui.platform.LocalContext.current
    val snackbarHostState = remember { SnackbarHostState() }

    // Pre-warm live chat WebViews in the background as soon as streams load so tapping "채팅" is instant!
    val activeVideoIds = state.activeSlots.mapNotNull { it.videoId }
    LaunchedEffect(activeVideoIds) {
        activeVideoIds.forEach { vid ->
            ChatWebViewPool.preload(context, vid)
        }
    }

    // Detect Bar phone (< 600dp) vs Unfolded Foldable / Tablet (>= 600dp) dynamically on fold/rotate
    val detectedFormFactor = if (config.screenWidthDp >= 600) {
        DeviceFormFactor.FOLD_OR_TABLET
    } else {
        DeviceFormFactor.BAR_PHONE
    }

    LaunchedEffect(detectedFormFactor) {
        viewModel.updateFormFactor(detectedFormFactor)
    }

    LaunchedEffect(state.toastMessage) {
        state.toastMessage?.let { msg ->
            snackbarHostState.showSnackbar(msg, duration = SnackbarDuration.Short)
            viewModel.consumeToast()
        }
    }

    Scaffold(
        containerColor = BgDeep,
        snackbarHost = { SnackbarHost(snackbarHostState) },
        topBar = {
            CompactModernTopBar(
                state = state,
                onSelectSplit = { viewModel.setSplitCount(it) },
                onSelectDexOrg = { viewModel.setPreferredDexOrg(it) },
                onOpenSettings = { viewModel.setShowSettings(true) }
            )
        }
    ) { innerPadding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .padding(6.dp)
        ) {
            when (state.formFactor) {
                DeviceFormFactor.BAR_PHONE -> BarPhoneLayout(state, viewModel)
                DeviceFormFactor.FOLD_OR_TABLET -> FoldAndTabletLayout(state, viewModel)
            }
        }
    }

    // Holodex / Nijidex + YouTube URL Picker Dialog
    state.pickerTargetSlotIndex?.let { targetIdx ->
        HolodexPickerDialog(
            targetSlotIndex = targetIdx,
            preferredOrg = state.preferredDexOrg,
            onOrgChanged = { viewModel.setPreferredDexOrg(it) },
            onStreamSelected = { vid, title -> viewModel.loadYouTubeInSlot(targetIdx, vid, title) },
            onDismiss = { viewModel.closePicker() }
        )
    }

    // Settings Bottom Sheet (includes Google Login for chat)
    if (state.showSettingsSheet) {
        SettingsModalSheet(
            preferredOrg = state.preferredDexOrg,
            onOrgChanged = { viewModel.setPreferredDexOrg(it) },
            onOpenGoogleLogin = { viewModel.setShowGoogleLogin(true) },
            onClearCookies = {
                CookieManager.getInstance().removeAllCookies(null)
                CookieManager.getInstance().flush()
                viewModel.showToast("Google 로그인 세션이 초기화되었습니다.")
            },
            onDismiss = { viewModel.setShowSettings(false) }
        )
    }

    if (state.showGoogleLoginDialog) {
        GoogleLoginWebViewDialog(
            onLoginCompleted = {
                viewModel.setShowGoogleLogin(false)
                viewModel.showToast("Google 로그인 완료! 이제 채팅을 입력할 수 있습니다.")
            },
            onDismiss = { viewModel.setShowGoogleLogin(false) }
        )
    }
}

@Composable
private fun CompactModernTopBar(
    state: MultiViewUiState,
    onSelectSplit: (Int) -> Unit,
    onSelectDexOrg: (String) -> Unit,
    onOpenSettings: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(SurfaceGlass)
            .statusBarsPadding()
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp)
    ) {
            val verText = remember { "v1.1.0" }
            Text(
                text = "MultiPlayer $verText",
                color = AccentCyan,
                fontSize = 13.sp,
                fontWeight = FontWeight.Bold
            )

        Spacer(Modifier.width(4.dp))

        // Split count chips: Bar phone = 1..2, Fold/Tablet = 1..4
        val options = (1..state.maxSplits).toList()
        options.forEach { count ->
            val selected = state.effectiveSplitCount == count
            Surface(
                onClick = { onSelectSplit(count) },
                shape = RoundedCornerShape(8.dp),
                color = if (selected) AccentCyan else SurfaceElevated
            ) {
                Text(
                    text = "${count}분할",
                    color = if (selected) Color(0xFF07131D) else Color(0xCCFFFFFF),
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 4.dp)
                )
            }
        }

        Spacer(Modifier.weight(1f))

        // Quick Holodex / Nijidex indicator toggle
        val isNiji = state.preferredDexOrg.equals("Nijisanji", ignoreCase = true)
        Surface(
            onClick = { onSelectDexOrg(if (isNiji) "Hololive" else "Nijisanji") },
            shape = RoundedCornerShape(8.dp),
            color = if (isNiji) AccentViolet.copy(alpha = 0.35f) else AccentCyan.copy(alpha = 0.2f)
        ) {
            Text(
                text = if (isNiji) "Nijidex" else "Holodex",
                color = Color.White,
                fontSize = 11.sp,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier.padding(horizontal = 8.dp, vertical = 4.dp)
            )
        }

        IconButton(onClick = onOpenSettings, modifier = Modifier.size(32.dp)) {
            Icon(Icons.Rounded.Settings, contentDescription = "설정", tint = Color.White, modifier = Modifier.size(19.dp))
        }
    }
}

/**
 * Bar-type smartphone layout (max 2 vertical splits: Top/Bottom):
 * - No chat open: Top = slot 0, Bottom = slot 1 (both playing simultaneous audio).
 * - Chat opened on Top (slot 0): Top = slot 0, Bottom = Chat for slot 0 (slot 1 audio keeps playing!).
 * - Chat opened on Bottom (slot 1): Slot 1 moves UP to Top, Bottom = Chat for slot 1 (slot 0 audio keeps playing!).
 * - Closing chat (×) restores slot 0 Top / slot 1 Bottom seamlessly with zero audio interruption!
 */
@Composable
private fun BarPhoneLayout(state: MultiViewUiState, viewModel: MultiViewViewModel) {
    val chatSlotIdx = state.activeChatSlotIndex
    val splits = state.effectiveSplitCount

    Column(
        modifier = Modifier.fillMaxSize(),
        verticalArrangement = Arrangement.spacedBy(6.dp)
    ) {
        if (chatSlotIdx != null && chatSlotIdx < splits) {
            // Top area: the broadcast currently being chatted on (if Bottom was chosen, it moves UP here!)
            val focusedSlot = state.slots[chatSlotIdx]
            VideoPaneCard(
                slot = focusedSlot,
                exoPlayer = viewModel.playerPool.getPlayerOrNull(focusedSlot.slotIndex),
                isChatActiveForThisSlot = true,
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(0.42f),
                onOpenPicker = { viewModel.openPickerForSlot(focusedSlot.slotIndex) },
                onOpenChat = { viewModel.openChatForSlot(focusedSlot.slotIndex) },
                onTogglePlayPause = { viewModel.togglePlayPause(focusedSlot.slotIndex) },
                onToggleMute = { viewModel.toggleMute(focusedSlot.slotIndex) },
                onToggleSolo = { viewModel.toggleSolo(focusedSlot.slotIndex) },
                onVolumeChange = { viewModel.setVolume(focusedSlot.slotIndex, it) },
                onClear = { viewModel.clearSlot(focusedSlot.slotIndex) }
            )

            // Bottom area: Live Chat / Comments panel with × close button (restores original layout on close)
            YouTubeChatPanel(
                targetSlot = focusedSlot,
                tabMode = state.chatTabMode,
                showCloseButton = true,
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(0.58f),
                onTabChange = { viewModel.setChatTabMode(it) },
                onOpenGoogleLogin = { viewModel.setShowGoogleLogin(true) },
                onClose = { viewModel.closeChat() }
            )
        } else {
            // Standard 1-split or Top/Bottom 2-split
            for (idx in 0 until splits) {
                val slot = state.slots[idx]
                VideoPaneCard(
                    slot = slot,
                    exoPlayer = viewModel.playerPool.getPlayerOrNull(slot.slotIndex),
                    isChatActiveForThisSlot = false,
                    modifier = Modifier
                        .fillMaxWidth()
                        .weight(1f),
                    onOpenPicker = { viewModel.openPickerForSlot(slot.slotIndex) },
                    onOpenChat = { viewModel.openChatForSlot(slot.slotIndex) },
                    onTogglePlayPause = { viewModel.togglePlayPause(slot.slotIndex) },
                    onToggleMute = { viewModel.toggleMute(slot.slotIndex) },
                    onToggleSolo = { viewModel.toggleSolo(slot.slotIndex) },
                    onVolumeChange = { viewModel.setVolume(slot.slotIndex, it) },
                    onClear = { viewModel.clearSlot(slot.slotIndex) }
                )
            }
        }
    }
}

/**
 * Fold (unfolded) & Tablet layout (up to 4 splits: 2×2 grid):
 * - 1 split: Left video + Right empty space = persistent Chat panel
 * - 2 splits: Left 2 stacked videos + Right empty space = persistent Chat panel
 * - 3 splits: 2×2 grid where slots 0, 1, 2 are videos + 4th empty cell = persistent Chat panel
 * - 4 splits: 2×2 grid of all 4 videos + optional right-docked Chat panel when a broadcast's Chat button is tapped
 */
@Composable
private fun FoldAndTabletLayout(state: MultiViewUiState, viewModel: MultiViewViewModel) {
    val splits = state.effectiveSplitCount
    val chatSlot = state.activeChatSlotIndex?.let { state.slots.getOrNull(it) }
        ?: state.activeSlots.firstOrNull { it.hasStream }

    @Composable
    fun RenderSlot(idx: Int, modifier: Modifier) {
        val slot = state.slots[idx]
        VideoPaneCard(
            slot = slot,
            exoPlayer = viewModel.playerPool.getPlayerOrNull(slot.slotIndex),
            isChatActiveForThisSlot = chatSlot?.slotIndex == slot.slotIndex && slot.hasStream,
            modifier = modifier,
            onOpenPicker = { viewModel.openPickerForSlot(slot.slotIndex) },
            onOpenChat = { viewModel.openChatForSlot(slot.slotIndex) },
            onTogglePlayPause = { viewModel.togglePlayPause(slot.slotIndex) },
            onToggleMute = { viewModel.toggleMute(slot.slotIndex) },
            onToggleSolo = { viewModel.toggleSolo(slot.slotIndex) },
            onVolumeChange = { viewModel.setVolume(slot.slotIndex, it) },
            onClear = { viewModel.clearSlot(slot.slotIndex) }
        )
    }

    when (splits) {
        1 -> {
            Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                RenderSlot(0, Modifier.weight(0.65f).fillMaxHeight())
                YouTubeChatPanel(
                    targetSlot = chatSlot,
                    tabMode = state.chatTabMode,
                    showCloseButton = false,
                    modifier = Modifier.weight(0.35f).fillMaxHeight(),
                    onTabChange = { viewModel.setChatTabMode(it) },
                    onOpenGoogleLogin = { viewModel.setShowGoogleLogin(true) },
                    onClose = { viewModel.closeChat() }
                )
            }
        }

        2 -> {
            Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Column(Modifier.weight(0.62f).fillMaxHeight(), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    RenderSlot(0, Modifier.weight(1f).fillMaxWidth())
                    RenderSlot(1, Modifier.weight(1f).fillMaxWidth())
                }
                YouTubeChatPanel(
                    targetSlot = chatSlot,
                    tabMode = state.chatTabMode,
                    showCloseButton = false,
                    modifier = Modifier.weight(0.38f).fillMaxHeight(),
                    onTabChange = { viewModel.setChatTabMode(it) },
                    onOpenGoogleLogin = { viewModel.setShowGoogleLogin(true) },
                    onClose = { viewModel.closeChat() }
                )
            }
        }

        3 -> {
            Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    RenderSlot(0, Modifier.weight(1f).fillMaxHeight())
                    RenderSlot(1, Modifier.weight(1f).fillMaxHeight())
                }
                Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    RenderSlot(2, Modifier.weight(1f).fillMaxHeight())
                    // 4th empty cell automatically hosts the persistent Live Chat panel!
                    YouTubeChatPanel(
                        targetSlot = chatSlot,
                        tabMode = state.chatTabMode,
                        showCloseButton = false,
                        modifier = Modifier.weight(1f).fillMaxHeight(),
                        onTabChange = { viewModel.setChatTabMode(it) },
                        onOpenGoogleLogin = { viewModel.setShowGoogleLogin(true) },
                        onClose = { viewModel.closeChat() }
                    )
                }
            }
        }

        else -> { // 4 splits (full 2x2 grid + optional docked side chat when user taps Chat)
            Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Column(Modifier.weight(1f).fillMaxHeight(), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        RenderSlot(0, Modifier.weight(1f).fillMaxHeight())
                        RenderSlot(1, Modifier.weight(1f).fillMaxHeight())
                    }
                    Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        RenderSlot(2, Modifier.weight(1f).fillMaxHeight())
                        RenderSlot(3, Modifier.weight(1f).fillMaxHeight())
                    }
                }

                if (state.activeChatSlotIndex != null) {
                    YouTubeChatPanel(
                        targetSlot = chatSlot,
                        tabMode = state.chatTabMode,
                        showCloseButton = true,
                        modifier = Modifier.width(340.dp).fillMaxHeight(),
                        onTabChange = { viewModel.setChatTabMode(it) },
                        onOpenGoogleLogin = { viewModel.setShowGoogleLogin(true) },
                        onClose = { viewModel.closeChat() }
                    )
                }
            }
        }
    }
}
