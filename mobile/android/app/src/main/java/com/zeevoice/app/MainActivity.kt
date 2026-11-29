package com.zeevoice.app

import android.content.Intent
import android.os.Build
import android.os.Bundle
import com.facebook.react.ReactActivity
import com.facebook.react.ReactActivityDelegate
import com.facebook.react.defaults.DefaultNewArchitectureEntryPoint.fabricEnabled
import com.facebook.react.defaults.DefaultReactActivityDelegate

class MainActivity : ReactActivity() {

  companion object {
    /** Set by the wake-word notification and the system assistant session to open straight into listening. */
    const val EXTRA_START_LISTENING = "zee_start_listening"
  }

  override fun getMainComponentName(): String = "ZeeVoiceMobile"

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    applyLockScreenFlags(intent)
  }

  override fun onNewIntent(intent: Intent) {
    super.onNewIntent(intent)
    setIntent(intent)
    applyLockScreenFlags(intent)
    if (intent.getBooleanExtra(EXTRA_START_LISTENING, false)) com.zeevoice.app.assistant.ZeeAssistantModule.onStartListeningIntent()
  }

  /** Show over the lock screen only when launched by the assistant/wake word. Payments still require unlocking (biometric prompt). */
  private fun applyLockScreenFlags(intent: Intent?) {
    if (intent?.getBooleanExtra(EXTRA_START_LISTENING, false) == true && Build.VERSION.SDK_INT >= 27) {
      setShowWhenLocked(true)
      setTurnScreenOn(true)
    }
  }

  override fun createReactActivityDelegate(): ReactActivityDelegate =
      object : DefaultReactActivityDelegate(this, mainComponentName, fabricEnabled) {
        override fun getLaunchOptions(): Bundle =
            Bundle().apply { putBoolean("startListening", intent?.getBooleanExtra(EXTRA_START_LISTENING, false) == true) }
      }
}
