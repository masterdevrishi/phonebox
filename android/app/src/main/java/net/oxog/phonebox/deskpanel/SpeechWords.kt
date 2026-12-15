package net.oxog.phonebox.deskpanel

import org.json.JSONArray
import org.json.JSONException

/**
 * Names the voice widget expects to hear, such as "NextGen" or "Pabitra": the recognizer is asked to favour them
 * (Android 13+), and of its guesses the one that holds the most of them wins, so "NextGen ERP" beats "Next 10 ERP".
 */
object SpeechWords {
    const val MAX_WORDS = 50
    private const val MAX_CHARS = 40

    /** A JSON array of strings from the page, cleaned: letters, digits, spaces, dots and dashes only. */
    fun parse(json: String?): List<String> {
        if (json.isNullOrBlank()) return emptyList()
        val array = try { JSONArray(json) } catch (_: JSONException) { return emptyList() }
        val out = LinkedHashSet<String>()
        for (i in 0 until array.length()) {
            val raw = array.optString(i, "")
            val word = raw.filter { it.isLetterOrDigit() || it == ' ' || it == '.' || it == '-' }
                .trim().replace(Regex("\\s+"), " ").take(MAX_CHARS)
            if (word.isNotEmpty()) out.add(word)
            if (out.size >= MAX_WORDS) break
        }
        return out.toList()
    }

    /** Of the recognizer's guesses (best first), the first one that holds the most [words]; "" when there are none. */
    fun best(guesses: List<String>, words: List<String>): String {
        if (guesses.isEmpty()) return ""
        if (words.isEmpty()) return guesses[0]
        var best = guesses[0]
        var bestScore = score(best, words)
        for (guess in guesses.drop(1)) {
            val s = score(guess, words)
            if (s > bestScore) { best = guess; bestScore = s }
        }
        return best
    }

    private fun score(text: String, words: List<String>): Int = words.count { word ->
        Regex("(?<![\\p{L}\\p{N}])" + Regex.escape(word) + "(?![\\p{L}\\p{N}])", RegexOption.IGNORE_CASE).containsMatchIn(text)
    }
}
