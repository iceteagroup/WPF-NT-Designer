// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.awt.Color
import java.util.concurrent.CompletableFuture

/** A store over a map, standing in for PropertiesComponent (null unsets, as PropertiesComponent.setValue does). */
class MapStore(val values: MutableMap<String, String> = mutableMapOf()) : SettingsStore {
    override fun get(key: String): String? = values[key]

    override fun set(key: String, value: String?) {
        if (value == null) values.remove(key) else values[key] = value
    }
}

/** Phase 16j: the settings page's values go through the PropertiesComponent keys the plugin always read. */
class DesignerSettingsTest {
    @Test
    fun readsTheExistingKeys() {
        val store = MapStore(
            mutableMapOf(
                "wpfnt.designer.serverPath" to " /opt/designer/WpfNT.Designer.Server.dll ",
                "wpfNT.designer.mcp" to "true",
                "wpfNT.designer.snapToGrid" to "true",
                "wpfNT.designer.snapToSnapLines" to "false",
                "wpfNT.designer.showGrid" to "true",
                "wpfNT.designer.gridSize" to "12.5",
            ),
        )
        assertEquals(
            DesignerSettingsState("/opt/designer/WpfNT.Designer.Server.dll", true, SnapOptions(true, false, true, 12.5)),
            DesignerSettingsState.load(store),
        )
    }

    @Test
    fun noKeysAreTheDefaults() {
        val state = DesignerSettingsState.load(MapStore())
        // MCP is on by default.
        assertEquals(DesignerSettingsState("", true, SnapOptions(false, true, false, 8.0)), state)
    }

    @Test
    fun writesTheKeysAndUnsetsDefaults() {
        val store = MapStore()
        DesignerSettingsState("C:\\Designer\\WpfNT.Designer.Server.dll", true, SnapOptions(true, false, true, 16.0)).save(store)
        assertEquals(
            mapOf(
                "wpfnt.designer.serverPath" to "C:\\Designer\\WpfNT.Designer.Server.dll",
                "wpfNT.designer.snapToGrid" to "true",
                "wpfNT.designer.snapToSnapLines" to "false",
                "wpfNT.designer.showGrid" to "true",
                "wpfNT.designer.gridSize" to "16",
            ),
            store.values,
        )

        // An empty path (the bundled server) and the defaults leave no keys behind.
        DesignerSettingsState().save(store)
        assertEquals(emptyMap<String, String>(), store.values)
    }

    @Test
    fun roundTrips() {
        val store = MapStore()
        val state = DesignerSettingsState("/srv/WpfNT.Designer.Server", false, SnapOptions(false, true, true, 2.5))
        state.save(store)
        assertEquals(state, DesignerSettingsState.load(store))
    }

    @Test
    fun anInvalidGridSizeIsReadAndWrittenAsEight() {
        for (bad in listOf("abc", "0", "1.5", "101", "NaN", "Infinity")) {
            assertEquals(bad, 8.0, DesignerSettingsState.load(MapStore(mutableMapOf("wpfNT.designer.gridSize" to bad))).snapping.gridSize, 0.0)
        }
        val store = MapStore()
        DesignerSettingsState(snapping = SnapOptions(gridSize = 500.0)).save(store)
        assertFalse(store.values.containsKey("wpfNT.designer.gridSize"))
        assertEquals(8.0, SnapOptions(gridSize = Double.NaN).toJson().get("gridSize").asDouble, 0.0)
    }

    @Test
    fun theMcpPropertyIsOnUnlessTurnedOff() {
        // On by default: on leaves no key, off is stored as "false"; an older "true" still reads as on.
        val store = MapStore()
        DesignerSettingsState(mcp = true).save(store)
        assertFalse(store.values.containsKey("wpfNT.designer.mcp"))
        DesignerSettingsState(mcp = false).save(store)
        assertEquals("false", store.values["wpfNT.designer.mcp"])
        assertEquals(true, DesignerSettingsState.load(MapStore(mutableMapOf("wpfNT.designer.mcp" to "true"))).mcp)
    }
}

/**
 * Phase 16j: the settings and the running servers' snapping options stay equal in Rider, by the rules of the 16b
 * mirror (`SnapMirrorTests`, `snapping.test.ts`). Fake servers keep options and a version and answer `designer/options`
 * as the real one does; a notification is what the server announces.
 */
class SnapSyncTest {
    /** A fake designer server: `designer/options` sets the given values and answers them with the next version. */
    class FakeServer(var options: SnapOptions = SnapOptions(), var version: Long = 1) {
        val received = mutableListOf<SnapOptions>()
        var hung = false
        val hungSends = mutableListOf<CompletableFuture<ServerSnapOptions?>>()

        fun take(o: SnapOptions): CompletableFuture<ServerSnapOptions?> {
            received += o
            if (hung) return CompletableFuture<ServerSnapOptions?>().also { hungSends += it }
            if (o != options) {
                options = o
                version++
            }
            return CompletableFuture.completedFuture(ServerSnapOptions(options, version))
        }

