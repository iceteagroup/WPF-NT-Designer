// The WPF NT project and item templates in Rider: the plugin bundles the template pack (templates/IceTeaGroup.WPF-NT.Templates.<version>.nupkg)
// and installs it with dotnet new when no pack or an older one is installed, so Rider's New Solution dialog and the
// terminal (dotnet new wpf-nt) list the templates. Tools > WPF NT Designer > Install WPF NT Templates installs it again.
// TemplatePack is the part without the IntelliJ platform (its tests run on plain JUnit).
package com.icetea.wpfnt.designer

import com.intellij.ide.plugins.PluginManagerCore
import com.intellij.notification.Notification
import com.intellij.notification.NotificationType
import com.intellij.openapi.actionSystem.AnAction
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.diagnostic.Logger
import com.intellij.openapi.extensions.PluginId
import com.intellij.openapi.project.Project
import com.intellij.openapi.startup.ProjectActivity
import java.io.File
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

object TemplatePack {
    const val ID = "IceTeaGroup.WPF-NT.Templates"

    /** The bundled pack in a folder: (version, file) of the newest, or null. */
    fun bundled(folder: File?): Pair<String, File>? {
        val prefix = "${ID.lowercase()}."
        return folder?.listFiles().orEmpty()
            .filter { it.name.lowercase().startsWith(prefix) && it.name.lowercase().endsWith(".nupkg") }
            .map { it.name.substring(prefix.length, it.name.length - ".nupkg".length) to it }
            .filter { it.first.firstOrNull()?.isDigit() == true }
            .maxWithOrNull { a, b -> compareVersions(a.first, b.first) }
    }

    /**
     * The version of the pack dotnet new has installed, from the output of `dotnet new uninstall` (no arguments), which
     * lists each installed package by its id with a Version line under it: the newest when it is listed more than once
     * (installed from nuget.org and from a file), null when it is not installed, "" when no version is listed.
     */
    fun installedVersion(output: String, id: String = ID): String? =
        installedVersions(output, id).maxWithOrNull { a, b -> compareVersions(a, b) }

    /** Every listed version of the pack (an entry without a Version line as ""). */
    fun installedVersions(output: String, id: String = ID): List<String> {
        val lines = output.lines()
        val found = mutableListOf<String>()
        for (i in lines.indices) {
            if (!lines[i].trim().equals(id, ignoreCase = true)) continue
            found += (i + 1 until minOf(lines.size, i + 4)).firstNotNullOfOrNull { j ->
                Regex("""^\s*Version:\s*(\S+)""").find(lines[j])?.groupValues?.get(1)
            } ?: ""
        }
        return found
    }

    /** Compares two NuGet versions (1.0.0-preview.8): negative when a is older, 0 when equal, positive when newer. */
    fun compareVersions(a: String, b: String): Int {
        fun split(v: String): Pair<List<Int>, String> {
            val core = v.substringBefore('+')
            return core.substringBefore('-').split('.').map { it.toIntOrNull() ?: 0 } to (if ('-' in core) core.substringAfter('-') else "")
        }
        val (x, xp) = split(a)
        val (y, yp) = split(b)
        for (i in 0 until maxOf(x.size, y.size, 3)) {
            val d = (x.getOrElse(i) { 0 }).compareTo(y.getOrElse(i) { 0 })
            if (d != 0) return d
        }
        if (xp == yp) return 0
        if (xp.isEmpty()) return 1
        if (yp.isEmpty()) return -1
        val p = xp.split('.')
        val q = yp.split('.')
        for (i in 0 until maxOf(p.size, q.size)) {
            if (i >= p.size) return -1
            if (i >= q.size) return 1
            val m = p[i].toIntOrNull()
            val n = q[i].toIntOrNull()
            val d = if (m != null && n != null) m.compareTo(n) else p[i].compareTo(q[i])
            if (d != 0) return d
        }
        return 0
    }

    /** Whether the bundled pack is to be installed: none is installed, or an older one. */
    fun needsInstall(installed: String?, bundled: String): Boolean =
        installed.isNullOrEmpty() || compareVersions(installed, bundled) < 0
}

