// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import java.io.File

/**
 * Which `.xaml` files get the designer tab (RS-W06): not MAUI XAML (the MAUI NT Designer's, by its own rule), nor those
 * of a .NET MAUI or WinUI project, nor those of a stock WPF project (UseWPF without WPF NT), whose XAML the WPF NT
 * designer cannot show. A file outside any project keeps the tab (the server opens it standalone).
 */
object XamlGate {
    private val projectExtensions = setOf("csproj", "vbproj", "fsproj")
    private fun flag(text: String, name: String): Boolean = Regex("<$name>\\s*true\\s*</$name>", RegexOption.IGNORE_CASE).containsMatchIn(text)
    private val wpfNtSdk = Regex("""Sdk="(IceTeaGroup\.)?WPF-NT[/"]""", RegexOption.IGNORE_CASE)
    private const val MAUI_NAMESPACE = "http://schemas.microsoft.com/dotnet/2021/maui"
    private const val MAUI_GLOBAL_NAMESPACE = "http://schemas.microsoft.com/dotnet/maui/global"
    private val comments = Regex("<!--.*?-->", RegexOption.DOT_MATCHES_ALL)
    private val rootTag = Regex("<(?![?!])([\\w.:-]+)((?:[^>\"']|\"[^\"]*\"|'[^']*')*)>?")
    private val xmlns = Regex("xmlns(?::([\\w.-]+))?\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')")

    /**
     * Whether a XAML text is MAUI XAML: its root element is in MAUI's namespace or MAUI's global one (the default one, or
     * its prefix's), or it has no prefix and no default namespace (MAUI's implicit xmlns). The MAUI NT Designer's rule,
     * so the two designers never both claim a file.
     */
    fun isMauiXaml(text: String): Boolean {
        val root = rootTag.find(comments.replace(text, "")) ?: return false
        val name = root.groupValues[1]
        val prefix = if (':' in name) name.substringBefore(':') else ""
        for (declared in xmlns.findAll(root.groupValues[2])) {
            if (declared.groupValues[1] == prefix) {
                val uri = declared.groups[2]?.value ?: declared.groups[3]?.value
                return uri == MAUI_NAMESPACE || uri == MAUI_GLOBAL_NAMESPACE
            }
        }
        // No declaration of the root's namespace: MAUI's implicit xmlns (the global namespace) for an unprefixed root.
        return prefix.isEmpty()
    }

    /** Whether a project file's text is one whose XAML the designer can show. */
    fun designable(projectText: String): Boolean {
        if (flag(projectText, "UseMaui") || flag(projectText, "UseWinUI")) return false
        // A stock WPF project: UseWPF, and nothing of WPF NT (its package, targets or properties, or its project SDK:
        // IceTeaGroup.WPF-NT, or WPF-NT, the id before it).
        if (flag(projectText, "UseWPF") && !projectText.contains("WpfNt", ignoreCase = true) && !wpfNtSdk.containsMatchIn(projectText)) return false
        return true
    }

    /** The nearest project file at or above a file's folder, or null. */
    fun projectOf(path: String): File? {
        var dir = File(path).absoluteFile.parentFile
        while (dir != null) {
            dir.listFiles { f -> f.isFile && f.extension.lowercase() in projectExtensions }?.minByOrNull { it.name }?.let { return it }
            dir = dir.parentFile
        }
        return null
    }

    // Project file to (its last change, the answer): accept() runs often, the project file seldom changes.
    private val answers = java.util.concurrent.ConcurrentHashMap<String, Pair<Long, Boolean>>()

    /** Whether the designer tab is offered for a XAML file. */
    fun claims(path: String): Boolean {
        val head = runCatching {
            File(path).inputStream().use { input -> String(input.readNBytes(8192), Charsets.UTF_8) }
        }.getOrNull()
        if (head != null && isMauiXaml(head)) return false
        val project = projectOf(path) ?: return true
        val stamp = project.lastModified()
        answers[project.path]?.let { (at, answer) -> if (at == stamp) return answer }
        val answer = runCatching { designable(project.readText()) }.getOrDefault(true)
        answers[project.path] = Pair(stamp, answer)
        return answer
    }
}
