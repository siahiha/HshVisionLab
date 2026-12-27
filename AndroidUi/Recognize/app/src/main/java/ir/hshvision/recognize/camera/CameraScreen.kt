package ir.hshvision.recognize.camera

import androidx.activity.compose.BackHandler
import androidx.annotation.StringRes
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import ir.hshvision.recognize.R

/** The existing categories all use the same camera component; no detector is attached yet. */
@Composable
fun CameraScreen(@StringRes title: Int, onBack: () -> Unit) {
    var lens by rememberSaveable(title) { mutableStateOf(CameraLens.Back) }
    BackHandler(onBack = onBack)

    Column(Modifier.fillMaxSize().background(Color(0xFFF6F8F4)).statusBarsPadding().navigationBarsPadding()) {
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(stringResource(title), Modifier.weight(1f), color = Color(0xFF163B38), fontSize = 22.sp, fontWeight = FontWeight.Bold)
            TextButton(onClick = onBack) { Text(stringResource(R.string.camera_back)) }
        }
        Box(Modifier.weight(1f).fillMaxWidth()) {
            CameraPreview(modifier = Modifier.fillMaxSize(), lens = lens)
        }
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text(stringResource(if (lens == CameraLens.Back) R.string.camera_rear else R.string.camera_front),
                color = Color(0xFF163B38), fontSize = 14.sp)
            TextButton(onClick = { lens = if (lens == CameraLens.Back) CameraLens.Front else CameraLens.Back }) {
                Text(stringResource(R.string.camera_switch))
            }
        }
    }
}
