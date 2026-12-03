// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.LocalFileSystem

/**
 * Opens a file at a line (Phase 9f): the designer page's links to a problem's XAML or to the line of the user's code
 * that threw. Only existing files are opened; line and column are 1-based.
 */
object SourceNavigation {
    /** The 0-based position the editor goes to, for a 1-based line and column (missing or invalid: the start). */
    fun position(line: Int?, column: Int?): Pair<Int, Int> =
        Pair(((line ?: 1) - 1).coerceAtLeast(0), ((column ?: 1) - 1).coerceAtLeast(0))

    fun open(project: Project, path: String, line: Int?, column: Int?): Boolean {
        val file = LocalFileSystem.getInstance().refreshAndFindFileByPath(path.replace('\\', '/')) ?: return false
        if (file.isDirectory) return false
        val (l, c) = position(line, column)
        OpenFileDescriptor(project, file, l, c).navigate(true)
        return true
    }
}
