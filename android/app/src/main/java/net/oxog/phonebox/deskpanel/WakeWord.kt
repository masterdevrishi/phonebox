package net.oxog.phonebox.deskpanel

import android.Manifest
import android.app.Activity
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import org.json.JSONObject
import org.vosk.Model
import org.vosk.Recognizer
import org.vosk.android.RecognitionListener
import org.vosk.android.SpeechService
import java.io.File
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger

/**
 * The voice widget's wake word ("Nandi Ji"): listens on the phone itself, with the small offline Vosk model that is
 * inside the app (assets/[ASSET_DIR], put there by the fetchWakeModel task in build.gradle.kts), for nothing but the wake phrase. No sound and
 * no text leaves the phone and nothing is stored; when the phrase is heard the widget starts its usual one-shot
 * recognizer for the question, as a tap on its microphone does.
 *
 * Only while the panel is on screen: MainActivity stops it in onPause (screen off, another app in front), so it never
 * listens in the background, and Android's microphone dot shows while it listens. One listener at a time; the
 * question's recognizer stops it first (Dictation needs the microphone). Events go to the panel's main frame as
 * window.onAndroidWake(kind, error, id): "loading" (the first start copies the model), "ready", "near" (with the words it
 * heard instead, all from the grammar), "heard", "stopped", or "error" with "permission", "mic" or "model:<reason>".
 * Vosk is used from the main thread except the model load, which takes a second or two and runs on [loader].
 */
class WakeWord(private val activity: Activity, private val js: (String) -> Unit) {
    private val main = Handler(Looper.getMainLooper())
    private val loader = Executors.newSingleThreadExecutor()
    private val ids = AtomicInteger()
    @Volatile private var model: Model? = null
    @Volatile private var closed = false
    private var service: SpeechService? = null
    private var recognizer: Recognizer? = null
    private var session = 0

    /** The model is in this build of the app (a build without it simply has no wake word). */
    val available: Boolean by lazy {
        Build.VERSION.SDK_INT >= 21 && runCatching { activity.assets.list(ASSET_DIR)?.isNotEmpty() == true }.getOrDefault(false)
    }

    /** Starts listening for the phrase and returns the session's id (0: not possible in this app). */
    fun start(): Int {
        if (!available || closed) return 0
        val id = ids.incrementAndGet()
        main.post {
            if (closed) return@post
            if (!granted()) { send("error", "permission", id); return@post }
            stopNow()
            session = id
            val ready = model
            if (ready != null) begin(id, ready)
            else {
                send("loading", "", id) // the first time the model is copied out of the app: a few seconds
                loader.execute {
                    var failure = ""
                    val loaded = try { load() } catch (e: Throwable) { failure = e.javaClass.simpleName; null }
                    main.post {
                        if (loaded == null) { if (session == id) { session = 0; send("error", "model:$failure", id) } }
                        else if (session == id && !closed) begin(id, loaded)
                    }
                }
            }
        }
        return id
    }

    /** Stops listening, if [id] is the session running (0 = whatever runs: the panel paused, or a question starts). */
    fun stop(id: Int) = main.post {
        if (session != 0 && (id == 0 || id == session)) { val was = session; stopNow(); send("stopped", "", was) }
    }

    /** From MainActivity.onDestroy. */
    fun destroy() {
        closed = true
        main.post { stopNow() }
        loader.execute { model?.close(); model = null }
        loader.shutdown()
    }

    private fun granted() = Build.VERSION.SDK_INT < 23 ||
        activity.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    private fun begin(id: Int, m: Model) {
        val rec: Recognizer
        val svc: SpeechService
        try {
            rec = Recognizer(m, SAMPLE_RATE, WakeWordRule.GRAMMAR)
            rec.setWords(true)
            svc = SpeechService(rec, SAMPLE_RATE) // opens the microphone (AudioRecord, voice recognition source)
        } catch (e: Throwable) {
            session = 0
            // no native library for this phone, or a model the library rejects: trying again will not help
            if (e is LinkageError) send("error", "model:${e.javaClass.simpleName}", id) else send("error", "mic", id)
            return
        }
        recognizer = rec
        service = svc
        val listener = object : RecognitionListener {
            override fun onPartialResult(hypothesis: String?) {}
            override fun onResult(hypothesis: String?) = check(hypothesis)
            override fun onFinalResult(hypothesis: String?) = check(hypothesis)
            override fun onError(exception: Exception?) {
                if (session == id) { stopNow(); send("error", "mic", id) }
            }
            override fun onTimeout() {}
            private fun check(hypothesis: String?) {
                if (session != id) return
                if (WakeWordRule.heard(hypothesis)) { stopNow(); send("heard", "", id); return }
                // what came near: only the grammar's own words (the phrase's and the look-alikes), never other speech
                WakeWordRule.near(hypothesis)?.let { send("near", it, id) }
            }
        }
        if (!svc.startListening(listener)) { stopNow(); send("error", "mic", id); return }
        send("ready", "", id)
    }

    private fun stopNow() {
        service?.let { runCatching { it.stop() }; runCatching { it.shutdown() } } // shutdown releases the microphone
        service = null
        recognizer?.let { runCatching { it.close() } }
        recognizer = null
        session = 0
    }

    /** Copies the model out of the APK once per app version (Vosk reads files), then loads it. */
    private fun load(): Model {
        model?.let { return it }
        val dir = File(activity.noBackupFilesDir, "wakeword")
        val marker = File(dir, ".copied-${BuildConfig.VERSION_CODE}")
        if (!marker.exists()) {
            dir.deleteRecursively()
            copyAssets(ASSET_DIR, File(dir, "model"))
            marker.createNewFile()
        }
        return Model(File(dir, "model").path).also { model = it }
    }

    private fun copyAssets(path: String, to: File) {
        val children = activity.assets.list(path).orEmpty()
        if (children.isEmpty()) {
            to.parentFile?.mkdirs()
            activity.assets.open(path).use { input -> to.outputStream().use { input.copyTo(it) } }
        } else {
            to.mkdirs()
            for (child in children) copyAssets("$path/$child", File(to, child))
        }
    }

    private fun send(kind: String, error: String, id: Int) {
        js("window.onAndroidWake && window.onAndroidWake(${JSONObject.quote(kind)}, ${JSONObject.quote(error)}, $id)")
    }

    companion object {
        const val ASSET_DIR = "wakeword-model"
        private const val SAMPLE_RATE = 16000f
    }
}