        /** A toolbar button on this server: its options change and it announces them. */
        fun toolbar(change: (SnapOptions) -> SnapOptions): JsonObject {
            options = change(options)
            version++
            return notification(version, options)
        }
    }

    private val store = MapStore()
    private val servers = mutableMapOf<Int, FakeServer>()
    private val sync = SnapSync(store, timeoutMs = 300) { port, options ->
        servers[port]?.take(options) ?: CompletableFuture.failedFuture(IllegalStateException("closed"))
    }

    private fun settings() = DesignerSettingsState.load(store).snapping

    private fun apply(options: SnapOptions) {
        DesignerSettingsState(snapping = options).save(store)
        sync.settingsChanged()
        sync.idle()
    }

    private fun start(port: Int, server: FakeServer = FakeServer()): FakeServer {
        servers[port] = server
        sync.started(port)
        sync.idle()
        return server
    }

    @Test
    fun applySendsTheSettingsOnceToEachServerThatDiffers() {
        val a = start(5001)
        val b = start(5002, FakeServer(SnapOptions(snapToGrid = true)))
        // Each server's options are known only from its answer: both are sent the settings once at their start (b
        // differed from them).
        assertEquals(listOf(SnapOptions()), a.received)
        assertEquals(listOf(SnapOptions()), b.received)
        assertEquals(SnapOptions(), b.options)
        sync.started(5002) // a second designer of the same server
        sync.idle()
        assertEquals(1, b.received.size)

        apply(SnapOptions(snapToGrid = true))
        apply(SnapOptions(snapToGrid = true))
        assertEquals(listOf(SnapOptions(), SnapOptions(snapToGrid = true)), a.received)
        assertEquals(2, b.received.size)
    }

    @Test
    fun aToolbarChangeIsWrittenToTheSettingsAndPassedToTheOtherServersNeverBackToItsOrigin() {
        val a = start(5001)
        val b = start(5002)
        sync.serverChanged(5001, a.toolbar { it.copy(showGrid = true) })
        sync.idle()
        assertEquals(SnapOptions(showGrid = true), settings())
        assertEquals(listOf(SnapOptions(), SnapOptions(showGrid = true)), b.received)
        assertEquals(listOf(SnapOptions()), a.received) // only its start

        // The same notification heard by a second designer changes nothing.
        sync.serverChanged(5001, notification(a.version, a.options))
        sync.idle()
        assertEquals(2, b.received.size)
        assertEquals(1, a.received.size)
    }

    @Test
    fun aStaleEchoFromAnotherServerAfterTwoQuickTogglesIsDropped() {
        val a = start(5001)
        val b = start(5002)
        // Two quick presses of Show snapping grid on a: on, then off.
        val on = a.toolbar { it.copy(showGrid = true) }
        val off = a.toolbar { it.copy(showGrid = false) }
        sync.serverChanged(5001, on)
        sync.idle()
        // b took "on" (version 2), and its notification of that comes late, after a's "off".
        val bEchoOfOn = notification(b.version, b.options)
        sync.serverChanged(5001, off)
        sync.idle()
        assertEquals(SnapOptions(showGrid = false), settings())
        assertEquals(SnapOptions(showGrid = false), b.options)
        sync.serverChanged(5002, bEchoOfOn)
        sync.idle()
        // The late echo is no newer than b's answer to "off": the settings and both servers stay off.
        assertEquals(SnapOptions(showGrid = false), settings())
        assertEquals(SnapOptions(showGrid = false), a.options)
        assertEquals(SnapOptions(showGrid = false), b.options)
    }

    @Test
    fun aNotificationWritesOnlyWhatChangedOnTheServerKeepingASettingChangedMeanwhile() {
        val a = start(5001)
        // The user changes the grid size; before a takes it, a's toolbar turns on grid snapping.
        DesignerSettingsState(snapping = SnapOptions(gridSize = 12.0)).save(store)
        sync.serverChanged(5001, a.toolbar { it.copy(snapToGrid = true) })
        sync.idle()
        assertEquals(SnapOptions(snapToGrid = true, gridSize = 12.0), settings())
        assertEquals(SnapOptions(snapToGrid = true, gridSize = 12.0), a.options)
    }

    @Test
    fun aServerWhoseOptionsWereNeverKnownIsOnlyAdoptedOnItsFirstNotification() {
        val a = FakeServer()
        servers[5001] = a
        a.hung = true
        sync.started(5001) // its first send gets no answer: its options stay unknown
        sync.idle()
        a.hung = false
        val note = a.toolbar { it.copy(showGrid = true) }
        sync.serverChanged(5001, note)
        sync.idle()
        // What the button changed cannot be told: nothing is written, and the server takes the settings again.
        assertTrue(store.values.isEmpty())
        assertEquals(SnapOptions(), a.options)
    }

