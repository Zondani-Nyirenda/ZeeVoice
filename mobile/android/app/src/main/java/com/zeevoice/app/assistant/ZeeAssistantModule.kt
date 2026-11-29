package com.zeevoice.app.assistant

import android.Manifest
import android.app.AlarmManager
import android.app.PendingIntent
import android.app.SearchManager
import android.app.role.RoleManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.hardware.camera2.CameraManager
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.net.Uri
import android.os.BatteryManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.AlarmClock
import android.provider.CalendarContract
import android.provider.ContactsContract
import android.provider.MediaStore
import android.provider.Settings
import android.speech.RecognitionListener
import android.speech.RecognizerIntent
import android.speech.SpeechRecognizer
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricManager.Authenticators.BIOMETRIC_STRONG
import androidx.biometric.BiometricManager.Authenticators.DEVICE_CREDENTIAL
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import com.facebook.react.bridge.Arguments
import com.facebook.react.bridge.LifecycleEventListener
import com.facebook.react.bridge.Promise
import com.facebook.react.bridge.ReactApplicationContext
import com.facebook.react.bridge.ReactContextBaseJavaModule
import com.facebook.react.bridge.ReactMethod
import com.facebook.react.bridge.ReadableMap
import com.facebook.react.modules.core.DeviceEventManagerModule
import java.time.LocalDateTime
import java.time.ZoneId
import java.util.Locale

/**
 * Bridge between the React Native UI and Android: speech in/out, device actions returned by the backend's
 * tool registry, biometric confirmation, permission state and assistant/wake-word services.
 *
 * Nothing in here ever handles a mobile-money PIN. PIN entry happens on the provider's own prompt.
 */
class ZeeAssistantModule(private val ctx: ReactApplicationContext) : ReactContextBaseJavaModule(ctx), LifecycleEventListener {

    companion object {
        @Volatile private var current: ZeeAssistantModule? = null

        /** MainActivity got a new "start listening" intent while already running (singleTask). */
        fun onStartListeningIntent() { current?.emit("zee:wake", null) }
    }

    override fun getName() = "ZeeAssistant"

    @Volatile private var resumed = false

    override fun onHostResume() {
        resumed = true
        // While the app is on screen, a detected wake word starts listening directly instead of via a notification.
        WakeWordService.foregroundHandler = { if (resumed && ctx.hasActiveReactInstance()) { emit("zee:wake", null); true } else false }
    }
    override fun onHostPause() { resumed = false }
    override fun onHostDestroy() { resumed = false; WakeWordService.foregroundHandler = null }

    private val main = Handler(Looper.getMainLooper())
    private var recognizer: SpeechRecognizer? = null
    private var tts: TextToSpeech? = null
    private var ttsReady = false

