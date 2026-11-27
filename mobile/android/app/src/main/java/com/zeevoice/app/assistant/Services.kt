package com.zeevoice.app.assistant

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.Bundle
import android.os.IBinder
import android.provider.Settings
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.service.voice.VoiceInteractionService
import android.service.voice.VoiceInteractionSession
import android.service.voice.VoiceInteractionSessionService
import android.speech.RecognitionService
import android.speech.SpeechRecognizer
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.facebook.react.ReactPackage
import com.facebook.react.bridge.NativeModule
import com.facebook.react.bridge.ReactApplicationContext
import com.facebook.react.uimanager.ViewManager
import com.zeevoice.app.MainActivity
import com.zeevoice.app.R
import java.util.concurrent.ConcurrentLinkedDeque

class ZeeAssistantPackage : ReactPackage {
    override fun createNativeModules(ctx: ReactApplicationContext): List<NativeModule> = listOf(ZeeAssistantModule(ctx))
    override fun createViewManagers(ctx: ReactApplicationContext): List<ViewManager<in Nothing, in Nothing>> = emptyList()
}

internal object Channels {
    const val LISTENING = "zee_listening"
    const val REMINDERS = "zee_reminders"
    const val WAKE = "zee_wake"

    fun ensure(ctx: Context) {
        val nm = ctx.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(LISTENING, "Assistant listening", NotificationManager.IMPORTANCE_LOW)
            .apply { description = "Shown whenever Zee is listening for the wake word." })
        nm.createNotificationChannel(NotificationChannel(REMINDERS, "Reminders", NotificationManager.IMPORTANCE_HIGH))
        nm.createNotificationChannel(NotificationChannel(WAKE, "Wake word", NotificationManager.IMPORTANCE_HIGH))
    }

    fun openAppIntent(ctx: Context, wake: Boolean): PendingIntent = PendingIntent.getActivity(
        ctx, if (wake) 1 else 0,
        Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            .putExtra(MainActivity.EXTRA_START_LISTENING, wake),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
}

/**
 * On-device wake-word engine. Implementations must process audio locally and never upload it (SRS FR-02).
 * Candidates: Picovoice Porcupine (custom "Hey Zee" keyword, needs an AccessKey) or openWakeWord (open source, TFLite).
 */
interface WakeWordEngine {
    fun start(onDetected: () -> Unit)
    fun stop()
}

/** Placeholder until an engine is chosen: keeps the service/notification flow testable without listening to anything. */
class NoopWakeWordEngine : WakeWordEngine {
    override fun start(onDetected: () -> Unit) {}
    override fun stop() {}
}

/**
 * Foreground service (type "microphone") that hosts the wake-word engine. Android requires the persistent
 * notification, which doubles as the visible listening indicator and the alternative activation button.
 */
class WakeWordService : Service() {
    companion object {
        @Volatile var isRunning = false
        private const val ACTION_STOP = "com.zeevoice.app.STOP_LISTENING"
        private const val ID = 1001
    }

    private val engine: WakeWordEngine = NoopWakeWordEngine()

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) { stopSelf(); return START_NOT_STICKY }
        Channels.ensure(this)
        val stop = PendingIntent.getService(this, 2, Intent(this, WakeWordService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        val notification = NotificationCompat.Builder(this, Channels.LISTENING)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle("Zee is listening for \"Hey Zee\"")
            .setContentText("Audio is processed on this phone. Tap to talk.")
            .setContentIntent(Channels.openAppIntent(this, wake = true))
            .addAction(0, "Stop listening", stop)
            .setOngoing(true)
            .build()
        ServiceCompat.startForeground(this, ID, notification,
            if (Build.VERSION.SDK_INT >= 30) ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE else 0)
        isRunning = true
        engine.start(::onWakeWord)
        return START_STICKY // the system restarts the service after it is killed, where allowed
    }

    private fun onWakeWord() {
        // Android blocks activity starts from the background, so a full-screen/heads-up notification hands off to the UI.
        // When Zee is the default assistant, the system assistant session (below) is the smoother path.
        val n: Notification = NotificationCompat.Builder(this, Channels.WAKE)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle("Hey! I'm listening")
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_CALL)
            .setFullScreenIntent(Channels.openAppIntent(this, wake = true), true)
            .setAutoCancel(true)
            .build()
        getSystemService(NotificationManager::class.java).notify(1002, n)
    }

    override fun onDestroy() {
        engine.stop()
        isRunning = false
        super.onDestroy()
    }
}

