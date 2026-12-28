package com.smalltyrant.multiplayer.ui

import android.annotation.SuppressLint
import android.content.Context
import android.view.ViewGroup
import android.webkit.CookieManager
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.smalltyrant.multiplayer.model.ChatTabMode
import com.smalltyrant.multiplayer.model.StreamSlot

/**
 * Keeps YouTube Live Chat WebViews warm & preloaded in memory per (videoId, tabMode)
 * so tapping "채팅" opens immediately with zero cold-start delay!
 */
@SuppressLint("SetJavaScriptEnabled")
object ChatWebViewPool {
    private const val MAX_CACHED = 4
    private val cache = LinkedHashMap<String, WebView>(MAX_CACHED, 0.75f, true)

    fun chatUrlFor(videoId: String, tabMode: ChatTabMode): String {
        return when (tabMode) {
            ChatTabMode.LIVE_CHAT ->
                "https://www.youtube.com/live_chat?is_popout=1&v=$videoId&dark_theme=1"
            ChatTabMode.COMMENTS ->
                "https://m.youtube.com/watch?v=$videoId"
        }
    }

    fun preload(context: Context, videoId: String, tabMode: ChatTabMode = ChatTabMode.LIVE_CHAT) {
        if (videoId.isBlank()) return
        getOrCreate(context, videoId, tabMode)
    }

    fun getOrCreate(context: Context, videoId: String, tabMode: ChatTabMode): WebView {
        val url = chatUrlFor(videoId, tabMode)
        val key = "$videoId|${tabMode.name}"
        cache[key]?.let { existing ->
            (existing.parent as? ViewGroup)?.removeView(existing)
            return existing
        }

        // Evict oldest WebView if cache exceeds limit
        while (cache.size >= MAX_CACHED) {
            val oldestKey = cache.keys.firstOrNull() ?: break
            cache.remove(oldestKey)?.let { old ->
                (old.parent as? ViewGroup)?.removeView(old)
                old.destroy()
            }
        }

        val wv = WebView(context).apply {
            layoutParams = FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT
            )
            setBackgroundColor(android.graphics.Color.parseColor("#0F131A"))
            val cm = CookieManager.getInstance()
            cm.setAcceptCookie(true)
            cm.setAcceptThirdPartyCookies(this, true)
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.databaseEnabled = true
            settings.cacheMode = WebSettings.LOAD_DEFAULT
            settings.mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
            settings.userAgentString = settings.userAgentString.replace("; wv", "")
            webChromeClient = WebChromeClient()
            webViewClient = object : WebViewClient() {
                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean {
                    val scheme = request?.url?.scheme ?: return true
                    return !scheme.equals("https", ignoreCase = true)
                }

                override fun onPageFinished(view: WebView?, finishedUrl: String?) {
                    super.onPageFinished(view, finishedUrl)
                    CookieManager.getInstance().flush()
                    if (finishedUrl != null && finishedUrl.contains("m.youtube.com/watch", ignoreCase = true)) {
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
            tag = url
            loadUrl(url)
        }
        cache[key] = wv
        return wv
    }

    fun reload(videoId: String, tabMode: ChatTabMode) {
        val key = "$videoId|${tabMode.name}"
        cache[key]?.reload()
    }

    fun clearAll() {
        cache.values.forEach { wv ->
            (wv.parent as? ViewGroup)?.removeView(wv)
            runCatching { wv.destroy() }
        }
        cache.clear()
    }
}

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
    val context = LocalContext.current
    val videoId = targetSlot?.videoId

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

                IconButton(
                    onClick = {
                        if (!videoId.isNullOrBlank()) {
                            ChatWebViewPool.reload(videoId, tabMode)
                        }
                    },
                    modifier = Modifier.size(28.dp)
                ) {
                    Icon(Icons.Rounded.Refresh, contentDescription = "새로고침", tint = Color.White, modifier = Modifier.size(16.dp))
                }

                if (showCloseButton) {
                    IconButton(onClick = onClose, modifier = Modifier.size(28.dp)) {
                        Icon(Icons.Rounded.Close, contentDescription = "채팅 닫기", tint = Color.White, modifier = Modifier.size(17.dp))
                    }
                }
            }

            // Instant cached WebView Host (never re-creates or double-loads!)
            if (videoId.isNullOrBlank()) {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    Text(
                        text = "방송의 '채팅' 버튼을 누르면\n실시간 채팅창이 여기에 표시됩니다.",
                        color = Color(0x88FFFFFF),
                        fontSize = 12.5.sp
                    )
                }
            } else {
                key(videoId, tabMode) {
                    AndroidView(
                        factory = { ctx ->
                            FrameLayout(ctx).apply {
                                val wv = ChatWebViewPool.getOrCreate(context, videoId, tabMode)
                                (wv.parent as? ViewGroup)?.removeView(wv)
                                addView(
                                    wv,
                                    FrameLayout.LayoutParams(
                                        ViewGroup.LayoutParams.MATCH_PARENT,
                                        ViewGroup.LayoutParams.MATCH_PARENT
                                    )
                                )
                            }
                        },
                        onRelease = { container ->
                            // Detach WebView cleanly WITHOUT destroying it so re-opening chat is instant!
                            container.removeAllViews()
                        },
                        modifier = Modifier.fillMaxSize()
                    )
                }
            }
        }
    }
}
