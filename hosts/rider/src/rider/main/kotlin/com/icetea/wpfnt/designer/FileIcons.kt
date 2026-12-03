// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.ide.FileIconProvider
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.IconLoader
import com.intellij.openapi.vfs.VirtualFile
import javax.swing.Icon

/** The WPF NT icons (tools/icons/gen-icons.mjs), each with a `_dark` variant the platform picks on a dark theme. */
object WpfNTIcons {
    @JvmField val Xaml: Icon = IconLoader.getIcon("/icons/fileXaml.svg", WpfNTIcons::class.java)
    @JvmField val XamlCs: Icon = IconLoader.getIcon("/icons/fileXamlCs.svg", WpfNTIcons::class.java)
}

/**
 * The WPF NT mark on the IDE's file views and editor tabs for XAML views: a .xaml with its .xaml.cs or .xaml.vb
 * beside it (a window, page or user control; App.xaml and VB's Application.xaml are the application, not a view), and
 * that code-behind. Asked for often and on the UI
 * thread, so it looks only at the names beside the file.
 */
class WpfNTFileIcons : FileIconProvider {
    override fun getIcon(file: VirtualFile, flags: Int, project: Project?): Icon? {
        if (file.isDirectory || !file.isInLocalFileSystem) return null
        return when (XamlViews.kind(file.name) { file.parent?.findChild(it) != null }) {
            XamlViews.Kind.View -> WpfNTIcons.Xaml
            XamlViews.Kind.CodeBehind -> WpfNTIcons.XamlCs
            null -> null
        }
    }
}

/** Which XAML view file a name is, from the names beside it (testable without the IDE). */
object XamlViews {
    enum class Kind { View, CodeBehind }

    private val applications = setOf("app.xaml", "app.xaml.cs", "app.xaml.vb", "application.xaml", "application.xaml.vb")

    fun kind(name: String, exists: (String) -> Boolean): Kind? {
        val lower = name.lowercase()
        return when {
            lower in applications -> null
            lower.endsWith(".xaml") -> if (exists("$name.cs") || exists("$name.vb")) Kind.View else null
            lower.endsWith(".xaml.cs") || lower.endsWith(".xaml.vb") -> if (exists(name.dropLast(3))) Kind.CodeBehind else null
            else -> null
        }
    }
}
