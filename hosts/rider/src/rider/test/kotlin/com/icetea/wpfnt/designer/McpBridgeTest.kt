package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import com.sun.net.httpserver.HttpServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.io.File
import java.net.InetSocketAddress
import java.nio.file.Files
import java.util.Base64

/** The Rider MCP bridge's forwarding, against a stand-in designer server (no IDE, no MCP server plugin). */
class McpBridgeTest {
    private lateinit var root: File
    private var server: HttpServer? = null
    private val requests = mutableListOf<String>()
    private val headers = mutableListOf<String?>()

    @Before
    fun setUp() {
        root = Files.createTempDirectory("nt-designer").toFile()
    }

    @After
    fun tearDown() {
        server?.stop(0)
        root.deleteRecursively()
    }

    private fun bridge(running: Set<Long> = setOf(1L, 2L), bundled: String? = null) =
        McpBridge("wpf", "WPF NT", "Open a XAML file.", root, { bundled }, { it in running }, File(root, "images"))

    private fun discovery(pid: Long, port: Int, folder: String?, activeAt: String?, endpoint: String = "http://127.0.0.1:$port/mcp") {
        File(root, "wpf").mkdirs()
        val o = JsonObject().apply {
            addProperty("designer", "wpf")
            addProperty("pid", pid)
            addProperty("endpoint", endpoint)
            addProperty("token", "token-$pid")
            addProperty("folder", folder)
            addProperty("startedAt", "2026-12-14T10:00:00+00:00")
            if (activeAt != null) addProperty("activeAt", activeAt)
        }
        File(root, "wpf/$pid.json").writeText(o.toString())
    }

    /** A stand-in designer answering every POST with [contentType] and [body]. */
    private fun serve(contentType: String, body: String): Int {
        val s = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        s.createContext("/mcp") { exchange ->
            requests += exchange.requestBody.readBytes().decodeToString()
            headers += exchange.requestHeaders.getFirst("Authorization")
            val bytes = body.toByteArray()
            exchange.responseHeaders.add("Content-Type", contentType)
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        s.start()
        server = s
        return s.address.port
    }

    @Test
    fun theServerOfTheProjectIsPicked_ElseTheOneWorkedInLast() {
        discovery(1, 1001, "/work/a", "2026-12-14T11:00:00+00:00")
        discovery(2, 1002, "/work/b", "2026-12-14T12:00:00+00:00")
        discovery(3, 1003, "/work/c", "2026-12-14T13:00:00+00:00") // not running
        val b = bridge()
        val servers = b.servers()
        assertEquals(setOf(1L, 2L), servers.map { it.pid }.toSet())
        assertEquals(1L, b.pick(servers, "/work/a")?.pid)
        assertEquals(1L, b.pick(servers, "/work/a/src/App")?.pid)
        assertEquals(2L, b.pick(servers, "/elsewhere")?.pid)
        assertEquals(2L, b.pick(servers, null)?.pid)
        // A solution folder holds its projects' folders.
        assertEquals(1L, b.pick(servers.filter { it.pid == 1L } + servers.filter { it.pid == 2L }.map { it.copy(folder = "/other") }, "/work")?.pid)
    }

    @Test
    fun aServerOffTheLoopbackIsNeverUsed() {
        discovery(1, 1001, "/work/a", null, endpoint = "http://example.com:1001/mcp")
        assertTrue(bridge().servers().isEmpty())
    }

    @Test
    fun withNoServerTheCallSaysHowToStartOne() {
        val result = bridge().call("wpf_get_context", JsonObject(), "/work/a")
        assertTrue(result.isError)
        assertTrue(result.texts.single(), result.texts.single().contains("No WPF NT designer with its MCP tools is running"))
    }

    @Test
    fun aCallIsForwardedWithTheToken_AndTheStreamsAnswerIsRead() {
        val answer = """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"{\"designer\":\"wpf\"}"}]}}"""
        val port = serve("text/event-stream", "event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{}}\n\nevent: message\ndata: $answer\n\n")
        discovery(1, port, "/work/a", null)
        val result = bridge().call("wpf_get_context", JsonObject().apply { addProperty("document", 2) }, "/work/a")
        assertFalse(result.isError)
        assertEquals(listOf("{\"designer\":\"wpf\"}"), result.texts)
        assertEquals("Bearer token-1", headers.single())
        assertTrue(requests.single(), requests.single().contains("\"method\":\"tools/call\""))
        assertTrue(requests.single(), requests.single().contains("\"name\":\"wpf_get_context\""))
        assertTrue(requests.single(), requests.single().contains("\"document\":2"))
    }

    @Test
    fun aToolsErrorStaysAnError_AndAnImageIsSavedToAFile() {
        val png = Base64.getEncoder().encodeToString(byteArrayOf(-119, 80, 78, 71))
        val port = serve("application/json", """{"jsonrpc":"2.0","id":1,"result":{"isError":true,"content":[{"type":"text","text":"Nothing was changed."},{"type":"image","mimeType":"image/png","data":"$png"}]}}""")
        discovery(1, port, "/work/a", null)
        val result = bridge().call("wpf_render", JsonObject(), null)
        assertTrue(result.isError)
        assertEquals("Nothing was changed.", result.texts[0])
        val path = Regex("saved at (.+\\.png)").find(result.texts[1])!!.groupValues[1]
        assertEquals(4, File(path).readBytes().size)
    }

    @Test
    fun aJsonRpcErrorIsAnError() {
        val port = serve("application/json", """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"Unknown tool: 'x'"}}""")
        discovery(1, port, "/work/a", null)
        val result = bridge().call("x", JsonObject(), null)
        assertTrue(result.isError)
        assertEquals(listOf("Unknown tool: 'x'"), result.texts)
    }

    @Test
    fun theToolsAreTheLaunchersCache_ElseTheBundledList() {
        val bundled = """{"tools":[{"name":"wpf_get_context","description":"d","inputSchema":{"type":"object","properties":{"document":{"type":"integer"}}}}]}"""
        assertEquals(listOf("wpf_get_context"), bridge(bundled = bundled).tools().map { it.name })
        File(root, "wpf").mkdirs()
        File(root, "wpf/tools.json").writeText("""{"tools":[{"name":"wpf_apply","inputSchema":{"type":"object"}},{"name":"wpf_check"}]}""")
        assertEquals(listOf("wpf_apply", "wpf_check"), bridge(bundled = bundled).tools().map { it.name })
        assertEquals("object", bridge().tools()[1].inputSchema.get("type").asString)
    }

    @Test
    fun thePluginsBundledListIsReadable() {
        val text = McpBridgeTest::class.java.getResource("/mcp/tools.json")?.readText()
        val tools = McpBridge.parseTools(text!!)
        assertTrue(tools.any { it.name == "wpf_get_context" })
        assertTrue(tools.any { it.name == "wpf_open_document" })
        assertNull(tools.firstOrNull { it.description.isBlank() })
    }
}
