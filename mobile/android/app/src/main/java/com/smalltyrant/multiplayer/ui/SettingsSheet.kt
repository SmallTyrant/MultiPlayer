package com.smalltyrant.multiplayer.ui

import android.annotation.SuppressLint
import android.webkit.CookieManager
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Login
import androidx.compose.material.icons.rounded.Logout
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

private const val GOOGLE_YOUTUBE_LOGIN_URL =
    "https://accounts.google.com/ServiceLogin?service=youtube&passive=true&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Dmobile%26hl%3Dko%26next%3Dhttps%253A%252F%252Fm.youtube.com%252F"

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsModalSheet(
    preferredOrg: String,
    onOrgChanged: (String) -> Unit,
    onOpenGoogleLogin: () -> Unit,
    onClearCookies: () -> Unit,
    onDismiss: () -> Unit
) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        containerColor = SurfaceGlass,
        contentColor = Color.White
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 20.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            Text("설정", fontSize = 18.sp, fontWeight = FontWeight.Bold, color = AccentCyan)

            // Google Login section (persisted via CookieManager for Live Chat & Comments)
            Surface(
                color = SurfaceElevated,
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("YouTube 채팅용 Google 계정", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                    Text(
                        "로그인하면 세션이 로컬에 유지되어 채팅 및 댓글을 바로 작성할 수 있습니다.",
                        fontSize = 12.sp,
                        color = Color(0xAAFFFFFF)
                    )
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Button(
                            onClick = {
                                onDismiss()
                                onOpenGoogleLogin()
                            },
                            shape = RoundedCornerShape(12.dp)
                        ) {
                            Icon(Icons.Rounded.Login, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("Google 로그인")
                        }

                        OutlinedButton(
                            onClick = onClearCookies,
                            shape = RoundedCornerShape(12.dp)
                        ) {
                            Icon(Icons.Rounded.Logout, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("로그아웃")
                        }
                    }
                }
            }

            // Default Holodex / Nijidex selection
            Surface(
                color = SurfaceElevated,
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("기본 방송목록", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        FilterChip(
                            selected = preferredOrg.equals("Hololive", ignoreCase = true),
                            onClick = { onOrgChanged("Hololive") },
                            label = { Text("Holodex (Hololive)") }
                        )
                        FilterChip(
                            selected = preferredOrg.equals("Nijisanji", ignoreCase = true),
                            onClick = { onOrgChanged("Nijisanji") },
                            label = { Text("Nijidex (Nijisanji)") }
                        )
                    }
                }
            }

            Spacer(Modifier.height(16.dp))
        }
    }
}

@SuppressLint("SetJavaScriptEnabled")
@Composable
fun GoogleLoginWebViewDialog(
    onLoginCompleted: () -> Unit,
    onDismiss: () -> Unit
) {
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
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(SurfaceElevated)
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        text = "Google 로그인 (YouTube 채팅용)",
                        color = AccentCyan,
                        fontSize = 14.sp,
                        fontWeight = FontWeight.Bold,
                        modifier = Modifier.weight(1f)
                    )
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "닫기", tint = Color.White)
                    }
                }

                AndroidView(
                    factory = { ctx ->
                        WebView(ctx).apply {
                            val cm = CookieManager.getInstance()
                            cm.setAcceptCookie(true)
                            cm.setAcceptThirdPartyCookies(this, true)
                            settings.javaScriptEnabled = true
                            settings.domStorageEnabled = true
                            settings.databaseEnabled = true
                            // Strip "; wv" token so Google OAuth allows sign-in cleanly inside native WebView
                            settings.userAgentString = settings.userAgentString.replace("; wv", "")
                            webChromeClient = WebChromeClient()
                            webViewClient = object : WebViewClient() {
                                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean {
                                    val scheme = request?.url?.scheme ?: return true
                                    return !scheme.equals("https", ignoreCase = true)
                                }

                                override fun onPageFinished(view: WebView?, url: String?) {
                                    super.onPageFinished(view, url)
                                    CookieManager.getInstance().flush()
                                    if (url != null &&
                                        (url.startsWith("https://m.youtube.com") || url.startsWith("https://www.youtube.com")) &&
                                        !url.contains("/signin", ignoreCase = true)
                                    ) {
                                        onLoginCompleted()
                                    }
                                }
                            }
                            loadUrl(GOOGLE_YOUTUBE_LOGIN_URL)
                        }
                    },
                    modifier = Modifier.fillMaxSize()
                )
            }
        }
    }
}
