// The Rider MCP bridge (MCP phase 4): the designer's tools in the IDE's own MCP server (Rider 2025.2 and later),
// so AI Assistant, Junie and the agents connected to the IDE get them with nothing to configure. The tools are the
// designer server's own: the bridge lists them (the launcher's cache of the last list, else the list bundled with the
// plugin) and forwards each call to the designer server the user works in, found the way the stdio launcher finds it
// (the discovery files under ~/.nt-designer/<designer>). This file has no IntelliJ MCP API in it, so it is built and
// tested with the plugin; the IDE's side is the mcp module (DesignerMcpToolsProvider), loaded only where the IDE's MCP
// server plugin is.
package com.icetea.wpfnt.designer

import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.io.File
import java.net.ProxySelector
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.charset.StandardCharsets
import java.time.Duration
import java.time.OffsetDateTime
import java.util.Base64

/** A designer server as its discovery file describes it. */
data class DiscoveredServer(val pid: Long, val endpoint: URI, val token: String, val folder: String?, val startedAt: OffsetDateTime?, val activeAt: OffsetDateTime?)

/** A tool as the designer server lists it: its input schema is the JSON schema object, as text. */
data class BridgedTool(val name: String, val title: String?, val description: String, val inputSchema: JsonObject)

/** What a forwarded call gave: the texts to show the agent (an image is saved to a file and named), and whether it failed. */
data class BridgedResult(val texts: List<String>, val isError: Boolean)

/**
 * The bridge of one designer ([designer]: the discovery folder's name, "wpf"; [product]: what the messages call it;
 * [startHint]: how the user starts a designer with its MCP tools).
 * [root] is the discovery root ($NT_DESIGNER_HOME, else ~/.nt-designer); [bundledTools] the tools/list result the
 * plugin carries, for when no list was cached yet; [isRunning] whether a process runs (the tests replace it).
 */
