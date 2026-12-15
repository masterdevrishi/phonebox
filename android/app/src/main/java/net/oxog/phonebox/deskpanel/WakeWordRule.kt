package net.oxog.phonebox.deskpanel

import org.json.JSONArray
import org.json.JSONObject

/** What counts as hearing the wake word (WakeWord.kt); plain Kotlin, so the unit tests and tools/test-wakeword.py check it. */
object WakeWordRule {
    /**
     * How the Hindi model writes "Nandi Ji"; kept in step with tools/test-wakeword.py. One spelling only: with a second
     * (नंदी) the two split the confidence and every hearing reads 0.5.
     */
    val PHRASES = listOf("नन्दी जी")

    /**
     * Words that sound like "Nandi" and never wake: with only the phrase to choose from, the model heard "Gandhi ji" as
     * "Nandi ji". With these it picks the nearer word (tools/test-wakeword.py: no false wake in 42 look-alike and
     * everyday sentences, also ones whose words are not listed here, such as "Pandit ji" or "Shinde ji").
     */
    val DECOYS = listOf("गांधी", "बिंदी", "हिंदी", "आंधी", "मंडी", "अंधी", "नदी", "नंद", "नंदन", "बंदी", "ठंडी", "संधि", "हाँ")

    /** Every word of the phrase must be heard at least this surely; lower wakes more easily, also by mistake. */
    const val MIN_CONF = 0.5

    /** The recognizer knows only the phrase, the decoys and "anything else", so it never transcribes other speech. */
    val GRAMMAR: String = JSONArray(PHRASES + DECOYS + "[unk]").toString()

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
