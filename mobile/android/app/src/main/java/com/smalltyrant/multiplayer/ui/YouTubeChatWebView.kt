package com.smalltyrant.multiplayer.ui

import android.annotation.SuppressLint
import android.webkit.CookieManager
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Login
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.smalltyrant.multiplayer.model.ChatTabMode
import com.smalltyrant.multiplayer.model.StreamSlot

@SuppressLint("SetJavaScriptEnabled")
@Composable
fun YouTubeChatPanel(
    targetSlot: StreamSlot?,
    tabMode: ChatTabMode,
    showCloseButton: Boolean,
    modifier: Modifier = Modifier,
    onTabChange: (ChatTabMode) -> Unit,
    onOpenGoogleLogin: () -> Unit,
    onClose: () -> Unit
) {
    var reloadNonce by remember { mutableIntStateOf(0) }

    val targetUrl = remember(targetSlot?.videoId, tabMode, reloadNonce) {
        val vid = targetSlot?.videoId ?: return@remember null
        when (tabMode) {
            ChatTabMode.LIVE_CHAT ->
                "https://www.youtube.com/live_chat?is_popout=1&v=$vid&dark_theme=1"
            ChatTabMode.COMMENTS ->
                "https://m.youtube.com/watch?v=$vid"
        }
    }

    Surface(
        modifier = modifier
            .fillMaxSize()
            .clip(RoundedCornerShape(12.dp)),
        color = SurfaceGlass,
        shape = RoundedCornerShape(12.dp),
        border = BorderStroke(1.dp, SubtleBorder)
    ) {
        Column(Modifier.fillMaxSize()) {
            // Sleek Header Bar
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(SurfaceElevated)
                    .padding(horizontal = 8.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                FilterChip(
                    selected = tabMode == ChatTabMode.LIVE_CHAT,
                    onClick = { onTabChange(ChatTabMode.LIVE_CHAT) },
                    label = { Text("채팅", fontSize = 11.sp) },
                    modifier = Modifier.height(28.dp)
                )
                FilterChip(
                    selected = tabMode == ChatTabMode.COMMENTS,
                    onClick = { onTabChange(ChatTabMode.COMMENTS) },
                    label = { Text("댓글", fontSize = 11.sp) },
                    modifier = Modifier.height(28.dp)
                )

                Text(
                    text = targetSlot?.let { "#${it.slotIndex + 1} · ${it.title}" } ?: "채팅할 방송을 선택하세요",
                    color = Color(0xBBFFFFFF),
                    fontSize = 11.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )

                IconButton(onClick = onOpenGoogleLogin, modifier = Modifier.size(28.dp)) {
                    Icon(Icons.Rounded.Login, contentDescription = "Google 로그인", tint = AccentCyan, modifier = Modifier.size(16.dp))
                }

                IconButton(onClick = { reloadNonce++ }, modifier = Modifier.size(28.dp)) {
                    Icon(Icons.Rounded.Refresh, contentDescription = "새로고침", tint = Color.White, modifier = Modifier.size(16.dp))
                }

                if (showCloseButton) {
                    IconButton(onClick = onClose, modifier = Modifier.size(28.dp)) {
                        Icon(Icons.Rounded.Close, contentDescription = "채팅 닫기", tint = Color.White, modifier = Modifier.size(17.dp))
                    }
                }
            }

            // Persistent WebView Host
            if (targetUrl == null) {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    Text(
                        text = "방송의 '채팅' 버튼을 누르면\n실시간 채팅창이 여기에 표시됩니다.",
                        color = Color(0x88FFFFFF),
                        fontSize = 12.5.sp
                    )
                }
            } else {
                AndroidView(
                    factory = { ctx ->
                        WebView(ctx).apply {
                            val cm = CookieManager.getInstance()
                            cm.setAcceptCookie(true)
                            cm.setAcceptThirdPartyCookies(this, true)
                            settings.javaScriptEnabled = true
                            settings.domStorageEnabled = true
                            settings.databaseEnabled = true
                            settings.mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
                            webChromeClient = WebChromeClient()
                            webViewClient = object : WebViewClient() {
                                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean {
                                    val scheme = request?.url?.scheme ?: return true
                                    return !scheme.equals("https", ignoreCase = true)
                                }

                                override fun onPageFinished(view: WebView?, url: String?) {
                                    super.onPageFinished(view, url)
                                    CookieManager.getInstance().flush()
                                    // Mute & hide duplicate mobile web player in Comments mode so only native ExoPlayer audio plays
                                    if (url != null && url.contains("m.youtube.com/watch", ignoreCase = true)) {
                                        view?.evaluateJavascript(
                                            """
                                            (() => {
                                              const hide = () => {
                                                document.querySelectorAll('video').forEach(v => { v.muted = true; try { v.pause(); } catch {} });
                                                const p = document.querySelector('#player-container-id, .player-container');
                                                if (p) p.style.display = 'none';
                                              };
                                              hide(); setInterval(hide, 1000);
                                            })();
                                            """.trimIndent(),
                                            null
                                        )
                                    }
                                }
                            }
                            loadUrl(targetUrl)
                        }
                    },
                    update = { wv ->
                        if (wv.tag != targetUrl) {
                            wv.tag = targetUrl
                            wv.loadUrl(targetUrl)
                        }
                    },
                    modifier = Modifier.fillMaxSize()
                )
            }
        }
    }
}
