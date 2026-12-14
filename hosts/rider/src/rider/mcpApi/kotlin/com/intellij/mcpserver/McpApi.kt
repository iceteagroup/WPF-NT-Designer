// The part of the IntelliJ MCP server plugin's API (com.intellij.mcpServer, bundled with the IDEs since 2025.2) that the
// MCP bridge implements, declared here with the plugin's own binary signatures: compiled against, never packaged, so
// the plugin builds without a dependency on the MCP server plugin. In the IDE the bridge (loaded only with the MCP
// server plugin, see wpfnt-mcp.xml) uses the IDE's own classes. Only what is the same in 2025.2 and 2026.3 is declared:
// the two interfaces the bridge implements, and the two classes they return, which the bridge creates by reflection
// (McpServerApi), since their constructors differ between versions.
@file:Suppress("unused")

package com.intellij.mcpserver

import kotlinx.serialization.json.JsonObject

interface McpToolsProvider {
    fun getTools(): List<McpTool>
}

interface McpTool {
    val descriptor: McpToolDescriptor

    suspend fun call(args: JsonObject): McpToolCallResult
}

class McpToolDescriptor private constructor()

class McpToolCallResult private constructor()
