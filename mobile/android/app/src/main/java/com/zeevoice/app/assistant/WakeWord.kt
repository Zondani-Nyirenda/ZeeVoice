package com.zeevoice.app.assistant

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.util.Log
import org.json.JSONObject
import org.vosk.Model
import org.vosk.Recognizer
import org.vosk.android.RecognitionListener
import org.vosk.android.SpeechService
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.util.zip.ZipInputStream
import kotlin.concurrent.thread

/**
 * Downloads and unpacks the offline speech model used for the wake word (once, about 40 MB; stored in app files,
 * deleted with the app). Vosk is open source (Apache 2.0): no account, no API key, and audio stays on the phone.
 */
object WakeModelManager {
    private const val TAG = "ZeeWakeModel"
    private const val NAME = "vosk-model-small-en-us-0.15"
    private const val URL_ZIP = "https://alphacephei.com/vosk/models/$NAME.zip"

    @Volatile private var model: Model? = null
    @Volatile private var downloading = false

    fun modelDir(ctx: Context) = File(ctx.filesDir, NAME)
    fun isInstalled(ctx: Context) = File(modelDir(ctx), "am/final.mdl").exists()

    /** Calls back on the main thread with the loaded model, reporting progress 0..100 while downloading. */
    fun load(ctx: Context, onProgress: (Int) -> Unit, onReady: (Model) -> Unit, onError: (String) -> Unit) {
        model?.let { return onReady(it) }
        val main = Handler(Looper.getMainLooper())
        if (downloading) {
            main.post { onError("The wake-word model is still downloading.") }
            return
        }
        downloading = true
        thread(name = "zee-wake-model") {
            try {
                if (!isInstalled(ctx)) download(ctx) { p -> main.post { onProgress(p) } }
                val m = Model(modelDir(ctx).absolutePath)
                model = m
                main.post { onReady(m) }
            } catch (e: Exception) {
                Log.w(TAG, "Wake-word model unavailable", e)
                main.post { onError("Couldn't download the wake-word model. Check your internet connection and try again.") }
            } finally {
                downloading = false
            }
        }
    }

    private fun download(ctx: Context, onProgress: (Int) -> Unit) {
        val tmp = File(ctx.cacheDir, "$NAME.zip")
        val conn = (URL(URL_ZIP).openConnection() as HttpURLConnection).apply { connectTimeout = 20_000; readTimeout = 60_000 }
        try {
            if (conn.responseCode != 200) throw IOException("HTTP ${conn.responseCode}")
            val total = conn.contentLengthLong
            conn.inputStream.use { input ->
                tmp.outputStream().use { out ->
                    val buf = ByteArray(64 * 1024)
                    var done = 0L
                    var last = -1
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        out.write(buf, 0, n)
                        done += n
                        if (total > 0) {
                            val p = (done * 100 / total).toInt()
                            if (p != last) { last = p; onProgress(p) }
                        }
                    }
                }
            }
        } finally {
            conn.disconnect()
        }

        // Unpack into a staging folder, then rename, so a half-unpacked model is never used.
        val staging = File(ctx.filesDir, "$NAME.partial").apply { deleteRecursively(); mkdirs() }
        ZipInputStream(tmp.inputStream().buffered()).use { zip ->
            while (true) {
                val entry = zip.nextEntry ?: break
                val out = File(staging, entry.name.removePrefix("$NAME/")).canonicalFile
                if (!out.path.startsWith(staging.canonicalPath)) throw IOException("Bad zip entry ${entry.name}") // zip-slip guard
                if (entry.isDirectory) out.mkdirs() else { out.parentFile?.mkdirs(); out.outputStream().use { zip.copyTo(it) } }
            }
        }
        tmp.delete()
        val target = modelDir(ctx)
        target.deleteRecursively()
        if (!staging.renameTo(target)) throw IOException("Could not install the model.")
    }
}

/**
 * Wake-word engine built on Vosk with a tiny grammar, so the recogniser only ever chooses between the wake phrase
 * and "unknown". It reacts to partial results, which keeps the response time short.
 * Accuracy is good in a quiet room; for noisy places a dedicated keyword model (Picovoice Porcupine with a trained
 * "Hey Zee" keyword, or a custom openWakeWord model) is the upgrade path, behind the same [WakeWordEngine] interface.
 */
class VoskWakeWordEngine(private val ctx: Context, private val onStatus: (String) -> Unit) : WakeWordEngine {
    companion object {
        private const val TAG = "ZeeWakeWord"
        private const val SAMPLE_RATE = 16000f
        /** Spellings the small English model can produce for "Hey Zee". "[unk]" absorbs everything else. */
        private val PHRASES = listOf("hey zee", "hey z", "hey see", "hazy")
        private val GRAMMAR = (PHRASES + "[unk]").joinToString(",", "[", "]") { "\"$it\"" }
    }

    private var service: SpeechService? = null
    private var recognizer: Recognizer? = null
    @Volatile private var wanted = false

    override fun start(onDetected: () -> Unit) {
        wanted = true
        WakeModelManager.load(ctx,
            onProgress = { onStatus("Downloading the wake-word model ($it%)…") },
            onReady = { model -> if (wanted) listen(model, onDetected) },
            onError = { onStatus(it) })
    }

    private fun listen(model: Model, onDetected: () -> Unit) {
        stopService()
        try {
            val rec = Recognizer(model, SAMPLE_RATE, GRAMMAR)
            recognizer = rec
            service = SpeechService(rec, SAMPLE_RATE).also { svc ->
                svc.startListening(object : RecognitionListener {
                    override fun onPartialResult(hypothesis: String?) = check(hypothesis, "partial", onDetected)
                    override fun onResult(hypothesis: String?) = check(hypothesis, "text", onDetected)
                    override fun onFinalResult(hypothesis: String?) {}
                    override fun onError(e: Exception?) {
                        Log.w(TAG, "Wake-word listening failed", e)
                        onStatus("Wake word paused: the microphone is busy.")
                    }
                    override fun onTimeout() {}
                })
            }
            onStatus("Say \"Hey Zee\". Audio is processed on this phone.")
        } catch (e: Exception) {
            Log.w(TAG, "Could not start the wake-word recogniser", e)
            onStatus("Wake word unavailable on this phone.")
        }
    }

    private fun check(hypothesis: String?, field: String, onDetected: () -> Unit) {
        val heard = runCatching { JSONObject(hypothesis ?: "{}").optString(field) }.getOrDefault("")
        if (heard.isBlank() || PHRASES.none { heard.contains(it) }) return
        // Release the microphone before the assistant starts its own speech recogniser.
        stopService()
        onDetected()
    }

    private fun stopService() {
        service?.stop()
        service?.shutdown()
        service = null
        recognizer?.close()
        recognizer = null
    }

    override fun stop() {
        wanted = false
        stopService()
    }
}
