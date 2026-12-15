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
    val DECOYS = listOf("गांधी", "बिंदी", "हिंदी", "आंधी", "मंडी", "अंधी", "नदी", "बंदी", "ठंडी", "संधि", "हाँ")

    /**
     * Every word of the phrase must be heard at least this surely; lower wakes more easily, also by mistake. The speech
     * tests' least sure hearing was 0.63, a real voice in a room is less sure, and the decoys catch the look-alikes.
     */
    const val MIN_CONF = 0.4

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

    /**
     * When [heard] is false but the model picked "Nandi" or a look-alike: the words it picked, for the widget to show
     * (all of them are the grammar's own words, so no other speech can show up here). Null otherwise.
     */
    fun near(resultJson: String?): String? {
        val words = runCatching { JSONObject(resultJson ?: return null).optJSONArray("result") }.getOrNull() ?: return null
        val said = (0 until words.length()).mapNotNull { words.optJSONObject(it)?.optString("word") }.filter { it.isNotEmpty() && it != "[unk]" }
        val phraseWords = PHRASES.flatMap { it.split(' ') }.toSet() - "जी"
        if (said.none { it in DECOYS || it in phraseWords }) return null
        return said.joinToString(" ").take(60)
    }
}