class McpBridge(
    private val designer: String,
    private val product: String,
    private val startHint: String,
    private val root: File = defaultRoot(),
    private val bundledTools: () -> String? = { null },
    private val isRunning: (Long) -> Boolean = { pid -> ProcessHandle.of(pid).map { it.isAlive }.orElse(false) },
    private val imageFolder: File = File(System.getProperty("java.io.tmpdir"), "nt-designer-mcp"),
    private val timeout: Duration = Duration.ofMinutes(5),
) {
    private val folder get() = File(root, designer)

    // The designer servers listen on 127.0.0.1 only: never through the IDE's proxy.
    private val http: HttpClient = HttpClient.newBuilder().proxy(ProxySelector.of(null)).connectTimeout(Duration.ofSeconds(10)).build()

    /** The servers running now (the files of processes that are gone are skipped). */
    fun servers(): List<DiscoveredServer> =
        (folder.listFiles { f -> f.isFile && f.name.endsWith(".json") && f.name.removeSuffix(".json").toLongOrNull() != null } ?: emptyArray())
            .mapNotNull { file -> runCatching { parseServer(JsonParser.parseString(file.readText()).asJsonObject) }.getOrNull() }
            .filter { isRunning(it.pid) }

    /**
     * The server to forward to: of those whose project folder holds [projectFolder] (or is inside it: a solution
     * folder holds its projects), else of all, the one the user worked in last. Null when none runs.
     */
    fun pick(servers: List<DiscoveredServer>, projectFolder: String?): DiscoveredServer? {
        val here = if (projectFolder == null) emptyList() else servers.filter { s -> s.folder != null && (contains(s.folder, projectFolder) || contains(projectFolder, s.folder)) }
        val candidates = here.ifEmpty { servers }
        return candidates.sortedWith(compareByDescending<DiscoveredServer> { it.activeAt ?: it.startedAt }.thenByDescending { it.startedAt }).firstOrNull()
    }

    /** The tools: the launcher's cache of the last list (the server's tools as they are now), else the bundled list. */
    fun tools(): List<BridgedTool> {
        val cached = File(folder, "tools.json").takeIf { it.isFile }?.let { runCatching { parseTools(it.readText()) }.getOrNull() }
        if (!cached.isNullOrEmpty()) return cached
        return bundledTools()?.let { runCatching { parseTools(it) }.getOrNull() } ?: emptyList()
    }

    /** Calls [tool] with [arguments] (a JSON object) on the server of [projectFolder]. */
    fun call(tool: String, arguments: JsonObject, projectFolder: String?): BridgedResult {
        val server = pick(servers(), projectFolder) ?: return BridgedResult(listOf(notRunning()), true)
        val request = JsonObject().apply {
            addProperty("jsonrpc", "2.0")
            addProperty("id", 1)
            addProperty("method", "tools/call")
            add("params", JsonObject().apply {
                addProperty("name", tool)
                add("arguments", arguments)
            })
        }
        val response = try {
            http.send(
                HttpRequest.newBuilder(server.endpoint)
                    .timeout(timeout)
                    .header("Authorization", "Bearer ${server.token}")
                    .header("Content-Type", "application/json")
                    .header("Accept", "application/json, text/event-stream")
                    .POST(HttpRequest.BodyPublishers.ofString(request.toString(), StandardCharsets.UTF_8))
                    .build(),
                HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8),
            )
        } catch (e: java.io.IOException) {
            return BridgedResult(listOf("The $product designer did not answer (${e.message ?: e.javaClass.simpleName}). ${notRunning()}"), true)
        }
        if (response.statusCode() !in 200..299) {
            return BridgedResult(listOf("The $product designer answered ${response.statusCode()}."), true)
        }
        val contentType = response.headers().firstValue("Content-Type").orElse("")
        val reply = reply(response.body(), contentType.startsWith("text/event-stream"))
            ?: return BridgedResult(listOf("The $product designer sent no answer to the call."), true)
        reply.getAsJsonObject("error")?.let { error ->
            return BridgedResult(listOf(error.get("message")?.asString ?: error.toString()), true)
        }
        val result = reply.getAsJsonObject("result") ?: return BridgedResult(listOf(reply.toString()), true)
        return BridgedResult(contents(result.getAsJsonArray("content") ?: JsonArray(), result.get("structuredContent")), result.get("isError")?.asBoolean == true)
    }

    private fun notRunning() = "No $product designer with its MCP tools is running. $startHint"

    // The answer of the call: a JSON body, or the event of a stream that answers the request (not a notification).
    private fun reply(body: String, stream: Boolean): JsonObject? {
        if (!stream) return body.takeIf { it.isNotBlank() }?.let { JsonParser.parseString(it).asJsonObject }
        var answer: JsonObject? = null
        val data = StringBuilder()
        fun flush() {
            if (data.isEmpty()) return
            val event = runCatching { JsonParser.parseString(data.toString()).asJsonObject }.getOrNull()
            data.setLength(0)
            if (event != null && event.has("id") && !event.has("method")) answer = event
        }
        for (line in body.split('\n').map { it.trimEnd('\r') }) {
            when {
                line.startsWith("data:") -> data.append(line.substring(if (line.length > 5 && line[5] == ' ') 6 else 5)).append('\n')
                line.isEmpty() -> flush()
            }
        }
        flush()
        return answer
    }

    // The IDE's MCP server passes text only: an image is saved to a file the agent can read, and named.
    private fun contents(content: JsonArray, structured: JsonElement?): List<String> {
        val texts = mutableListOf<String>()
        for (item in content.map { it.asJsonObject }) {
            when (item.get("type")?.asString) {
                "text" -> texts += item.get("text")?.asString ?: ""
                "image" -> texts += saveImage(item.get("data")?.asString ?: "", item.get("mimeType")?.asString ?: "image/png")
                else -> texts += item.toString()
            }
        }
        if (texts.isEmpty() && structured != null && !structured.isJsonNull) texts += structured.toString()
        return texts
    }

    private fun saveImage(data: String, mimeType: String): String {
        val bytes = Base64.getDecoder().decode(data)
        imageFolder.mkdirs()
        val extension = when (mimeType) { "image/jpeg" -> "jpg"; "image/svg+xml" -> "svg"; else -> mimeType.substringAfter('/').ifEmpty { "png" } }
        val file = File.createTempFile("$designer-render-", ".$extension", imageFolder)
        file.writeBytes(bytes)
        return "The image ($mimeType, ${bytes.size} bytes) is saved at ${file.absolutePath}: read that file to see it."
    }

    companion object {
        /** The discovery root: $NT_DESIGNER_HOME, else ~/.nt-designer (as the designer servers and the launcher). */
        fun defaultRoot(): File = System.getenv("NT_DESIGNER_HOME")?.takeIf { it.isNotBlank() }?.let(::File)
            ?: File(System.getProperty("user.home"), ".nt-designer")

        internal fun parseServer(o: JsonObject): DiscoveredServer? {
            val pid = o.get("pid")?.takeIf { it.isJsonPrimitive }?.asLong ?: return null
            val endpoint = o.get("endpoint")?.takeIf { it.isJsonPrimitive }?.asString?.let { runCatching { URI(it) }.getOrNull() } ?: return null
            val token = o.get("token")?.takeIf { it.isJsonPrimitive }?.asString ?: return null
            // Only a server on this machine's loopback gets the token.
            if (endpoint.scheme != "http" || endpoint.host !in setOf("127.0.0.1", "localhost", "[::1]", "::1")) return null
            fun time(name: String) = o.get(name)?.takeIf { it.isJsonPrimitive }?.asString?.let { runCatching { OffsetDateTime.parse(it) }.getOrNull() }
            return DiscoveredServer(pid, endpoint, token, o.get("folder")?.takeIf { it.isJsonPrimitive }?.asString, time("startedAt"), time("activeAt"))
        }

        /** The tools of a tools/list result (or of a whole response that carries one). */
        fun parseTools(text: String): List<BridgedTool> {
            val o = JsonParser.parseString(text).asJsonObject
            val list = (o.getAsJsonObject("result") ?: o).getAsJsonArray("tools") ?: return emptyList()
            return list.map { it.asJsonObject }.mapNotNull { t ->
                val name = t.get("name")?.asString ?: return@mapNotNull null
                BridgedTool(name, t.get("title")?.takeIf { it.isJsonPrimitive }?.asString, t.get("description")?.asString ?: "", t.getAsJsonObject("inputSchema") ?: JsonObject().apply { addProperty("type", "object") })
            }
        }

        private fun contains(folder: String, path: String): Boolean {
            val ignoreCase = System.getProperty("os.name").let { it.startsWith("Windows") || it.startsWith("Mac") }
            val f = File(folder).absoluteFile.normalize().path.trimEnd(File.separatorChar)
            val p = File(path).absoluteFile.normalize().path.trimEnd(File.separatorChar)
            return p.equals(f, ignoreCase) || p.startsWith(f + File.separatorChar, ignoreCase)
        }
    }
}
