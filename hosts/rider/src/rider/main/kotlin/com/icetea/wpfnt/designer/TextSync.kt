// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

/** One offset edit of the designer protocol (`document/sourceChanged`). */
data class TextEdit(val start: Int, val length: Int, val newText: String)

/** What a host does with a rebased `document/update` answer (Phase 16h). */
enum class RebasedAction { AGREE, APPLY, SEND }

/** Text operations of the buffer sync, free of IDE types so they are unit-tested alone. */
object TextSync {
    /**
     * Whether a `document/sourceChanged` path names the document's file (no path: the document's own). Edits of
     * another file (a new handler's code-behind, App.xaml of a new resource) are on disk already and never belong in it.
     */
    fun isSameFile(path: String?, file: String): Boolean {
        if (path.isNullOrEmpty()) return true
        fun norm(f: String) = f.replace('\\', '/').trimEnd('/')
        return norm(path).equals(norm(file), ignoreCase = pathsIgnoreCase)
    }

    /** Whether file paths ignore case: on Windows and macOS, not on Linux, as the server compares them. */
    val pathsIgnoreCase: Boolean = !System.getProperty("os.name").orEmpty().lowercase().contains("linux")

    /** The SHA-256 of a text's UTF-8 bytes, lower-case hex: `host/editFile`'s base hash (Phase 16g). */
    fun hash(text: String): String =
        java.security.MessageDigest.getInstance("SHA-256").digest(text.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }

    /** Applies offset edits in order, each on the result of the previous one. */
    fun apply(text: String, edits: List<TextEdit>): String =
        edits.fold(text) { acc, e -> acc.substring(0, e.start) + e.newText + acc.substring(e.start + e.length) }

    /** The smallest single replacement that turns [before] into [after] (common prefix and suffix kept). */
    fun diff(before: String, after: String): TextEdit {
        val max = minOf(before.length, after.length)
        var start = 0
        while (start < max && before[start] == after[start]) start++
        var end = 0
        while (end < max - start && before[before.length - 1 - end] == after[after.length - 1 - end]) end++
        return TextEdit(start, before.length - start - end, after.substring(start, after.length - end))
    }

    /**
     * What to do with a rebased `document/update` answer (Phase 16h): agree when the document already is the
     * rebased text, apply the difference when it still is the text sent, else send it again against the text sent.
     */
    fun rebasedAction(buffer: String, sent: String, rebased: String): RebasedAction = when (buffer) {
        rebased -> RebasedAction.AGREE
        sent -> RebasedAction.APPLY
        else -> RebasedAction.SEND
    }
}