/** Installs the bundled pack with dotnet new; once per IDE session on its own, again on request. */
object TemplateInstaller {
    private val LOG = Logger.getInstance("WpfNT.Designer")
    private val checked = AtomicBoolean(false)
    private val running = AtomicBoolean(false)

    private fun pluginFolder(): File? = PluginManagerCore.getPlugin(PluginId.getId("com.icetea.wpfnt.designer"))?.pluginPath?.toFile()

    private fun run(dotnet: String, vararg args: String): Pair<Int, String> {
        val process = ProcessBuilder(listOf(dotnet) + args).redirectErrorStream(true)
            .also { it.environment()["DOTNET_NOLOGO"] = "1"; it.environment().putIfAbsent("DOTNET_CLI_TELEMETRY_OPTOUT", "1") }
            .start()
        val output = process.inputStream.bufferedReader().readText()
        if (!process.waitFor(5, TimeUnit.MINUTES)) {
            process.destroyForcibly()
            return -1 to output
        }
        return process.exitValue() to output
    }

    /** Installs when the bundled pack is newer than the installed one (or force); quiet: tells only of an install. */
    fun ensure(project: Project?, force: Boolean, quiet: Boolean) {
        if (!force && !checked.compareAndSet(false, true)) return
        if (!running.compareAndSet(false, true)) return
        ApplicationManager.getApplication().executeOnPooledThread {
            try {
                val dotnet = DesignerSettings.dotnetPath()
                val bundled = TemplatePack.bundled(pluginFolder()?.let { File(it, "templates") })
                val (listed, list) = run(dotnet, "new", "uninstall")
                if (listed != 0) throw IllegalStateException(list.trim())
                val installed = TemplatePack.installedVersion(list)
                if (bundled == null) {
                    if (installed == null && !quiet) notify(project, "This build of the plugin has no ${TemplatePack.ID} package. Install the templates with: dotnet new install ${TemplatePack.ID}", NotificationType.WARNING)
                    return@executeOnPooledThread
                }
                if (!force && !TemplatePack.needsInstall(installed, bundled.first)) return@executeOnPooledThread
                // The installed pack goes first: one installed from nuget.org and one from a file would both stay, their
                // templates in conflict. Each uninstall removes one entry.
                var remaining = installed
                for (i in 0 until 3) {
                    if (remaining == null) break
                    LOG.info("WPF NT templates: dotnet new uninstall ${TemplatePack.ID}\n" + run(dotnet, "new", "uninstall", TemplatePack.ID).second)
                    remaining = TemplatePack.installedVersion(run(dotnet, "new", "uninstall").second)
                }
                val args = listOf("new", "install", bundled.second.path)
                val (code, output) = run(dotnet, *args.toTypedArray())
                LOG.info("WPF NT templates: dotnet ${args.joinToString(" ")}\n$output")
                if (code != 0) throw IllegalStateException(output.trim())
                notify(project, "WPF NT templates ${bundled.first} are installed: File > New Solution lists them.", NotificationType.INFORMATION)
            } catch (e: Exception) {
                LOG.info("WPF NT templates were not installed: ${e.message}")
                if (!quiet) notify(project, "The WPF NT templates could not be installed (a .NET SDK is needed): ${e.message?.take(300)}", NotificationType.WARNING)
            } finally {
                running.set(false)
            }
        }
    }

    private fun notify(project: Project?, text: String, type: NotificationType) =
        Notification("WPF NT Designer", "WPF NT Templates", text, type).notify(project)
}

/** Installs the bundled pack when a project opens (once per IDE session), quietly. */
class TemplateInstallActivity : ProjectActivity {
    override suspend fun execute(project: Project) = TemplateInstaller.ensure(project, force = false, quiet = true)
}

/** Tools > WPF NT Designer > Install WPF NT Templates. */
class InstallTemplatesAction : AnAction() {
    override fun actionPerformed(e: AnActionEvent) = TemplateInstaller.ensure(e.project, force = true, quiet = false)
}
