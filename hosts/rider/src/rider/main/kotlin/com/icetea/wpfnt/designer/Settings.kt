// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import com.intellij.ide.util.PropertiesComponent

/** Where the settings live: the application's `PropertiesComponent` in the IDE, a map in the unit tests. */
interface SettingsStore {
    fun get(key: String): String?

    /** Stores a value; null unsets the key. */
    fun set(key: String, value: String?)
}

/** The application-level `PropertiesComponent`, the store the plugin used before the settings page (nothing migrates). */
object PropertiesStore : SettingsStore {
    override fun get(key: String): String? = PropertiesComponent.getInstance().getValue(key)

    override fun set(key: String, value: String?) = PropertiesComponent.getInstance().setValue(key, value)
}

/** The snapping options of the designer (Phase 16b), as `designer/options` and the VS Code settings name them. */
data class SnapOptions(
    val snapToGrid: Boolean = false,
    val snapToSnapLines: Boolean = true,
    val showGrid: Boolean = false,
    val gridSize: Double = DEFAULT_GRID_SIZE,
) {
    /** The `designer/options` parameters that set these options on a running server. */
    fun toJson(): JsonObject = JsonObject().apply {
        addProperty("snapToGrid", snapToGrid)
        addProperty("snapToSnapLines", snapToSnapLines)
        addProperty("showGrid", showGrid)
        addProperty("gridSize", validGridSize(gridSize))
    }

    companion object {
        const val DEFAULT_GRID_SIZE = 8.0

        /** A grid size the server takes (a finite number from 2 to 100), else the default, as ServerLauncher.SnapSettings does. */
        fun validGridSize(size: Double): Double = if (size.isFinite() && size >= 2.0 && size <= 100.0) size else DEFAULT_GRID_SIZE

        /** The options in a `designer/options` result or `designer/optionsChanged` notification; null when incomplete. */
        fun fromServer(o: JsonObject): SnapOptions? = runCatching {
            SnapOptions(
                o.get("snapToGrid").asBoolean,
                o.get("snapToSnapLines").asBoolean,
                o.get("showGrid").asBoolean,
                validGridSize(o.get("gridSize").asDouble),
            )
        }.getOrNull()
    }
}

/**
 * The values of Settings | Tools | WPF NT Designer (Phase 16j), read and written through the same
 * `PropertiesComponent` keys the plugin used before the page existed. A value equal to its default is unset, as
 * `PropertiesComponent.setValue(key, value, default)` does, so a default never pins a key.
 */
data class DesignerSettingsState(
    /** The designer server (WpfNT.Designer.Server.dll or an executable); empty means the server bundled in the plugin. */
    val serverPath: String = "",
    /** The MCP endpoint for servers started from now on (on by default). */
    val mcp: Boolean = true,
    val snapping: SnapOptions = SnapOptions(),
) {
    fun save(store: SettingsStore) {
        store.set(SERVER_PATH_KEY, serverPath.trim().ifEmpty { null })
        saveMcp(store, mcp)
        store.set(SNAP_TO_GRID_KEY, if (snapping.snapToGrid) "true" else null)
        store.set(SNAP_TO_SNAPLINES_KEY, if (snapping.snapToSnapLines) null else "false")
        store.set(SHOW_GRID_KEY, if (snapping.showGrid) "true" else null)
        val size = SnapOptions.validGridSize(snapping.gridSize)
        store.set(GRID_SIZE_KEY, if (size == SnapOptions.DEFAULT_GRID_SIZE) null else formatSize(size))
    }

    companion object {
        const val SERVER_PATH_KEY = "wpfnt.designer.serverPath"
        const val DOTNET_PATH_KEY = "wpfnt.designer.dotnetPath"

        /** The same names as the VS Code settings (Phase 14 and 16b). */
        const val MCP_KEY = "wpfNT.designer.mcp"
        const val SNAP_TO_GRID_KEY = "wpfNT.designer.snapToGrid"
        const val SNAP_TO_SNAPLINES_KEY = "wpfNT.designer.snapToSnapLines"
        const val SHOW_GRID_KEY = "wpfNT.designer.showGrid"
        const val GRID_SIZE_KEY = "wpfNT.designer.gridSize"

        /** Writes the MCP switch alone (the Tools menu's toggle): no other key is touched. */
        fun saveMcp(store: SettingsStore, mcp: Boolean) = store.set(MCP_KEY, if (mcp) null else "false")

        fun load(store: SettingsStore): DesignerSettingsState = DesignerSettingsState(
            store.get(SERVER_PATH_KEY).orEmpty().trim(),
            bool(store.get(MCP_KEY), true),
            SnapOptions(
                bool(store.get(SNAP_TO_GRID_KEY), false),
                bool(store.get(SNAP_TO_SNAPLINES_KEY), true),
                bool(store.get(SHOW_GRID_KEY), false),
                SnapOptions.validGridSize(store.get(GRID_SIZE_KEY)?.trim()?.toDoubleOrNull() ?: SnapOptions.DEFAULT_GRID_SIZE),
            ),
        )

        // As PropertiesComponent.getBoolean: "true" is true, any other value false, no value the default.
        private fun bool(value: String?, default: Boolean): Boolean = value?.toBoolean() ?: default

        /** "8", "12.5": whole sizes without a fraction. */
        fun formatSize(size: Double): String = if (size == Math.floor(size)) size.toLong().toString() else size.toString()
    }
}