    init {
        current = this
        ctx.addLifecycleEventListener(this)
        tts = TextToSpeech(ctx) { status ->
            ttsReady = status == TextToSpeech.SUCCESS
            if (ttsReady) {
                tts?.language = Locale.forLanguageTag("en-ZM").takeIf { tts?.isLanguageAvailable(it) ?: -1 >= 0 } ?: Locale.UK
                tts?.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                    override fun onStart(id: String?) = emit("zee:speaking", true)
                    override fun onDone(id: String?) = emit("zee:speaking", false)
                    @Deprecated("Deprecated in Java") override fun onError(id: String?) = emit("zee:speaking", false)
                })
            }
        }
    }

    // ---------- events ----------
    private fun emit(event: String, payload: Any?) {
        if (!ctx.hasActiveReactInstance()) return
        ctx.getJSModule(DeviceEventManagerModule.RCTDeviceEventEmitter::class.java).emit(event, payload)
    }

    @ReactMethod fun addListener(eventName: String) {}       // required by NativeEventEmitter
    @ReactMethod fun removeListeners(count: Double) {}

    // ---------- speech to text ----------
    @ReactMethod
    fun startListening(languageTag: String, promise: Promise) {
        if (!granted(Manifest.permission.RECORD_AUDIO)) return promise.reject("permission", "Microphone permission is required.")
        if (!SpeechRecognizer.isRecognitionAvailable(ctx)) return promise.reject("unavailable", "Speech recognition is not available on this device.")
        WakeWordService.pause() // one microphone user at a time
        main.post {
            tts?.stop() // barge-in: the user interrupting stops speech output (FR-03)
            recognizer?.destroy()
            recognizer = SpeechRecognizer.createSpeechRecognizer(ctx).apply {
                setRecognitionListener(object : RecognitionListener {
                    override fun onReadyForSpeech(p: Bundle?) = emit("zee:listening", true)
                    override fun onBeginningOfSpeech() {}
                    override fun onRmsChanged(rms: Float) = emit("zee:level", rms.toDouble())
                    override fun onBufferReceived(b: ByteArray?) {}
                    override fun onEndOfSpeech() = emit("zee:listening", false)
                    override fun onError(error: Int) {
                        emit("zee:listening", false)
                        emit("zee:error", errorText(error))
                        WakeWordService.resume()
                    }
                    override fun onResults(results: Bundle?) {
                        WakeWordService.resume()
                        val text = results?.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION)?.firstOrNull().orEmpty()
                        emit("zee:result", text)
                    }
                    override fun onPartialResults(partial: Bundle?) {
                        partial?.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION)?.firstOrNull()?.let { emit("zee:partial", it) }
                    }
                    override fun onEvent(type: Int, params: Bundle?) {}
                })
                startListening(Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).apply {
                    putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
                    putExtra(RecognizerIntent.EXTRA_LANGUAGE, languageTag)
                    putExtra(RecognizerIntent.EXTRA_PARTIAL_RESULTS, true)
                    putExtra(RecognizerIntent.EXTRA_MAX_RESULTS, 1)
                })
            }
            promise.resolve(null)
        }
    }

    @ReactMethod
    fun stopListening() {
        main.post { recognizer?.stopListening() }
        WakeWordService.resume()
    }

    private fun errorText(code: Int) = when (code) {
        SpeechRecognizer.ERROR_NO_MATCH, SpeechRecognizer.ERROR_SPEECH_TIMEOUT -> "no_match"
        SpeechRecognizer.ERROR_NETWORK, SpeechRecognizer.ERROR_NETWORK_TIMEOUT -> "network"
        SpeechRecognizer.ERROR_INSUFFICIENT_PERMISSIONS -> "permission"
        SpeechRecognizer.ERROR_RECOGNIZER_BUSY -> "busy"
        else -> "error_$code"
    }

    // ---------- text to speech ----------
    @ReactMethod
    fun speak(text: String, rate: Double, promise: Promise) {
        if (!ttsReady) return promise.reject("tts", "Text-to-speech is not ready.")
        tts?.setSpeechRate(rate.toFloat())
        tts?.speak(text, TextToSpeech.QUEUE_FLUSH, null, "zee-${System.currentTimeMillis()}")
        promise.resolve(null)
    }

    @ReactMethod
    fun stopSpeaking() { tts?.stop() }

    // ---------- device actions (from the backend tool registry) ----------
    @ReactMethod
    fun executeDeviceAction(type: String, params: ReadableMap, promise: Promise) {
        try {
            val p = params.toHashMap().mapValues { it.value?.toString().orEmpty() }
            val message = when (type) {
                "call" -> call(p.getValue("contact"))
                "sms_compose" -> smsCompose(p.getValue("contact"), p["text"].orEmpty())
                "open_app" -> openApp(p.getValue("appName"))
                "set_alarm" -> setAlarm(p.getValue("time"), p["label"])
                "create_reminder" -> createReminder(p.getValue("text"), p.getValue("dateTime"))
                "calendar_event" -> calendarEvent(p.getValue("title"), p.getValue("start"), p["end"], p["location"])
                "battery_status" -> battery()
                "open_camera" -> launch(Intent(if (p["mode"] == "video") MediaStore.INTENT_ACTION_VIDEO_CAMERA else MediaStore.INTENT_ACTION_STILL_IMAGE_CAMERA), "Camera opened.")
                "toggle_setting" -> toggleSetting(p.getValue("setting"), p["state"])
                "web_search" -> launch(Intent(Intent.ACTION_WEB_SEARCH).putExtra(SearchManager.QUERY, p.getValue("query")), "Search opened.")
                "read_notifications" -> ZeeNotificationListener.summary(ctx, p["app"])
                else -> throw IllegalArgumentException("Unsupported action: $type")
            }
            promise.resolve(Arguments.createMap().apply { putBoolean("success", true); putString("message", message) })
        } catch (e: Exception) {
            promise.resolve(Arguments.createMap().apply { putBoolean("success", false); putString("message", e.message ?: "That didn't work.") })
        }
    }

    private fun launch(intent: Intent, message: String): String {
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (intent.resolveActivity(ctx.packageManager) == null) throw IllegalStateException("No app on this phone can do that.")
        ctx.startActivity(intent)
        return message
    }

    private fun call(contact: String): String {
        val number = if (contact.any { it.isDigit() } && contact.count { it.isDigit() } >= 5) contact else lookupContactNumber(contact)
            ?: throw IllegalStateException("I couldn't find $contact in your contacts.")
        // ACTION_DIAL opens the dialler with the number filled in; the user presses call. ACTION_CALL would need
        // CALL_PHONE, which Google Play restricts, and would remove the user's final say.
        return launch(Intent(Intent.ACTION_DIAL, Uri.parse("tel:" + Uri.encode(number))), "Dialler opened for $contact.")
    }

    private fun smsCompose(contact: String, text: String): String {
        val number = if (contact.count { it.isDigit() } >= 5) contact else lookupContactNumber(contact)
            ?: throw IllegalStateException("I couldn't find $contact in your contacts.")
        return launch(Intent(Intent.ACTION_SENDTO, Uri.parse("smsto:" + Uri.encode(number))).putExtra("sms_body", text),
            "Message ready for you to review and send.")
    }

    private fun lookupContactNumber(name: String): String? {
        if (!granted(Manifest.permission.READ_CONTACTS)) throw IllegalStateException("I need contacts permission to find $name.")
        ctx.contentResolver.query(
            ContactsContract.CommonDataKinds.Phone.CONTENT_URI,
            arrayOf(ContactsContract.CommonDataKinds.Phone.NUMBER),
            "${ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME} LIKE ?", arrayOf("%$name%"), null
        )?.use { c -> if (c.moveToFirst()) return c.getString(0) }
        return null
    }

    private fun openApp(appName: String): String {
        val pm = ctx.packageManager
        val launcher = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
        val match = pm.queryIntentActivities(launcher, 0)
            .map { it to it.loadLabel(pm).toString() }
            .sortedBy { (_, label) -> if (label.equals(appName, true)) 0 else 1 }
            .firstOrNull { (_, label) -> label.equals(appName, true) || label.contains(appName, true) }
            ?: throw IllegalStateException("I couldn't find an app called $appName.")
        val info = match.first.activityInfo
        return launch(Intent(launcher).setComponent(ComponentName(info.packageName, info.name)), "Opened ${match.second}.")
    }

    private fun setAlarm(time: String, label: String?): String {
        val (h, m) = time.split(":").map { it.toInt() }
        return launch(Intent(AlarmClock.ACTION_SET_ALARM).apply {
            putExtra(AlarmClock.EXTRA_HOUR, h)
            putExtra(AlarmClock.EXTRA_MINUTES, m)
            label?.let { putExtra(AlarmClock.EXTRA_MESSAGE, it) }
            putExtra(AlarmClock.EXTRA_SKIP_UI, true)
        }, "Alarm set for %02d:%02d.".format(h, m))
    }

    private fun createReminder(text: String, dateTime: String): String {
        val at = LocalDateTime.parse(dateTime).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
        if (at <= System.currentTimeMillis()) throw IllegalArgumentException("That time has already passed.")
        val pi = PendingIntent.getBroadcast(ctx, (at % Int.MAX_VALUE).toInt(),
            Intent(ctx, ReminderReceiver::class.java).putExtra(ReminderReceiver.EXTRA_TEXT, text),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        // Inexact but Doze-friendly; exact alarms need SCHEDULE_EXACT_ALARM which Play restricts to alarm/calendar apps.
        (ctx.getSystemService(Context.ALARM_SERVICE) as AlarmManager).setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, at, pi)
        return "Reminder set."
    }

    private fun calendarEvent(title: String, start: String, end: String?, location: String?): String {
        val zone = ZoneId.systemDefault()
        val begin = LocalDateTime.parse(start).atZone(zone).toInstant().toEpochMilli()
        val finish = end?.let { LocalDateTime.parse(it).atZone(zone).toInstant().toEpochMilli() } ?: (begin + 60 * 60 * 1000)
        return launch(Intent(Intent.ACTION_INSERT, CalendarContract.Events.CONTENT_URI).apply {
            putExtra(CalendarContract.Events.TITLE, title)
            putExtra(CalendarContract.EXTRA_EVENT_BEGIN_TIME, begin)
            putExtra(CalendarContract.EXTRA_EVENT_END_TIME, finish)
            location?.let { putExtra(CalendarContract.Events.EVENT_LOCATION, it) }
        }, "Calendar opened with the event filled in. Tap save to keep it.")
    }

    private fun battery(): String {
        val bm = ctx.getSystemService(Context.BATTERY_SERVICE) as BatteryManager
        val level = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY)
        return "Battery is at $level percent" + if (bm.isCharging) " and charging." else "."
    }

    private fun toggleSetting(setting: String, state: String?): String = when (setting) {
        "flashlight" -> {
            val cm = ctx.getSystemService(Context.CAMERA_SERVICE) as CameraManager
            val id = cm.cameraIdList.first()
            cm.setTorchMode(id, state != "off")
            if (state == "off") "Flashlight off." else "Flashlight on."
        }
        // Apps can no longer toggle Wi-Fi/Bluetooth directly on modern Android; open the system panel instead.
        "wifi" -> launch(Intent(if (Build.VERSION.SDK_INT >= 29) Settings.Panel.ACTION_WIFI else Settings.ACTION_WIFI_SETTINGS), "Wi-Fi settings opened.")
        "bluetooth" -> launch(Intent(Settings.ACTION_BLUETOOTH_SETTINGS), "Bluetooth settings opened.")
        "do_not_disturb" -> launch(Intent(Settings.ACTION_ZEN_MODE_PRIORITY_SETTINGS), "Do Not Disturb settings opened.")
        "brightness" -> launch(Intent(Settings.ACTION_DISPLAY_SETTINGS), "Display settings opened.")
        else -> throw IllegalArgumentException("I can't change $setting.")
    }

    // ---------- biometric confirmation for payments ----------
    @ReactMethod
    fun authenticate(title: String, subtitle: String, promise: Promise) {
        val activity = ctx.currentActivity as? FragmentActivity ?: return promise.reject("no_activity", "Open the app to confirm.")
        val authenticators = BIOMETRIC_STRONG or DEVICE_CREDENTIAL
        if (BiometricManager.from(ctx).canAuthenticate(authenticators) != BiometricManager.BIOMETRIC_SUCCESS)
            return promise.reject("unavailable", "Set up a screen lock or fingerprint to confirm payments.")
        main.post {
            BiometricPrompt(activity, ContextCompat.getMainExecutor(ctx), object : BiometricPrompt.AuthenticationCallback() {
                override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                    promise.resolve(if (result.authenticationType == BiometricPrompt.AUTHENTICATION_RESULT_TYPE_BIOMETRIC) "biometric" else "device_credential")
                }
                override fun onAuthenticationError(code: Int, msg: CharSequence) = promise.reject("cancelled", msg.toString())
            }).authenticate(BiometricPrompt.PromptInfo.Builder()
                .setTitle(title).setSubtitle(subtitle).setAllowedAuthenticators(authenticators).build())
        }
    }

    // ---------- permissions / assistant role ----------
    @ReactMethod
    fun getDeviceStatus(promise: Promise) {
        val perms = Arguments.createMap()
        listOf(Manifest.permission.RECORD_AUDIO, Manifest.permission.READ_CONTACTS, Manifest.permission.POST_NOTIFICATIONS)
            .forEach { perms.putBoolean(it, granted(it)) }
        perms.putBoolean("notification_listener", ZeeNotificationListener.isEnabled(ctx))
        promise.resolve(Arguments.createMap().apply {
            putMap("permissions", perms)
            putBoolean("isDefaultAssistant", isDefaultAssistant())
            putBoolean("wakeWordRunning", WakeWordService.isRunning)
            putString("model", "${Build.MANUFACTURER} ${Build.MODEL}")
            putString("osVersion", "Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})")
        })
    }

    private fun isDefaultAssistant(): Boolean =
        if (Build.VERSION.SDK_INT >= 29) ctx.getSystemService(RoleManager::class.java).isRoleHeld(RoleManager.ROLE_ASSISTANT)
        else Settings.Secure.getString(ctx.contentResolver, "voice_interaction_service")?.startsWith(ctx.packageName) == true

    @ReactMethod
    fun openAssistantSettings() {
        launch(Intent(Settings.ACTION_VOICE_INPUT_SETTINGS), "")
    }

    @ReactMethod
    fun openNotificationAccessSettings() {
        launch(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS), "")
    }

    // ---------- wake word ----------
    @ReactMethod
    fun startWakeWord(promise: Promise) {
        if (!granted(Manifest.permission.RECORD_AUDIO)) return promise.reject("permission", "Microphone permission is required.")
        ContextCompat.startForegroundService(ctx, Intent(ctx, WakeWordService::class.java))
        promise.resolve(null)
    }

    /** Called by the app when a wake word arrived but it could not start a conversation (e.g. a payment is on screen). */
    @ReactMethod
    fun resumeWakeWord() { WakeWordService.resume() }

    /** The realtime voice session takes the microphone; resumeWakeWord() gives it back. */
    @ReactMethod
    fun pauseWakeWord() { WakeWordService.pause() }

    // ---------- realtime voice audio ----------
    /**
     * On: call-style audio for the WebRTC voice session. MODE_IN_COMMUNICATION turns on the phone's echo cancellation,
     * so Zee doesn't hear itself, and output goes to a headset if one is connected, otherwise the loudspeaker
     * (communication audio defaults to the earpiece). Off: back to normal.
     */
    @ReactMethod
    fun setVoiceCallAudio(on: Boolean) {
        val am = ctx.getSystemService(Context.AUDIO_SERVICE) as AudioManager
        if (on) {
            am.mode = AudioManager.MODE_IN_COMMUNICATION
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                val devices = am.availableCommunicationDevices
                val headset = devices.firstOrNull { it.type in HEADSETS }
                val speaker = devices.firstOrNull { it.type == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER }
                (headset ?: speaker)?.let { am.setCommunicationDevice(it) }
            } else {
                @Suppress("DEPRECATION")
                am.isSpeakerphoneOn = !am.isWiredHeadsetOn && !am.isBluetoothScoOn
            }
        } else {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                am.clearCommunicationDevice()
            } else {
                @Suppress("DEPRECATION")
                am.isSpeakerphoneOn = false
            }
            am.mode = AudioManager.MODE_NORMAL
        }
    }

    private val HEADSETS = setOf(
        AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_WIRED_HEADPHONES, AudioDeviceInfo.TYPE_USB_HEADSET,
        AudioDeviceInfo.TYPE_BLUETOOTH_SCO, AudioDeviceInfo.TYPE_BLE_HEADSET,
    )

    @ReactMethod
    fun stopWakeWord() {
        ctx.stopService(Intent(ctx, WakeWordService::class.java))
    }

    private fun granted(p: String) = ContextCompat.checkSelfPermission(ctx, p) == PackageManager.PERMISSION_GRANTED

    override fun invalidate() {
        if (current === this) current = null
        WakeWordService.foregroundHandler = null
        ctx.removeLifecycleEventListener(this)
        main.post { recognizer?.destroy(); recognizer = null }
        tts?.shutdown()
        super.invalidate()
    }
}
