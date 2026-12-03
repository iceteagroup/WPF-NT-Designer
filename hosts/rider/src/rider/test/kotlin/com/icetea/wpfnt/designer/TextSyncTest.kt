// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Test

class TextSyncTest {
    @Test
    fun editsOfAnotherFileAreNotTheDocuments() {
        assertEquals(true, TextSync.isSameFile(null, "C:/p/View.xaml"))
        assertEquals(true, TextSync.isSameFile("C:\\p\\View.xaml", "C:/p/View.xaml"))
        // Case counts only where the file system ignores it (Windows, macOS).
        assertEquals(TextSync.pathsIgnoreCase, TextSync.isSameFile("C:\\p\\view.xaml", "C:/p/View.xaml"))
        assertEquals(false, TextSync.isSameFile("C:\\p\\View.xaml.cs", "C:/p/View.xaml"))
        assertEquals(false, TextSync.isSameFile("C:/p/App.xaml", "C:/p/View.xaml"))
    }

    @Test
    fun appliesEditsInOrder() {
        val text = "<Button Content=\"OK\"/>"
        val edits = listOf(TextEdit(17, 2, "Apply"), TextEdit(0, 0, "  "))
        assertEquals("  <Button Content=\"Apply\"/>", TextSync.apply(text, edits))
    }

    @Test
    fun diffIsTheSmallestSingleReplacement() {
        assertEquals(TextEdit(17, 2, "Apply"), TextSync.diff("<Button Content=\"OK\"/>", "<Button Content=\"Apply\"/>"))
        assertEquals(TextEdit(2, 0, "c"), TextSync.diff("abd", "abcd"))
        assertEquals(TextEdit(4, 0, ""), TextSync.diff("same", "same"))
    }

    @Test
    fun diffAppliedGivesTheTarget() {
        val pairs = listOf("" to "x", "x" to "", "aaa" to "aa", "<a b=\"1\"/>" to "<a b=\"10\" c=\"2\"/>", "line1\nline2" to "line1\nline2\nline3")
        for ((before, after) in pairs) {
            assertEquals(after, TextSync.apply(before, listOf(TextSync.diff(before, after))))
        }
    }

    @Test
    fun hashIsTheSha256OfTheUtf8TextInLowerCaseHex() {
        // The server's host/editFile base hash (Phase 16g): the same for the .NET hosts and the server.
        assertEquals("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", TextSync.hash("abc"))
        assertEquals("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", TextSync.hash(""))
    }

    @Test
    fun aRebasedAnswerIsAppliedOnlyToTheTextSent() {
        // Phase 16h: still the text sent: apply; already the rebased text: agree; moved on again: send.
        assertEquals(RebasedAction.APPLY, TextSync.rebasedAction("typed", "typed", "typed+designer"))
        assertEquals(RebasedAction.AGREE, TextSync.rebasedAction("typed+designer", "typed", "typed+designer"))
        assertEquals(RebasedAction.SEND, TextSync.rebasedAction("typed more", "typed", "typed+designer"))
    }
}
