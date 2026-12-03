// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.notification.NotificationGroupManager
import com.intellij.notification.NotificationType
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.ToggleAction
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.ide.CopyPasteManager
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.jetbrains.rd.ide.model.ServerInfo
import java.awt.datatransfer.StringSelection

/**
 * Phase 14: the MCP endpoint of the designer server. Rider has no MCP registration API for plugins, so the user turns
 * the endpoint on here and pastes the copied configuration into their MCP client (Copilot, AI Assistant, Claude Code).
 */
object McpConfiguration {
    /**
     * The `mcpServers` snippet for a server: its loopback endpoint with the session token as a bearer header. Kept
     * identical to ServerLauncher.McpConfiguration (hosts/common), which the server tests check against a live server.
     */
    fun snippet(port: Int, token: String, name: String = "wpf-nt-designer"): String =
        "{\n" +
            "  \"mcpServers\": {\n" +
            "    \"$name\": {\n" +
            "      \"type\": \"http\",\n" +
            "      \"url\": \"http://127.0.0.1:$port/mcp\",\n" +
            "      \"headers\": { \"Authorization\": \"Bearer $token\" }\n" +
            "    }\n" +
            "  }\n" +
            "}\n"

    /** The server to describe: the active designer's, else any started with MCP on. */
    fun serverFor(project: Project?): ServerInfo? {
        val active = project?.let { FileEditorManager.getInstance(it).selectedEditor as? DesignerFileEditor }?.server
        return active?.takeIf { it.mcp } ?: DesignerServers.started.values.firstOrNull { it.mcp }
    }
}

/** Tools | WPF NT Designer: Enable MCP Endpoint. Reaches servers started after the change (reopen the designer). */
class ToggleMcpAction : ToggleAction() {
    override fun getActionUpdateThread() = ActionUpdateThread.BGT

    override fun isSelected(e: AnActionEvent) = DesignerSettings.mcp

    override fun setSelected(e: AnActionEvent, state: Boolean) {
        DesignerSettings.mcp = state
        notify(
            e.project,
            if (state) "The MCP endpoint is on for designer servers started from now on. Reopen the solution's designers, then copy the MCP configuration."
            else "The MCP endpoint is off for designer servers started from now on.",
            NotificationType.INFORMATION,
        )
    }
}

/** Tools | WPF NT Designer: Copy WPF NT Designer MCP Configuration. */
class CopyMcpConfigurationAction : DumbAwareAction() {
    override fun getActionUpdateThread() = ActionUpdateThread.BGT

    override fun actionPerformed(e: AnActionEvent) {
        val server = McpConfiguration.serverFor(e.project)
        if (server == null) {
            notify(
                e.project,
                if (DesignerSettings.mcp) "No designer server with the MCP endpoint is running. Open a XAML file in the designer first."
                else "The MCP endpoint is off. Turn on Tools | WPF NT Designer | Enable MCP Endpoint, then open a XAML file in the designer.",
                NotificationType.WARNING,
            )
            return
        }
        CopyPasteManager.getInstance().setContents(StringSelection(McpConfiguration.snippet(server.port, server.token)))
        notify(e.project, "Copied the MCP configuration (http://127.0.0.1:${server.port}/mcp). The token changes when the server restarts.", NotificationType.INFORMATION)
    }
}

private fun notify(project: Project?, text: String, type: NotificationType) =
    NotificationGroupManager.getInstance().getNotificationGroup("WPF NT Designer").createNotification(text, type).notify(project)