    @Test
    fun aHungServerIsSkippedAfterItsFirstTimeoutAndComesBackWhenItAnswers() {
        val a = start(5001)
        val b = start(5002)
        b.hung = true
        val t0 = System.nanoTime()
        apply(SnapOptions(snapToGrid = true)) // waits once for b's timeout
        assertTrue(System.nanoTime() - t0 >= 250_000_000)
        assertEquals(SnapOptions(snapToGrid = true), a.options)

        // Skipped from now on: a toolbar change on a reaches the settings at once; b gets one background send only.
        val t1 = System.nanoTime()
        sync.serverChanged(5001, a.toolbar { it.copy(showGrid = true) })
        sync.idle()
        apply(SnapOptions(snapToGrid = true, showGrid = true, gridSize = 4.0))
        assertTrue("no step waits for the hung server again", System.nanoTime() - t1 < 250_000_000)
        assertEquals(SnapOptions(snapToGrid = true, showGrid = true, gridSize = 4.0), a.options)
        assertEquals(2, b.hungSends.size) // the first send and one background probe

        // b answers its probe: it is back, and it is sent the settings as they are now.
        b.hung = false
        b.options = SnapOptions(snapToGrid = true, showGrid = true)
        b.version = 5
        b.hungSends.last().complete(ServerSnapOptions(b.options, b.version))
        sync.idle()
        sync.idle()
        assertEquals(SnapOptions(snapToGrid = true, showGrid = true, gridSize = 4.0), b.options)
    }

    @Test
    fun aServerThatExitedIsForgottenSoANewOneOnTheSamePortIsHeardFromVersionOne() {
        val a = start(5001)
        sync.serverChanged(5001, a.toolbar { it.copy(showGrid = true) })
        sync.serverChanged(5001, a.toolbar { it.copy(showGrid = false) })
        sync.serverChanged(5001, a.toolbar { it.copy(showGrid = true) })
        sync.idle()
        assertEquals(4L, a.version)

        // The server exits; a new one gets the same port and starts at version 1 with the settings.
        sync.forget(5001)
        val again = start(5001, FakeServer(SnapOptions(showGrid = true), 1))
        sync.serverChanged(5001, again.toolbar { it.copy(snapToGrid = true) })
        sync.idle()
        assertEquals(SnapOptions(snapToGrid = true, showGrid = true), settings())
    }

    @Test
    fun aServerThatCouldNotTakeTheOptionsGetsThemOnTheNextApply() {
        start(5001)
        val gone = servers.remove(5001)!!
        apply(SnapOptions(gridSize = 10.0)) // the send fails: the server's options stay as last known
        servers[5001] = gone
        apply(SnapOptions(gridSize = 10.0))
        assertEquals(listOf(SnapOptions(), SnapOptions(gridSize = 10.0)), gone.received)
        assertEquals(SnapOptions(gridSize = 10.0), gone.options)
    }

    companion object {
        fun notification(version: Long, options: SnapOptions) = JsonObject().apply {
            add("options", options.toJson().apply { addProperty("version", version) })
        }
    }
}

/** Phase 16j: the Tools menu's MCP toggle writes its own key only. */
class McpSettingTest {
    @Test
    fun writesOnlyTheMcpKey() {
        val store = MapStore(mutableMapOf("wpfNT.designer.gridSize" to "abc", "wpfnt.designer.serverPath" to " x "))
        DesignerSettingsState.saveMcp(store, false)
        assertEquals(mapOf("wpfNT.designer.gridSize" to "abc", "wpfnt.designer.serverPath" to " x ", "wpfNT.designer.mcp" to "false"), store.values)
        DesignerSettingsState.saveMcp(store, true)
        assertFalse(store.values.containsKey("wpfNT.designer.mcp"))
    }
}

/** Phase 16j: Rider's look-and-feel colours as the web client takes them. */
class HostColorsTest {
    @Test
    fun writesCssColoursByTheClientsNames() {
        val json = HostColors.json(
            mapOf("background" to Color(0x2b, 0x2d, 0x30), "accent" to Color(53, 116, 240, 128), "border" to null),
        )
        assertEquals("""{"background":"#2b2d30","accent":"#3574f080"}""", json)
    }

    @Test
    fun reportsHighContrastUnderAHighContrastLookAndFeel() {
        assertEquals("highContrast", HostColors.themeKind(false, "JetBrainsHighContrastTheme", "High Contrast"))
        assertEquals("highContrast", HostColors.themeKind(true, "custom.theme", "My High Contrast"))
        assertEquals("dark", HostColors.themeKind(false, "ExperimentalDark", "Dark"))
        assertEquals("light", HostColors.themeKind(true, "ExperimentalLight", "Light"))
        assertEquals("light", HostColors.themeKind(true, null, null))
    }
}
