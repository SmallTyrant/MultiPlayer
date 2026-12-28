package com.smalltyrant.multiplayer

import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.lifecycle.viewmodel.compose.viewModel
import com.smalltyrant.multiplayer.state.MultiViewViewModel
import com.smalltyrant.multiplayer.ui.ChatWebViewPool
import com.smalltyrant.multiplayer.ui.MultiPlayerTheme
import com.smalltyrant.multiplayer.ui.MultiViewScreen

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        setContent {
            MultiPlayerTheme {
                val vm: MultiViewViewModel = viewModel()
                MultiViewScreen(viewModel = vm)
            }
        }
    }

    override fun onDestroy() {
        ChatWebViewPool.clearAll()
        super.onDestroy()
    }
}