/** Fires reminders scheduled by the CreateReminder tool. */
class ReminderReceiver : BroadcastReceiver() {
    companion object { const val EXTRA_TEXT = "text" }

    override fun onReceive(ctx: Context, intent: Intent) {
        Channels.ensure(ctx)
        val text = intent.getStringExtra(EXTRA_TEXT) ?: "Reminder"
        ctx.getSystemService(NotificationManager::class.java).notify(text.hashCode(),
            NotificationCompat.Builder(ctx, Channels.REMINDERS)
                .setSmallIcon(R.mipmap.ic_launcher).setContentTitle("Reminder").setContentText(text)
                .setContentIntent(Channels.openAppIntent(ctx, wake = false)).setAutoCancel(true).build())
    }
}

/**
 * Reads notifications only after the user grants Notification Access in system settings. Keeps the last 20 in memory
 * (never persisted or uploaded) and skips anything that looks like an OTP or mobile-money PIN prompt.
 */
class ZeeNotificationListener : NotificationListenerService() {
    companion object {
        private val recent = ConcurrentLinkedDeque<Triple<String, String, String>>()
        private val sensitive = Regex("(?i)\\b(otp|pin|password|verification code|one[- ]time)\\b")

        fun isEnabled(ctx: Context): Boolean =
            Settings.Secure.getString(ctx.contentResolver, "enabled_notification_listeners")
                ?.contains(ComponentName(ctx, ZeeNotificationListener::class.java).flattenToString()) == true

        fun summary(ctx: Context, app: String?): String {
            if (!isEnabled(ctx)) throw IllegalStateException("Allow notification access in Permission settings first.")
            val items = recent.filter { app == null || it.first.contains(app, ignoreCase = true) }.take(5)
            if (items.isEmpty()) return "You have no new notifications."
            return items.joinToString(" ") { (a, title, text) -> "$a: $title. $text." }
        }
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        if (sbn.packageName == packageName || sbn.isOngoing) return
        val extras = sbn.notification.extras
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString().orEmpty()
        if (sensitive.containsMatchIn("$title $text")) return
        val label = runCatching { packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString() }
            .getOrDefault(sbn.packageName)
        recent.addFirst(Triple(label, title, text))
        while (recent.size > 20) recent.pollLast()
    }
}

// ---------- System assistant integration (selectable under Settings > Default apps > Digital assistant) ----------

class ZeeVoiceInteractionService : VoiceInteractionService()

class ZeeVoiceInteractionSessionService : VoiceInteractionSessionService() {
    override fun onNewSession(args: Bundle?): VoiceInteractionSession = ZeeSession(this)
}

/** Long-press home / assistant gesture: open Zee straight into listening mode, also over the lock screen where allowed. */
class ZeeSession(ctx: Context) : VoiceInteractionSession(ctx) {
    override fun onShow(args: Bundle?, showFlags: Int) {
        super.onShow(args, showFlags)
        startAssistantActivity(Intent(context, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            .putExtra(MainActivity.EXTRA_START_LISTENING, true))
        hide()
    }
}

/** Required by the voice-interaction manifest entry. Zee uses the platform recogniser via SpeechRecognizer instead. */
class ZeeRecognitionService : RecognitionService() {
    override fun onStartListening(intent: Intent?, callback: Callback?) { callback?.error(SpeechRecognizer.ERROR_CLIENT) }
    override fun onCancel(callback: Callback?) {}
    override fun onStopListening(callback: Callback?) {}
}
