package com.smalltyrant.multiplayer.ui

import android.annotation.SuppressLint
import android.webkit.CookieManager
import android.webkit.JavascriptInterface
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.smalltyrant.multiplayer.engine.YouTubeStreamExtractor

@SuppressLint("SetJavaScriptEnabled")
@Composable
fun HolodexPickerDialog(
    targetSlotIndex: Int,
    preferredOrg: String,
    onOrgChanged: (String) -> Unit,
    onStreamSelected: (videoId: String, title: String?) -> Unit,
    onDismiss: () -> Unit
) {
    var manualUrl by remember { mutableStateOf("") }
    var currentOrg by remember(preferredOrg) { mutableStateOf(preferredOrg) }
    val holodexUrl = remember(currentOrg) { "https://holodex.net/?org=$currentOrg" }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        Surface(
            modifier = Modifier
                .fillMaxSize()
                .padding(8.dp),
            shape = RoundedCornerShape(16.dp),
            color = BgDeep
        ) {
            Column(Modifier.fillMaxSize()) {
                // Header: Target cell + Holodex / Nijidex quick toggle + Close
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(SurfaceElevated)
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Text(
                        text = "셀 #${targetSlotIndex + 1} 방송 선택",
                        color = AccentCyan,
                        fontSize = 14.sp,
                        fontWeight = FontWeight.Bold,
                        modifier = Modifier.weight(1f)
                    )

                    FilterChip(
                        selected = currentOrg.equals("Hololive", ignoreCase = true),
                        onClick = {
                            currentOrg = "Hololive"
                            onOrgChanged("Hololive")
                        },
                        label = { Text("Holodex", fontSize = 12.sp) }
                    )

                    FilterChip(
                        selected = currentOrg.equals("Nijisanji", ignoreCase = true),
                        onClick = {
                            currentOrg = "Nijisanji"
                            onOrgChanged("Nijisanji")
                        },
                        label = { Text("Nijidex", fontSize = 12.sp) }
                    )

                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "닫기", tint = Color.White)
                    }
                }

                // Direct YouTube URL Input Bar
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(SurfaceGlass)
                        .padding(horizontal = 12.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    OutlinedTextField(
                        value = manualUrl,
                        onValueChange = { manualUrl = it },
                        placeholder = { Text("YouTube URL 붙여넣기...", fontSize = 12.sp) },
                        singleLine = true,
                        modifier = Modifier.weight(1f)
                    )
                    Button(
                        onClick = {
                            val id = YouTubeStreamExtractor.extractVideoId(manualUrl)
                            if (id != null) onStreamSelected(id, null)
                        },
                        enabled = YouTubeStreamExtractor.extractVideoId(manualUrl) != null,
                        shape = RoundedCornerShape(10.dp)
                    ) {
                        Icon(Icons.Rounded.PlayArrow, contentDescription = null, modifier = Modifier.size(18.dp))
                        Text("열기", fontSize = 12.sp)
                    }
                }

                // Embedded Holodex/Nijidex WebView with click-to-play interception
                AndroidView(
                    factory = { ctx ->
                        WebView(ctx).apply {
                            CookieManager.getInstance().setAcceptCookie(true)
                            CookieManager.getInstance().setAcceptThirdPartyCookies(this, true)
                            settings.javaScriptEnabled = true
                            settings.domStorageEnabled = true
                            webChromeClient = WebChromeClient()

                            addJavascriptInterface(object {
                                @JavascriptInterface
                                fun onVideoPicked(videoId: String, title: String) {
                                    post { onStreamSelected(videoId, title.ifBlank { null }) }
                                }
                            }, "MPBridge")

                            webViewClient = object : WebViewClient() {
                                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean {
                                    val url = request?.url?.toString() ?: return false
                                    val vid = YouTubeStreamExtractor.extractVideoId(url)
                                    if (vid != null) {
                                        onStreamSelected(vid, null)
                                        return true
                                    }
                                    return false
                                }

                                override fun onPageFinished(view: WebView?, url: String?) {
                                    super.onPageFinished(view, url)
                                    view?.evaluateJavascript(
                                        """
                                        (() => {
                                          if (window.__mpAndroidHook) return;
                                          window.__mpAndroidHook = true;
                                          document.addEventListener('click', (e) => {
                                            const a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
                                            if (!a) return;
                                            const href = a.getAttribute('href') || '';
                                            const m = href.match(/(?:^\/watch\/|holodex\.net\/watch\/|youtube\.com\/watch\?v=|youtu\.be\/)([A-Za-z0-9_-]{11})/);
                                            if (!m) return;
                                            e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
                                            const t = (a.innerText || '').trim().split('\n')[0] || '';
                                            if (window.MPBridge) window.MPBridge.onVideoPicked(m[1], t);
                                          }, true);
                                        })();
                                        """.trimIndent(),
                                        null
                                    )
                                }
                            }
                            tag = holodexUrl
                            loadUrl(holodexUrl)
                        }
                    },
                    update = { wv ->
                        if (wv.tag != holodexUrl) {
                            wv.tag = holodexUrl
                            wv.loadUrl(holodexUrl)
                        }
                    },
                    modifier = Modifier.fillMaxSize()
                )
            }
        }
    }
}
