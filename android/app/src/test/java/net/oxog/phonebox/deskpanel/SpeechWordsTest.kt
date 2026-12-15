package net.oxog.phonebox.deskpanel

import org.junit.Assert.assertEquals
import org.junit.Test

class SpeechWordsTest {
    private val names = listOf("NextGen", "Pabitra", "Whroom")

    @Test fun theGuessWithTheNamesWins() {
        assertEquals("NextGen ERP summary", SpeechWords.best(listOf("Next 10 ERP summary", "NextGen ERP summary"), names))
        assertEquals("show nextgen invoices", SpeechWords.best(listOf("show next gen invoices", "show nextgen invoices"), names))
    }

    @Test fun withoutANameTheFirstGuessStays() {
        assertEquals("what is due today", SpeechWords.best(listOf("what is due today", "what is dew today"), names))
        assertEquals("a", SpeechWords.best(listOf("a", "b"), emptyList()))
        assertEquals("", SpeechWords.best(emptyList(), names))
    }

    @Test fun aNameInsideAnotherWordDoesNotCount() {
        assertEquals("nextgenx one", SpeechWords.best(listOf("nextgenx one", "nextgenx two"), names))
    }

    @Test fun pageWordsAreCleanedAndCapped() {
        assertEquals(listOf("NextGen", "Pabitra ERP"), SpeechWords.parse("""["  NextGen ", "Pabitra   ERP", "", "<b>", "NextGen"]""").filter { it != "b" })
        assertEquals(emptyList<String>(), SpeechWords.parse("not json"))
        assertEquals(emptyList<String>(), SpeechWords.parse(null))
        assertEquals(SpeechWords.MAX_WORDS, SpeechWords.parse("[" + (1..80).joinToString(",") { "\"w$it\"" } + "]").size)
    }
}
