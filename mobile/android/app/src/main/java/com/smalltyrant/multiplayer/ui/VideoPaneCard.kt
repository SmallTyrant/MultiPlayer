package com.smalltyrant.multiplayer.ui

import android.annotation.SuppressLint
import android.webkit.CookieManager
import android.webkit.WebChromeClient
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.annotation.OptIn
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import com.smalltyrant.multiplayer.model.PanePlaybackMode
import com.smalltyrant.multiplayer.model.StreamSlot
import kotlinx.coroutines.delay

@OptIn(UnstableApi::class)
@Composable
fun VideoPaneCard(
    slot: StreamSlot,
    exoPlayer: ExoPlayer?,
    isChatActiveForThisSlot: Boolean,
    modifier: Modifier = Modifier,
    onOpenPicker: () -> Unit,
    onOpenChat: () -> Unit,
    onTogglePlayPause: () -> Unit,
    onToggleMute: () -> Unit,
    onToggleSolo: () -> Unit,
    onVolumeChange: (Float) -> Unit,
    onClear: () -> Unit
) {
    var showOverlay by remember(slot.slotIndex) { mutableStateOf(true) }

    // Auto-hide controls after 3.5s while video is playing
    LaunchedEffect(showOverlay, slot.mode, slot.isPaused) {
        if (showOverlay && slot.mode == PanePlaybackMode.NATIVE_EXOPLAYER && !slot.isPaused) {
            delay(3500)
            showOverlay = false
        }
    }

    Surface(
        modifier = modifier
            .fillMaxSize()
            .clip(RoundedCornerShape(12.dp)),
        color = Color.Black,
        shape = RoundedCornerShape(12.dp),
        border = BorderStroke(
            width = if (isChatActiveForThisSlot) 1.5.dp else 1.dp,
            color = if (isChatActiveForThisSlot) AccentCyan else SubtleBorder
        )
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null
                ) {
                    if (slot.hasStream) showOverlay = !showOverlay
                }
        ) {
            when (slot.mode) {
                PanePlaybackMode.EMPTY -> {
                    EmptyStreamSlotContent(
                        slotIndex = slot.slotIndex,
                        onOpenPicker = onOpenPicker
                    )
                }

                PanePlaybackMode.LOADING -> {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            CircularProgressIndicator(color = AccentCyan, strokeWidth = 2.5.dp, modifier = Modifier.size(30.dp))
                            Text(
                                text = slot.title.ifBlank { "스트림 로딩 중..." },
                                color = Color(0xCCFFFFFF),
                                fontSize = 12.sp,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(horizontal = 16.dp)
                            )
                        }
                    }
                }

                PanePlaybackMode.NATIVE_EXOPLAYER -> {
                    if (exoPlayer != null) {
                        key(slot.slotIndex, slot.videoId) {
                            AndroidView(
                                factory = { ctx ->
                                    PlayerView(ctx).apply {
                                        useController = false
                                        resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
                                        player = exoPlayer
                                    }
                                },
                                update = { view ->
                                    if (view.player !== exoPlayer) {
                                        view.player = exoPlayer
                                    }
                                },
                                onRelease = { view ->
                                    // Detach ONLY the visual surface; NEVER stop/release ExoPlayer so audio continues!
                                    view.player = null
                                },
                                modifier = Modifier.fillMaxSize()
                            )
                        }
                    }
                }

                PanePlaybackMode.WEBVIEW_FALLBACK -> {
                    slot.videoId?.let { vid ->
                        EmbeddedYouTubeFallbackWebView(videoId = vid, modifier = Modifier.fillMaxSize())
                    }
                }

                PanePlaybackMode.ERROR -> {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            Text(slot.errorMessage ?: "재생 오류", color = Color(0xFFFF8A80), fontSize = 12.sp)
                            FilledTonalButton(onClick = onOpenPicker) {
                                Text("다른 방송 선택")
                            }
                        }
                    }
                }
            }

            // Always-accessible 1-tap slim Chat pill when overlay is hidden (zero tap-to-reveal delay!)
            if (slot.hasStream && !showOverlay && slot.mode == PanePlaybackMode.NATIVE_EXOPLAYER) {
                Surface(
                    onClick = onOpenChat,
                    shape = RoundedCornerShape(14.dp),
                    color = if (isChatActiveForThisSlot) AccentCyan else Color(0x99121824),
                    border = BorderStroke(1.dp, Color(0x44FFFFFF)),
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(8.dp)
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(4.dp),
                        modifier = Modifier.padding(horizontal = 9.dp, vertical = 5.dp)
                    ) {
                        Icon(
                            Icons.Rounded.ChatBubbleOutline,
                            contentDescription = "채팅",
                            tint = if (isChatActiveForThisSlot) Color(0xFF07131D) else Color.White,
                            modifier = Modifier.size(13.dp)
                        )
                        Text(
                            text = "채팅",
                            color = if (isChatActiveForThisSlot) Color(0xFF07131D) else Color.White,
                            fontSize = 11.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }
            }

            // Modern Floating Overlay Controls (always show slim top chat button when streaming)
            if (slot.hasStream) {
                AnimatedVisibility(
                    visible = showOverlay || slot.mode == PanePlaybackMode.WEBVIEW_FALLBACK,
                    enter = fadeIn(),
                    exit = fadeOut(),
                    modifier = Modifier.fillMaxSize()
                ) {
                    Box(Modifier.fillMaxSize()) {
                        // Top gradient header with title + Chat button + Picker + Close
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .align(Alignment.TopCenter)
                                .background(
                                    Brush.verticalGradient(
                                        listOf(Color(0xD80A0C12), Color.Transparent)
                                    )
                                )
                                .padding(horizontal = 8.dp, vertical = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            Surface(
                                color = if (slot.isLive) LiveRed else AccentCyan.copy(alpha = 0.25f),
                                shape = RoundedCornerShape(6.dp)
                            ) {
                                Text(
                                    text = "#${slot.slotIndex + 1}",
                                    color = Color.White,
                                    fontSize = 10.sp,
                                    fontWeight = FontWeight.Bold,
                                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                )
                            }

                            Text(
                                text = slot.title,
                                color = Color.White,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Medium,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.weight(1f)
                            )

                            // Prominent Chat button (moves bottom video to top on Bar phone / switches chat on Fold & Tablet)
                            FilledTonalButton(
                                onClick = onOpenChat,
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 2.dp),
                                shape = RoundedCornerShape(14.dp),
                                colors = ButtonDefaults.filledTonalButtonColors(
                                    containerColor = if (isChatActiveForThisSlot) AccentCyan else Color(0xAA1E2636),
                                    contentColor = if (isChatActiveForThisSlot) Color(0xFF07131D) else Color.White
                                ),
                                modifier = Modifier.height(28.dp)
                            ) {
                                Icon(Icons.Rounded.ChatBubbleOutline, contentDescription = "채팅", modifier = Modifier.size(13.dp))
                                Spacer(Modifier.width(4.dp))
                                Text("채팅", fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
                            }

                            IconButton(onClick = onOpenPicker, modifier = Modifier.size(28.dp)) {
                                Icon(Icons.Rounded.Tv, contentDescription = "방송 변경", tint = Color.White, modifier = Modifier.size(16.dp))
                            }

                            IconButton(onClick = onClear, modifier = Modifier.size(28.dp)) {
                                Icon(Icons.Rounded.Close, contentDescription = "닫기", tint = Color(0xCCFFFFFF), modifier = Modifier.size(16.dp))
                            }
                        }

                        // Bottom gradient bar with Play/Pause, Mute, Solo, Volume Slider
                        if (slot.mode == PanePlaybackMode.NATIVE_EXOPLAYER) {
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .align(Alignment.BottomCenter)
                                    .background(
                                        Brush.verticalGradient(
                                            listOf(Color.Transparent, Color(0xD80A0C12))
                                        )
                                    )
                                    .padding(horizontal = 8.dp, vertical = 4.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                IconButton(onClick = onTogglePlayPause, modifier = Modifier.size(30.dp)) {
                                    Icon(
                                        imageVector = if (slot.isPaused) Icons.Rounded.PlayArrow else Icons.Rounded.Pause,
                                        contentDescription = "재생/일시정지",
                                        tint = Color.White,
                                        modifier = Modifier.size(18.dp)
                                    )
                                }

                                IconButton(onClick = onToggleMute, modifier = Modifier.size(30.dp)) {
                                    Icon(
                                        imageVector = if (slot.isMuted || slot.volume <= 0.01f) Icons.Rounded.VolumeOff else Icons.Rounded.VolumeUp,
                                        contentDescription = "음소거",
                                        tint = if (slot.isMuted) LiveRed else Color.White,
                                        modifier = Modifier.size(17.dp)
                                    )
                                }

                                Slider(
                                    value = slot.volume,
                                    onValueChange = onVolumeChange,
                                    valueRange = 0f..1f,
                                    modifier = Modifier.weight(1f).height(26.dp),
                                    colors = SliderDefaults.colors(
                                        thumbColor = AccentCyan,
                                        activeTrackColor = AccentCyan
                                    )
                                )

                                Surface(
                                    onClick = onToggleSolo,
                                    shape = RoundedCornerShape(10.dp),
                                    color = if (slot.isSolo) AccentCyan else Color(0x44FFFFFF)
                                ) {
                                    Text(
                                        text = "SOLO",
                                        color = if (slot.isSolo) Color(0xFF07131D) else Color.White,
                                        fontSize = 10.sp,
                                        fontWeight = FontWeight.Bold,
                                        modifier = Modifier.padding(horizontal = 7.dp, vertical = 3.dp)
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun EmptyStreamSlotContent(
    slotIndex: Int,
    onOpenPicker: () -> Unit
) {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(SurfaceGlass)
            .clickable(onClick = onOpenPicker),
        contentAlignment = Alignment.Center
    ) {
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
            modifier = Modifier.padding(16.dp)
        ) {
            Box(
                modifier = Modifier
                    .size(44.dp)
                    .clip(CircleShape)
                    .background(AccentCyan.copy(alpha = 0.14f)),
                contentAlignment = Alignment.Center
            ) {
                Icon(Icons.Rounded.Add, contentDescription = null, tint = AccentCyan, modifier = Modifier.size(24.dp))
            }
            Text(
                text = "셀 #${slotIndex + 1}",
                color = Color(0xAAFFFFFF),
                fontSize = 12.sp,
                fontWeight = FontWeight.Medium
            )
            FilledTonalButton(
                onClick = onOpenPicker,
                shape = RoundedCornerShape(18.dp),
                colors = ButtonDefaults.filledTonalButtonColors(
                    containerColor = AccentCyan.copy(alpha = 0.2f),
                    contentColor = AccentCyan
                )
            ) {
                Icon(Icons.Rounded.LiveTv, contentDescription = null, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(6.dp))
                Text("방송목록 / URL 열기", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
            }
        }
    }
}

@SuppressLint("SetJavaScriptEnabled")
@Composable
private fun EmbeddedYouTubeFallbackWebView(videoId: String, modifier: Modifier = Modifier) {
    val appOrigin = "https://com.smalltyrant.multiplayer"
    val embedHtml = remember(videoId) {
        """
        <!DOCTYPE html>
        <html>
        <head>
          <meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no">
          <meta name="referrer" content="strict-origin-when-cross-origin">
          <style>
            html, body { margin: 0; padding: 0; width: 100%; height: 100%; background: #000; overflow: hidden; }
            iframe { position: fixed; inset: 0; width: 100%; height: 100%; border: 0; }
          </style>
        </head>
        <body>
          <iframe
            src="https://www.youtube-nocookie.com/embed/$videoId?autoplay=1&playsinline=1&rel=0&modestbranding=1&enablejsapi=1&origin=$appOrigin"
            referrerpolicy="strict-origin-when-cross-origin"
            allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share; fullscreen"
            allowfullscreen>
          </iframe>
        </body>
        </html>
        """.trimIndent()
    }

    AndroidView(
        factory = { ctx ->
            WebView(ctx).apply {
                setBackgroundColor(android.graphics.Color.BLACK)
                CookieManager.getInstance().setAcceptCookie(true)
                CookieManager.getInstance().setAcceptThirdPartyCookies(this, true)
                settings.javaScriptEnabled = true
                settings.domStorageEnabled = true
                settings.mediaPlaybackRequiresUserGesture = false
                settings.javaScriptCanOpenWindowsAutomatically = true
                settings.mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
                settings.userAgentString = settings.userAgentString.replace("; wv", "")
                webChromeClient = WebChromeClient()
                webViewClient = WebViewClient()
                tag = videoId
                loadDataWithBaseURL(appOrigin, embedHtml, "text/html", "UTF-8", null)
            }
        },
        update = { wv ->
            if (wv.tag != videoId) {
                wv.tag = videoId
                wv.loadDataWithBaseURL(appOrigin, embedHtml, "text/html", "UTF-8", null)
            }
        },
        modifier = modifier
    )
}
