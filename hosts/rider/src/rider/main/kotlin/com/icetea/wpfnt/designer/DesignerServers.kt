// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.ide.plugins.PluginManagerCore
import com.intellij.ide.util.PropertiesComponent
import com.intellij.openapi.extensions.PluginId
import com.intellij.openapi.project.Project
import com.jetbrains.rd.ide.model.ServerInfo
import com.jetbrains.rd.ide.model.StartServerRequest
import com.jetbrains.rd.ide.model.wpfNtDesignerModel
import com.jetbrains.rd.util.lifetime.Lifetime
import com.jetbrains.rd.util.reactive.adviseOnce
import com.jetbrains.rider.projectView.solution
import java.io.File
import java.util.concurrent.CompletableFuture

/**
 * Where the designer server is: the setting (Settings | Tools | WPF NT Designer, Phase 16j), else
 * WPFNT_DESIGNER_SERVER, else the server in the plugin. The values are [DesignerSettingsState] in [PropertiesStore].
 */
object DesignerSettings {
    const val SERVER_PATH_KEY = DesignerSettingsState.SERVER_PATH_KEY
    const val DOTNET_PATH_KEY = DesignerSettingsState.DOTNET_PATH_KEY

    fun state(): DesignerSettingsState = DesignerSettingsState.load(PropertiesStore)

    fun serverPath(): String {
        val configured = state().serverPath
        val bundled = bundledServer().orEmpty()
        return listOf(configured, System.getenv("WPFNT_DESIGNER_SERVER").orEmpty(), bundled).firstOrNull { it.isNotEmpty() && File(it).exists() }
            ?: throw IllegalStateException("The designer server was not found. Set its path in Settings | Tools | WPF NT Designer, or WPFNT_DESIGNER_SERVER, to WpfNT.Designer.Server.dll.")
    }

    /** The server bundled in the plugin (`server/`), when the plugin was built with one. */
    fun bundledServer(): String? = PluginManagerCore.getPlugin(PluginId.getId("com.icetea.wpfnt.designer"))
        ?.pluginPath?.resolve("server/WpfNT.Designer.Server.dll")?.toString()?.takeIf { File(it).exists() }

    fun dotnetPath(): String = PropertiesComponent.getInstance().getValue(DOTNET_PATH_KEY, "dotnet")

    /** The MCP endpoint (Phase 14), off by default; the same setting name as in VS Code. */
    const val MCP_KEY = DesignerSettingsState.MCP_KEY

    var mcp: Boolean
        get() = state().mcp
        set(value) = DesignerSettingsState.saveMcp(PropertiesStore, value)

    /** The server on [port] exited (its connection closed without the IDE closing it): forgotten until it starts again. */
    fun serverExited(port: Int, token: String) {
        val current = DesignerServers.started[port]
        if (current != null && current.token != token) return // a newer server on the port
        DesignerServers.started.remove(port)
        DesignerSnapping.sync.forget(port)
    }
}

/** Asks the backend (rd model `startServer`) for the designer server of a file's project. Call on the EDT. */
object DesignerServers {
    /** The servers started for this IDE, by port (for "Copy MCP Configuration"). */
    val started: MutableMap<Int, ServerInfo> = java.util.concurrent.ConcurrentHashMap()

    fun forFile(project: Project, lifetime: Lifetime, file: String): CompletableFuture<ServerInfo> {
        val future = CompletableFuture<ServerInfo>()
        val request = try {
            val settings = DesignerSettings.state()
            val snapping = settings.snapping
            StartServerRequest(
                file, DesignerSettings.serverPath(), DesignerSettings.dotnetPath(), settings.mcp,
                snapping.snapToGrid, snapping.snapToSnapLines, snapping.showGrid, SnapOptions.validGridSize(snapping.gridSize),
            )
        } catch (e: IllegalStateException) {
            future.completeExceptionally(e)
            return future
        }
        val task = project.solution.wpfNtDesignerModel.startServer.start(lifetime, request)
        task.result.adviseOnce(lifetime) { result ->
            when (result) {
                is com.jetbrains.rd.framework.RdTaskResult.Success -> {
                    val port = result.value.port
                    // Another token on a known port is another server (the old one exited): its versions start over.
                    val previous = started.put(port, result.value)
                    if (previous != null && previous.token != result.value.token) DesignerSnapping.sync.forget(port)
                    // The server takes the snapping settings if its options differ (Phase 16j).
                    DesignerSnapping.sync.started(port)
                    // The server's warnings and errors go to Rider's log (Phase 16r).
                    ServerLog.follow(port, result.value.token)
                    future.complete(result.value)
                }
                is com.jetbrains.rd.framework.RdTaskResult.Fault -> future.completeExceptionally(IllegalStateException(result.error.reasonMessage))
                else -> future.completeExceptionally(IllegalStateException("Starting the designer server was cancelled."))
            }
        }
        return future
    }
}
