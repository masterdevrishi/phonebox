package net.oxog.phonebox.deskpanel

import org.json.JSONArray
import org.json.JSONObject

/** What counts as hearing the wake word (WakeWord.kt); plain Kotlin, so the unit tests and tools/test-wakeword.py check it. */
object WakeWordRule {
    /** How the model writes "Nandi Ji" (Hindi model); kept in step with tools/test-wakeword.py. */
    val PHRASES = listOf("नंदी जी", "नन्दी जी")

    /** Every word of the phrase must be heard at least this surely; lower wakes more easily, also by mistake. */
    const val MIN_CONF = 0.6

    /** The recognizer knows only the phrases and "anything else", so it never transcribes other speech. */
    val GRAMMAR: String = JSONArray(PHRASES + "[unk]").toString()

    /** The rule (the same as test-wakeword.py): the phrase's words in a row, each with at least [MIN_CONF]. */
    fun heard(resultJson: String?): Boolean {
        val words = runCatching { JSONObject(resultJson ?: return false).optJSONArray("result") }.getOrNull() ?: return false
        val said = (0 until words.length()).mapNotNull { words.optJSONObject(it) }
        for (phrase in PHRASES) {
            val want = phrase.split(' ')
            for (i in 0..said.size - want.size) {
                if (want.indices.all { k ->
                        said[i + k].optString("word") == want[k] && said[i + k].optDouble("conf", 0.0) >= MIN_CONF
                    }) return true
            }
        }
        return false
    }
}
