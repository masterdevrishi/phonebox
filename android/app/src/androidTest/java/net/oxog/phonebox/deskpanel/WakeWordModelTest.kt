package net.oxog.phonebox.deskpanel

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.vosk.Model
import org.vosk.Recognizer
import java.io.File

/**
 * The wake word on a real Android runtime: Vosk's native library and JNA load, the model packed into the app opens, and
 * the app's grammar and rule hear "Nandi Ji" (and not "Gandhi ji") in speech files fed as the microphone loop feeds them.
 * The speech files (wake-*.raw: 16 kHz mono 16-bit PCM, no header) are made by .github/workflows/wakeword.yml with espeak-ng before the build;
 * without them the hearing checks are skipped and only the loading is tested.
 */
@RunWith(AndroidJUnit4::class)
class WakeWordModelTest {
    private val app = InstrumentationRegistry.getInstrumentation().targetContext
    private val test = InstrumentationRegistry.getInstrumentation().context

    private fun copy(path: String, to: File) {
        val children = app.assets.list(path).orEmpty()
        if (children.isEmpty()) {
            to.parentFile?.mkdirs()
            app.assets.open(path).use { input -> to.outputStream().use { input.copyTo(it) } }
        } else for (child in children) copy("$path/$child", File(to, child))
    }

    private val model: Model by lazy {
        val dir = File(app.cacheDir, "wakeword-test")
        dir.deleteRecursively()
        copy(WakeWord.ASSET_DIR, dir)
        Model(dir.path)
    }

    /** True when the rule wakes on [name], fed in 0.1 s blocks like SpeechService does. */
    private fun wakes(name: String): Boolean {
        val bytes = test.assets.open(name).use { it.readBytes() }
        Recognizer(model, 16000f, WakeWordRule.GRAMMAR).use { rec ->
            rec.setWords(true)
            var heard = false
            var i = 0
            while (i < bytes.size) {
                val n = minOf(3200, bytes.size - i)
                if (rec.acceptWaveForm(bytes.copyOfRange(i, i + n), n)) heard = heard || WakeWordRule.heard(rec.result)
                i += n
            }
            val last = rec.finalResult
            heard = heard || WakeWordRule.heard(last)
            android.util.Log.i("WakeWordModelTest", "$name: heard=$heard $last")
            return heard
        }
    }

    private fun has(name: String) = test.assets.list("").orEmpty().contains(name)

    @Test fun modelIsInTheAppAndLoads() {
        assertTrue(app.assets.list(WakeWord.ASSET_DIR).orEmpty().isNotEmpty())
        Recognizer(model, 16000f, WakeWordRule.GRAMMAR).use { it.setWords(true) }
    }

    @Test fun hearsNandiJi() {
        assumeTrue(has("wake-pos.raw"))
        assertTrue(wakes("wake-pos.raw"))
    }

    @Test fun doesNotWakeOnGandhiJi() {
        assumeTrue(has("wake-neg.raw"))
        assertFalse(wakes("wake-neg.raw"))
    }
}
