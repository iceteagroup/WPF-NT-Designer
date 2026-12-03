// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.options.SearchableConfigurable
import com.intellij.openapi.ui.TextFieldWithBrowseButton
import com.intellij.ui.components.JBCheckBox
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBTextField
import com.intellij.util.ui.FormBuilder
import com.intellij.util.ui.UIUtil
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.JSpinner
import javax.swing.SpinnerNumberModel

/** The IDE's [SnapSync]: settings in [PropertiesStore], options sent to the servers the backend started. */
object DesignerSnapping {
    private val logger = com.intellij.openapi.diagnostic.Logger.getInstance(DesignerSnapping::class.java)
    private const val TIMEOUT_MS = 10_000L

    val sync = SnapSync(PropertiesStore, TIMEOUT_MS, { logger.info(it) }) { port, options -> sendOptions(port, options) }

    // One short connection per send; it is closed when the server answers, fails or does not answer in time, so a hung
    // server never keeps a connection open.
    private fun sendOptions(port: Int, options: SnapOptions): CompletableFuture<ServerSnapOptions?> {
        val server = DesignerServers.started[port] ?: return CompletableFuture.completedFuture(null)
        return RpcClient.connect(server.port, server.token, DesignerBrowser.theme() != "light")
            .orTimeout(TIMEOUT_MS, TimeUnit.MILLISECONDS)
            .thenCompose { rpc ->
                rpc.request("designer/options", options.toJson())
                    .orTimeout(TIMEOUT_MS, TimeUnit.MILLISECONDS)
                    .whenComplete { _, _ -> rpc.close() }
            }
            .thenApply { result -> result?.takeIf { it.isJsonObject }?.let { ServerSnapOptions.fromServer(it.asJsonObject) } }
    }
}

/**
 * Settings | Tools | WPF NT Designer (Phase 16j): the server path (empty: the server bundled in the plugin), the
 * MCP endpoint and the snapping options (Phase 16b). The values are the `PropertiesComponent` keys the plugin read
 * before ([DesignerSettingsState]). The server path and MCP reach servers started after the change (reopen the
 * designers); the snapping options reach the running servers on Apply.
 */
class DesignerConfigurable : SearchableConfigurable {
    private var panel: JPanel? = null
    private val pathField = JBTextField()
    private val serverPath = TextFieldWithBrowseButton(pathField)
    private val mcp = JBCheckBox("Enable the MCP endpoint (Copilot, AI Assistant and other MCP clients can read and edit open designers)")
    private val snapToGrid = JBCheckBox("Snap to gridlines")
    private val snapToSnapLines = JBCheckBox("Snap to snaplines")
    private val showGrid = JBCheckBox("Show snapping grid")
    private val gridSize = JSpinner(SpinnerNumberModel(SnapOptions.DEFAULT_GRID_SIZE, 2.0, 100.0, 1.0))

    override fun getId(): String = ID

    override fun getDisplayName(): String = "WPF NT Designer"

    override fun createComponent(): JComponent {
        pathField.emptyText.text = "Bundled server"
        serverPath.addBrowseFolderListener(
            null,
            FileChooserDescriptorFactory.singleFile()
                .withTitle("Designer Server")
                .withDescription("WpfNT.Designer.Server.dll, or the server's executable"),
        )
        val form = FormBuilder.createFormBuilder()
            .addLabeledComponent("Designer server:", serverPath)
            .addComponentToRightColumn(hint("Empty: the server bundled in the plugin (or WPFNT_DESIGNER_SERVER). Applies to servers started from now on."))
            .addComponent(mcp)
            .addComponentToRightColumn(hint("Applies to servers started from now on; reopen the designers."))
            .addSeparator()
            .addComponent(snapToGrid)
            .addComponent(snapToSnapLines)
            .addComponent(showGrid)
            .addLabeledComponent("Grid size:", gridSize)
            .addComponentFillVertically(JPanel(), 0)
            .panel
        panel = form
        reset()
        return form
    }

    /** What the page shows. */
    fun shown(): DesignerSettingsState = DesignerSettingsState(
        serverPath.text.trim(),
        mcp.isSelected,
        SnapOptions(snapToGrid.isSelected, snapToSnapLines.isSelected, showGrid.isSelected, SnapOptions.validGridSize((gridSize.value as Number).toDouble())),
    )

    override fun isModified(): Boolean = shown() != DesignerSettingsState.load(PropertiesStore)

    override fun apply() {
        val before = DesignerSettingsState.load(PropertiesStore)
        val after = shown()
        after.save(PropertiesStore)
        if (after.snapping != before.snapping) DesignerSnapping.sync.settingsChanged()
    }

    override fun reset() {
        val state = DesignerSettingsState.load(PropertiesStore)
        serverPath.text = state.serverPath
        mcp.isSelected = state.mcp
        snapToGrid.isSelected = state.snapping.snapToGrid
        snapToSnapLines.isSelected = state.snapping.snapToSnapLines
        showGrid.isSelected = state.snapping.showGrid
        gridSize.value = state.snapping.gridSize
    }

    override fun disposeUIResources() {
        panel = null
    }

    private fun hint(text: String) = JBLabel(text, UIUtil.ComponentStyle.SMALL, UIUtil.FontColor.BRIGHTER)

    companion object {
        const val ID = "com.icetea.wpfnt.designer.settings"
    }
}
