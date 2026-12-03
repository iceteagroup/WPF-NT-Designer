// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException

/** A server's snapping options as it answers or announces them, with the version it adds one to on every change. */
data class ServerSnapOptions(val options: SnapOptions, val version: Long) {
    companion object {
        /** From a `designer/options` result or the `options` of `designer/optionsChanged`; null when incomplete. */
        fun fromServer(o: JsonObject): ServerSnapOptions? {
            val options = SnapOptions.fromServer(o) ?: return null
            val version = o.get("version")?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isNumber }?.asLong ?: return null
            return ServerSnapOptions(options, version)
        }
    }
}

/**
 * Keeps the snapping settings (Settings | Tools | WPF NT Designer) and every running server's options in step in Rider
 * (Phase 16j), the rules of the 16b mirror of VS Code and Visual Studio (`snapping.ts`, `SnapMirror.cs`).
 * Every step runs one at a time on its own thread, in order:
 *
 * - [settingsChanged] (Apply) and [started] send the settings to each server whose last known options differ, once per
 *   server however many designers it has. A server's options are known only from its answers and notifications, never
 *   from what was sent before it answered.
 * - [serverChanged] (`designer/optionsChanged`, a toolbar button) drops options no newer than the ones the server
 *   already gave (a late echo of an older change, or the same notification heard by a second designer); otherwise it
 *   writes to the settings only the values that changed on that server and differ from the settings, so a value the
 *   user changed meanwhile is kept, then passes the change to the other servers, never back to the one it came from.
 *   When the server's options were never known, what the button changed cannot be told: they are only taken as known.
 * - Servers are sent to in parallel. One that does not answer within [timeoutMs] is marked unresponsive and skipped (no
 *   step waits for it again); one send still goes out to it in the background, and its answer, or a notification from
 *   it, brings it back.
 *
 * [send] sets the options on a server (`designer/options`) and completes with the server's options and version; it
 * must give up (and close its connection) by itself after a while, as [DesignerSnapping] does.
 */
class SnapSync(
    private val store: SettingsStore,
    private val timeoutMs: Long = 10_000,
    private val log: (String) -> Unit = {},
    private val send: (port: Int, options: SnapOptions) -> CompletableFuture<ServerSnapOptions?>,
) {
    private class Server {
        var known: SnapOptions? = null
        var version = -1L
        var unresponsive = false
        var probing = false
    }

    // Touched only on the executor's thread.
    private val servers = HashMap<Int, Server>()
    private val executor: ExecutorService = Executors.newSingleThreadExecutor { r -> Thread(r, "WPF NT snapping options").apply { isDaemon = true } }

    /** A server is running (on its first start, or when a designer connects to it): it takes the settings. */
    fun started(port: Int) = enqueue {
        servers.getOrPut(port) { Server() }
        sendSettings()
    }

    /** The server's process ended: a new server on the same port starts its versions over. */
    fun forget(port: Int) = enqueue { servers.remove(port) }

    /** The settings were applied: the servers take them. */
    fun settingsChanged() = enqueue { sendSettings() }

    /** A server announced its options (`designer/optionsChanged`; [params] are its parameters). */
    fun serverChanged(port: Int, params: JsonObject) {
        val o = params.get("options")?.takeIf { it.isJsonObject }?.asJsonObject ?: return
        val announced = ServerSnapOptions.fromServer(o) ?: return
        enqueue {
            val server = servers[port] ?: return@enqueue
            if (announced.version <= server.version) return@enqueue
            server.unresponsive = false
            val before = server.known
            server.known = announced.options
            server.version = announced.version
            if (before != null) {
                val settings = DesignerSettingsState.load(store)
                val now = announced.options
                val s = settings.snapping
                fun <T> pick(get: (SnapOptions) -> T): T = if (get(now) != get(before) && get(now) != get(s)) get(now) else get(s)
                val merged = SnapOptions(pick { it.snapToGrid }, pick { it.snapToSnapLines }, pick { it.showGrid }, pick { it.gridSize })
                if (merged != s) settings.copy(snapping = merged).save(store)
            }
            sendSettings()
        }
    }

    /** Waits until every step queued so far is done (the tests wait for it; a background send is not waited for). */
    fun idle() {
        CompletableFuture.supplyAsync({ }, executor).get()
    }

    private fun enqueue(step: () -> Unit) {
        executor.execute {
            try {
                step()
            } catch (e: Exception) {
                log("Could not mirror the snapping options: ${e.message}")
            }
        }
    }

    private fun sendSettings() {
        val settings = DesignerSettingsState.load(store).snapping
        val sends = servers.entries.filter { (_, s) -> s.known != settings }.mapNotNull { (port, server) ->
            if (server.unresponsive) {
                probe(port, server, settings)
                null
            } else {
                Triple(port, server, send(port, settings))
            }
        }
        val deadline = System.nanoTime() + TimeUnit.MILLISECONDS.toNanos(timeoutMs)
        for ((port, server, future) in sends) {
            try {
                val left = maxOf(0L, deadline - System.nanoTime())
                adopt(port, server, future.get(left, TimeUnit.NANOSECONDS))
            } catch (e: TimeoutException) {
                server.unresponsive = true
                log("The designer server on port $port did not answer within $timeoutMs ms; it is skipped until it does.")
            } catch (e: Exception) {
                // One server that cannot take them does not stop the others.
                log("Could not set the snapping options on port $port: ${e.cause?.message ?: e.message}")
            }
        }
    }

    // An unresponsive server: the settings go out in the background, outside the steps; when it answers, it is back.
    private fun probe(port: Int, server: Server, settings: SnapOptions) {
        if (server.probing) return
        server.probing = true
        send(port, settings).whenComplete { result, _ ->
            enqueue {
                server.probing = false
                if (result == null || servers[port] !== server) return@enqueue
                server.unresponsive = false
                adopt(port, server, result)
                sendSettings() // the settings may have changed since
            }
        }
    }

    private fun adopt(port: Int, server: Server, result: ServerSnapOptions?) {
        if (result != null && result.version >= server.version && servers[port] === server) {
            server.known = result.options
            server.version = result.version
        }
    }
}
