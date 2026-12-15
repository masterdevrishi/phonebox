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
        assertTrue(WakeWordRule.heard(result("नन्दी" to 0.63, "जी" to 0.77))) // the least sure hearing in the speech tests
    }

    @Test fun hearsThePhraseAmongOtherSounds() {
        assertTrue(WakeWordRule.heard(result("[unk]" to 0.5, "नन्दी" to 0.9, "जी" to 0.9, "[unk]" to 0.4)))
    }

    @Test fun unsureWordsDoNotWake() {
        assertFalse(WakeWordRule.heard(result("नन्दी" to 0.9, "जी" to 0.3)))
        assertFalse(WakeWordRule.heard(result("नन्दी" to 0.39, "जी" to 1.0)))
        assertTrue(WakeWordRule.heard(result("नन्दी" to 0.45, "जी" to 0.6)))
    }

    @Test fun halfThePhraseOrTheWrongOrderDoesNotWake() {
        assertFalse(WakeWordRule.heard(result("जी" to 1.0)))
        assertFalse(WakeWordRule.heard(result("नन्दी" to 1.0)))
        assertFalse(WakeWordRule.heard(result("जी" to 1.0, "नन्दी" to 1.0)))
        assertFalse(WakeWordRule.heard(result("नन्दी" to 1.0, "[unk]" to 1.0, "जी" to 1.0)))
    }

    @Test fun lookAlikeWordsDoNotWake() {
        assertFalse(WakeWordRule.heard(result("गांधी" to 0.97, "जी" to 0.84)))
        assertFalse(WakeWordRule.heard(result("हाँ" to 0.9, "जी" to 0.95)))
        assertFalse(WakeWordRule.heard(result("नंदी" to 1.0, "जी" to 1.0))) // the other spelling is not in the grammar
    }

    @Test fun nearMissesShowOnlyGrammarWords() {
        assertEquals("गांधी जी", WakeWordRule.near(result("गांधी" to 0.97, "जी" to 0.84)))
        assertEquals("नन्दी", WakeWordRule.near(result("[unk]" to 0.9, "नन्दी" to 0.8)))
        assertEquals(null, WakeWordRule.near(result("जी" to 1.0))) // "ji" alone is every other sentence
        assertEquals(null, WakeWordRule.near(result("[unk]" to 1.0)))
        assertEquals(null, WakeWordRule.near("not json"))
    }

    @Test fun emptyOrBrokenResultsDoNotWake() {
        assertFalse(WakeWordRule.heard(null))
        assertFalse(WakeWordRule.heard(""))
        assertFalse(WakeWordRule.heard("{\"text\": \"नन्दी जी\"}")) // no word timings: never guess from the text
        assertFalse(WakeWordRule.heard("not json"))
        assertFalse(WakeWordRule.heard("{\"result\": []}"))
    }

    @Test fun grammarHasThePhraseDecoysAndUnknown() {
        val g = JSONArray(WakeWordRule.GRAMMAR)
        assertEquals(WakeWordRule.PHRASES + WakeWordRule.DECOYS + "[unk]", (0 until g.length()).map { g.getString(it) })
        // a decoy that shared a word with the phrase could stand in for half of it
        val phraseWords = WakeWordRule.PHRASES.flatMap { it.split(' ') }.toSet()
        assertTrue(WakeWordRule.DECOYS.none { it in phraseWords })
    }
}
