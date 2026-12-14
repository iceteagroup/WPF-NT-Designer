package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.net.URL
import java.net.URLClassLoader

/**
 * The bridge's objects made with the IDE's real MCP server classes, of each form (McpServerApi). The plugin is built
 * against 2024.3, which has no MCP server plugin: the test runs when MCPSERVER_JARS_2025 and MCPSERVER_JARS_2026 name
 * the plugin's jars of such an IDE (path-separated; 2025.2: plugins/mcpserver/lib/mcpserver.jar; 2026.3:
 * plugins/mcpserver-plugin/lib/intellij.mcpserver.jar and intellij.libraries.mcp.kotlin.sdk.jar), and is skipped
 * otherwise.
 */
class McpServerApiTest {
    @Test
    fun theDescriptorsAndResultsOf2025() = check("MCPSERVER_JARS_2025")

    @Test
    fun theDescriptorsAndResultsOf2026() = check("MCPSERVER_JARS_2026")

    private fun check(variable: String) {
        val jars = System.getenv(variable)
        assumeTrue("$variable is not set", !jars.isNullOrBlank())
        val loader = McpServerFirst(jars.split(File.pathSeparator).map { File(it).toURI().toURL() }.toTypedArray(), javaClass.classLoader)
        val api = McpServerApi(loader, "wpfnt", "WPF NT Designer")
        val tools = McpBridge.parseTools(javaClass.getResource("/mcp/tools.json")!!.readText())
        assertTrue(tools.size > 10)
        for (tool in tools) {
            val descriptor = api.descriptor(tool)
            assertEquals("com.intellij.mcpserver.McpToolDescriptor", descriptor.javaClass.name)
            assertEquals(loader, descriptor.javaClass.classLoader)
            assertEquals(tool.name, descriptor.javaClass.getMethod("getName").invoke(descriptor))
            assertEquals(tool.description, descriptor.javaClass.getMethod("getDescription").invoke(descriptor))
            val schema = descriptor.javaClass.getMethod("getInputSchema").invoke(descriptor)
            val listed = (schema.javaClass.methods.single { it.name == "getParameters" || it.name == "getPropertiesSchema" }.invoke(schema) as Map<*, *>).keys
            assertEquals(tool.name, tool.inputSchema.getAsJsonObject("properties")?.keySet() ?: emptySet<String>(), listed)
        }
        val result = api.result(listOf("one", "two"), true)
        assertEquals(true, result.javaClass.getMethod("isError").invoke(result))
        assertEquals(2, (result.javaClass.getMethod("getContent").invoke(result) as Array<*>).size)
    }
}

/** Loads the MCP server plugin's classes from its jars, even where the IDE's test classpath has another version of them. */
private class McpServerFirst(urls: Array<URL>, parent: ClassLoader) : URLClassLoader(urls, parent) {
    override fun loadClass(name: String, resolve: Boolean): Class<*> {
        if (!name.startsWith("com.intellij.mcpserver.")) return super.loadClass(name, resolve)
        synchronized(getClassLoadingLock(name)) {
            return findLoadedClass(name) ?: findClass(name)
        }
    }
}
