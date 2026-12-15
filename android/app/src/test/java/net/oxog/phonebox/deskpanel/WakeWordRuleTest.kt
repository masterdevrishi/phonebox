package net.oxog.phonebox.deskpanel

import org.json.JSONArray
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class WakeWordRuleTest {
    private fun result(vararg words: Pair<String, Double>) =
        """{"result": [${words.joinToString(",") { (w, c) -> """{"word": "$w", "conf": $c, "start": 0.1, "end": 0.4}""" }}], "text": ""}"""

    @Test fun hearsThePhrase() {
        assertTrue(WakeWordRule.heard(result("नन्दी" to 1.0, "जी" to 0.93)))
        assertTrue(WakeWordRule.heard(result("नंदी" to 0.8, "जी" to 0.7)))
    }

    @Test fun hearsThePhraseAmongOtherSounds() {
        assertTrue(WakeWordRule.heard(result("[unk]" to 0.5, "नन्दी" to 0.9, "जी" to 0.9, "[unk]" to 0.4)))
    }

    @Test fun unsureWordsDoNotWake() {
        assertFalse(WakeWordRule.heard(result("नन्दी" to 0.9, "जी" to 0.4)))
        assertFalse(WakeWordRule.heard(result("नन्दी" to 0.59, "जी" to 1.0)))
    }

    @Test fun halfThePhraseOrTheWrongOrderDoesNotWake() {
        assertFalse(WakeWordRule.heard(result("जी" to 1.0)))
        assertFalse(WakeWordRule.heard(result("नन्दी" to 1.0)))
        assertFalse(WakeWordRule.heard(result("जी" to 1.0, "नन्दी" to 1.0)))
        assertFalse(WakeWordRule.heard(result("नन्दी" to 1.0, "[unk]" to 1.0, "जी" to 1.0)))
    }

    @Test fun emptyOrBrokenResultsDoNotWake() {
        assertFalse(WakeWordRule.heard(null))
        assertFalse(WakeWordRule.heard(""))
        assertFalse(WakeWordRule.heard("{\"text\": \"नन्दी जी\"}")) // no word timings: never guess from the text
        assertFalse(WakeWordRule.heard("not json"))
        assertFalse(WakeWordRule.heard("{\"result\": []}"))
    }

    @Test fun grammarHasOnlyThePhrasesAndUnknown() {
        val g = JSONArray(WakeWordRule.GRAMMAR)
        assertEquals(WakeWordRule.PHRASES + "[unk]", (0 until g.length()).map { g.getString(it) })
    }
}
