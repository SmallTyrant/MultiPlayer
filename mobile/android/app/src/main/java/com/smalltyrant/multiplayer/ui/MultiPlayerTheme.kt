package com.smalltyrant.multiplayer.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

val BgDeep = Color(0xFF0A0C12)
val SurfaceGlass = Color(0xFF131722)
val SurfaceElevated = Color(0xFF1B2130)
val AccentCyan = Color(0xFF4CC2FF)
val AccentViolet = Color(0xFF8B6CFF)
val LiveRed = Color(0xFFFF4D5E)
val SubtleBorder = Color(0x28FFFFFF)

private val MultiPlayerDarkColors = darkColorScheme(
    primary = AccentCyan,
    secondary = AccentViolet,
    background = BgDeep,
    surface = SurfaceGlass,
    surfaceVariant = SurfaceElevated,
    onPrimary = Color(0xFF07131D),
    onBackground = Color(0xFFF2F6FC),
    onSurface = Color(0xFFF2F6FC)
)

@Composable
fun MultiPlayerTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = MultiPlayerDarkColors,
        content = content
    )
}
