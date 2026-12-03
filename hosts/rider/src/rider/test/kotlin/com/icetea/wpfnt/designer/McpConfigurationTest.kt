// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Test

class McpConfigurationTest {
    // The same text RiderLauncherTests expects from ServerLauncher.McpConfiguration (hosts/common), which Visual
    // Studio copies; the server tests connect an MCP client configured from it.
    @Test
    fun snippetMatchesTheSharedLauncher() {
        val expected = """
            {
              "mcpServers": {
                "wpf-nt-designer": {
                  "type": "http",
                  "url": "http://127.0.0.1:5123/mcp",
                  "headers": { "Authorization": "Bearer abc_-1" }
                }
              }
            }

        """.trimIndent()
        assertEquals(expected, McpConfiguration.snippet(5123, "abc_-1"))
    }
}
