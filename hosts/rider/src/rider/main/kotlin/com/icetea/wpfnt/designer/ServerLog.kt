// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import com.intellij.openapi.diagnostic.Logger
import java.util.concurrent.ConcurrentHashMap

/**
 * The designer server's log in Rider's log (Phase 16r): a connection of the plugin's own sends `log/subscribe` and
 * writes each `log/entry` as one line (`[warning] Category: message`, the format of hosts/common HostLog that Visual
 * Studio uses), errors as errors. Entries carry names, paths, positions and codes, never file contents.
 */
object ServerLog {
    private val logger = Logger.getInstance("WPF NT Designer")
    private val following = ConcurrentHashMap<Int, Pair<String, RpcClient>>()

    /** The line an entry is written as. */
    fun line(level: String?, category: String?, message: String?): String =
        "[${if (level.isNullOrEmpty()) "information" else level}] ${category ?: ""}: ${(message ?: "").replace('\r', ' ').replace('\n', ' ')}"

    /** Whether an entry is an error. */
    fun isError(level: String?): Boolean = level == "error" || level == "critical"

    /** Follows the log of the server on [port] (once per server: another token on the port is another server). */
    fun follow(port: Int, token: String) {
        val current = following[port]
        if (current != null && current.first == token) return
        current?.second?.close()
        RpcClient.connect(port, token, dark = false).thenAccept { client ->
            following[port] = token to client
            client.on("log/entry") { entry -> write(entry) }
            client.onServerClosed = { following.remove(port) }
            client.notify("log/subscribe", JsonObject().apply { addProperty("level", "warning") })
        }.exceptionally { e ->
            logger.warn("The designer server's log is not shown in Rider's log: ${e.message}")
            null
        }
    }

    private fun write(entry: JsonObject) {
        val level = entry.get("level")?.asString
        val text = line(level, entry.get("category")?.asString, entry.get("message")?.asString)
        // Errors are logged as warnings with the error's text: Logger.error opens Rider's "IDE error" report.
        if (isError(level)) logger.warn(text) else logger.info(text)
    }
}
