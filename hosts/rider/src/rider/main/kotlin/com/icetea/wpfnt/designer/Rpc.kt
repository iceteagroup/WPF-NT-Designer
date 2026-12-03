// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.WebSocket
import java.nio.charset.StandardCharsets
import java.util.concurrent.CompletableFuture
import java.util.concurrent.CompletionStage
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

/** A JSON-RPC error answered by the designer server. */
class RpcException(val code: Int, message: String) : Exception(message)

/**
 * The frontend's own connection to the designer server (text only; it opens no surface, so it gets no frames), used
 * to keep the IDE document in sync with a document the designer page opened.
 */
class RpcClient private constructor() : WebSocket.Listener {
    private val nextId = AtomicInteger(1)
    private val pending = ConcurrentHashMap<Int, CompletableFuture<JsonElement?>>()
    private val handlers = ConcurrentHashMap<String, MutableList<(JsonObject) -> Unit>>()
    private val requestHandlers = ConcurrentHashMap<String, (JsonObject) -> CompletableFuture<JsonElement>>()
    private val partial = StringBuilder()
    private lateinit var socket: WebSocket
    @Volatile private var closing = false

    /** Called once when the server ends the connection (it exited) rather than the IDE closing it. */
    @Volatile var onServerClosed: (() -> Unit)? = null

    fun request(method: String, params: JsonObject): CompletableFuture<JsonElement?> {
        val id = nextId.getAndIncrement()
        val future = CompletableFuture<JsonElement?>()
        pending[id] = future
        val message = JsonObject().apply {
            addProperty("jsonrpc", "2.0")
            addProperty("id", id)
            addProperty("method", method)
            add("params", params)
        }
        // A server that exited fails the request instead of throwing on the caller's thread (the EDT, RS-W05).
        try {
            synchronized(this) { socket.sendText(message.toString(), true).join() }
        } catch (e: Exception) {
            pending.remove(id)
            future.completeExceptionally(e)
        }
        return future
    }

    /** Sends a notification (no answer; Phase 16r's `log/subscribe`). */
    fun notify(method: String, params: JsonObject) {
        val message = JsonObject().apply {
            addProperty("jsonrpc", "2.0")
            addProperty("method", method)
            add("params", params)
        }
        runCatching { synchronized(this) { socket.sendText(message.toString(), true).join() } }
    }

    fun on(method: String, handler: (JsonObject) -> Unit) {
        handlers.computeIfAbsent(method) { mutableListOf() }.add(handler)
    }

    /** Answers a server request (Phase 16g) with the handler's result, or its failure as an error. */
    fun onRequest(method: String, handler: (JsonObject) -> CompletableFuture<JsonElement>) {
        requestHandlers[method] = handler
    }

    fun close() {
        closing = true
        if (::socket.isInitialized) socket.sendClose(WebSocket.NORMAL_CLOSURE, "Closed by the IDE.")
    }

    override fun onText(webSocket: WebSocket, data: CharSequence, last: Boolean): CompletionStage<*>? {
        partial.append(data)
        if (last) {
            val text = partial.toString()
            partial.setLength(0)
            receive(text)
        }
        webSocket.request(1)
        return null
    }

    override fun onBinary(webSocket: WebSocket, data: java.nio.ByteBuffer, last: Boolean): CompletionStage<*>? {
        webSocket.request(1)
        return null
    }

    override fun onClose(webSocket: WebSocket, statusCode: Int, reason: String): CompletionStage<*>? {
        val error = IllegalStateException("The designer server closed the connection ($statusCode).")
        pending.values.forEach { it.completeExceptionally(error) }
        pending.clear()
        serverClosed()
        return null
    }

    override fun onError(webSocket: WebSocket, error: Throwable) {
        pending.values.forEach { it.completeExceptionally(error) }
        pending.clear()
        serverClosed()
    }

    private fun serverClosed() {
        if (closing) return
        closing = true
        onServerClosed?.invoke()
    }

    private fun receive(text: String) {
        val message = runCatching { JsonParser.parseString(text).asJsonObject }.getOrNull() ?: return
        val requestId = message.get("id")?.takeIf { it.isJsonPrimitive }
        val requested = message.get("method")?.asString
        if (requested != null && requestId != null) {
            answer(requestId, requested, message.get("params")?.takeIf { it.isJsonObject }?.asJsonObject ?: JsonObject())
            return
        }
        message.get("method")?.asString?.let { method ->
            val params = message.get("params")?.takeIf { it.isJsonObject }?.asJsonObject ?: JsonObject()
            handlers[method]?.forEach { it(params) }
            return
        }
        val id = message.get("id")?.takeIf { it.isJsonPrimitive }?.asInt ?: return
        val future = pending.remove(id) ?: return
        val error = message.get("error")?.takeIf { it.isJsonObject }?.asJsonObject
        if (error != null) future.completeExceptionally(RpcException(error.get("code").asInt, error.get("message").asString))
        else future.complete(message.get("result"))
    }

    private fun answer(id: JsonElement, method: String, params: JsonObject) {
        val handler = requestHandlers[method]
        val result: CompletableFuture<JsonElement> = handler?.let { runCatching { it(params) }.getOrElse { e -> CompletableFuture.failedFuture(e) } }
            ?: CompletableFuture.failedFuture(IllegalStateException("The plugin does not answer '$method'."))
        result.whenComplete { value, error ->
            val reply = JsonObject().apply {
                addProperty("jsonrpc", "2.0")
                add("id", id)
                if (error != null) {
                    add("error", JsonObject().apply {
                        addProperty("code", if (handler == null) -32601 else -32603)
                        addProperty("message", (error.cause ?: error).message ?: error.toString())
                    })
                } else {
                    add("result", value ?: JsonObject())
                }
            }
            runCatching { synchronized(this) { socket.sendText(reply.toString(), true).join() } }
        }
    }

    companion object {
        /** Connects to `ws://127.0.0.1:<port>` with the session token and initializes the session. */
        /**
         * Connects and initializes the session. With [hostEditsFiles] (the document sync's connection only, Phase 16g)
         * the server sends it `host/readFile` and `host/editFile`.
         */
        fun connect(port: Int, token: String, dark: Boolean, hostEditsFiles: Boolean = false): CompletableFuture<RpcClient> {
            val client = RpcClient()
            val uri = URI("ws://127.0.0.1:$port/ws?token=${URLEncoder.encode(token, StandardCharsets.UTF_8)}")
            return HttpClient.newHttpClient().newWebSocketBuilder().buildAsync(uri, client).thenCompose { socket ->
                client.socket = socket
                client.request("session/initialize", JsonObject().apply {
                    addProperty("protocolVersion", 1)
                    addProperty("dpr", 1)
                    addProperty("theme", if (dark) "dark" else "light")
                    addProperty("host", "rider")
                    if (hostEditsFiles) addProperty("hostEditsFiles", true)
                }).thenApply { client }
            }
        }
    }
}
