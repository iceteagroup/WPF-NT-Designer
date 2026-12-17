// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.openapi.command.undo.UndoManager
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileEditor.TextEditor
import com.intellij.openapi.fileEditor.FileEditor
import com.intellij.openapi.fileEditor.FileEditorPolicy
import com.intellij.openapi.fileEditor.FileEditorProvider
import com.intellij.openapi.fileEditor.FileEditorState
import com.intellij.openapi.fileEditor.ex.FileEditorProviderManager
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Disposer
import com.intellij.openapi.util.UserDataHolderBase
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.ui.jcef.JBCefApp
import com.jetbrains.rd.ide.model.ServerInfo
import com.jetbrains.rd.util.lifetime.LifetimeDefinition
import java.beans.PropertyChangeListener
import javax.swing.JComponent

/** The editor type id of the designer tab. */
const val DESIGNER_EDITOR_TYPE = "wpfnt-designer"

/** Templates to enter when a file's designer opens (Phase 15h): file path (lower case) to key. */
private val pendingTemplates = java.util.concurrent.ConcurrentHashMap<String, String>()

/** A "WPF NT Designer" tab beside the text editor of `*.xaml` files, except MAUI, WinUI and stock WPF ones ([XamlGate]). */
class DesignerFileEditorProvider : FileEditorProvider, DumbAware {
    override fun accept(project: Project, file: VirtualFile): Boolean =
        file.extension.equals("xaml", ignoreCase = true) && file.isInLocalFileSystem && JBCefApp.isSupported() && XamlGate.claims(file.path)

    override fun createEditor(project: Project, file: VirtualFile): FileEditor = DesignerFileEditor(project, file)

    override fun getEditorTypeId(): String = DESIGNER_EDITOR_TYPE

    override fun getPolicy(): FileEditorPolicy = FileEditorPolicy.PLACE_AFTER_DEFAULT_EDITOR
}

/**
 * The designer of one XAML file: the web client in JCEF, connected to the server of the file's project; once the
 * client opened the document, [DocumentSync] keeps the IDE document and the server equal.
 */
class DesignerFileEditor(private val project: Project, private val file: VirtualFile) : UserDataHolderBase(), FileEditor {
    private val lifetime = LifetimeDefinition()
    private val view = DesignerBrowser(this) { onMessage(it) }
    var server: ServerInfo? = null
        private set
    var documentId: Int? = null
        private set
    private var sync: DocumentSync? = null

    init {
        Disposer.register(this) { lifetime.terminate() }
        view.showMessage("Starting the designer…")
        DesignerServers.forFile(project, lifetime, file.path).whenComplete { server, error ->
            com.intellij.openapi.application.ApplicationManager.getApplication().invokeLater {
                if (Disposer.isDisposed(this)) return@invokeLater
                if (error != null) {
                    view.showMessage("The WPF NT designer could not start: ${error.cause?.message ?: error.message}")
                } else {
                    this.server = server
                    // A template to edit right away, when another designer opened this file on it (Phase 15h).
                    val template = pendingTemplates.remove(file.path.lowercase())
                    view.load(server.port, server.token, mapOf("file" to file.path) + (template?.let { mapOf("template" to it) } ?: emptyMap()))
                }
            }
        }
    }

    private fun onMessage(message: HostMessage) {
        if (message.type == "command") {
            runCommand(message.name)
            return
        }
        // openCode (Phase 16q): the code-behind at a new or picked handler, or View Code (F7); OpenFileDescriptor too.
        if (message.type == "reveal" || message.type == "openCode") {
            message.path?.let { SourceNavigation.open(project, it, message.line, message.column) }
            return
        }
        if (message.type == "openDesigner" && message.path != null && message.templateKey != null) {
            // Edit Current found the template in App.xaml or a resource dictionary: that file's designer, on the template.
            val other = com.intellij.openapi.vfs.LocalFileSystem.getInstance().refreshAndFindFileByPath(message.path.replace('\\', '/')) ?: return
            val manager = FileEditorManager.getInstance(project)
            val open = manager.getEditors(other).filterIsInstance<DesignerFileEditor>().firstOrNull()
            if (open == null) pendingTemplates[other.path.lowercase()] = message.templateKey
            manager.openFile(other, true)
            manager.setSelectedEditor(other, DESIGNER_EDITOR_TYPE)
            // Its designer was open already: enter the template there.
            open?.enterTemplate(message.templateKey)
            return
        }
        val server = server ?: return
        if (message.type == "opened" && message.documentId != null && sync == null) {
            documentId = message.documentId
            val document = FileDocumentManager.getInstance().getDocument(file) ?: return
            RpcClient.connect(server.port, server.token, DesignerBrowser.theme() != "light", hostEditsFiles = true).thenAccept { rpc ->
                com.intellij.openapi.application.ApplicationManager.getApplication().invokeLater {
                    if (Disposer.isDisposed(this)) {
                        rpc.close()
                        return@invokeLater
                    }
                    // A toolbar button's snapping change goes to the settings and the other servers (Phase 16j).
                    rpc.on("designer/optionsChanged") { params -> DesignerSnapping.sync.serverChanged(server.port, params) }
                    // The server exited: the snapping mirror forgets it, so a new server on the same port starts over.
                    rpc.onServerClosed = { DesignerSettings.serverExited(server.port, server.token) }
                    sync = DocumentSync(project, document, rpc, message.documentId, this).also { it.start() }
                    project.messageBus.syncPublisher(ActiveDesigner.TOPIC).designerChanged(this)
                }
            }
        }
    }

    // Undo, redo and save pressed in the designer (JCEF keeps the keys): the document's own undo history and save.
    private fun runCommand(name: String?) {
        val document = FileDocumentManager.getInstance().getDocument(file) ?: return
        when (name) {
            "save" -> FileDocumentManager.getInstance().saveDocument(document)
            // The toolbar's XAML button: the text editor tab of the same file. Rider opens XAML in its own split
            // editor (not "text-editor"), so select the file's first editor that is not the designer.
            "showSource" -> {
                val id = FileEditorProviderManager.getInstance().getProviderList(project, file)
                    .map { it.editorTypeId }.firstOrNull { it != DESIGNER_EDITOR_TYPE } ?: return
                FileEditorManager.getInstance(project).setSelectedEditor(file, id)
            }
            // F4 and the context menu's Properties: the Properties tool window (the page has no grid of its own).
            "properties" -> com.intellij.openapi.wm.ToolWindowManager.getInstance(project).getToolWindow("WPF NT Properties")?.activate(null)
            // The toolbar's panel buttons: the tool window opens, or hides when it is on screen.
            "toggleToolbox", "toggleOutline", "toggleProperties" -> {
                val title = mapOf("toggleToolbox" to "WPF NT Toolbox", "toggleOutline" to "WPF NT Outline", "toggleProperties" to "WPF NT Properties")[name]!!
                com.intellij.openapi.wm.ToolWindowManager.getInstance(project).getToolWindow(title)?.let { if (it.isVisible) it.hide() else it.activate(null) }
            }
            "undo", "redo" -> {
                val textEditor = FileEditorManager.getInstance(project).getEditors(file).firstOrNull { it is TextEditor }
                val undo = UndoManager.getInstance(project)
                if (name == "undo" && undo.isUndoAvailable(textEditor)) undo.undo(textEditor)
                if (name == "redo" && undo.isRedoAvailable(textEditor)) undo.redo(textEditor)
            }
        }
    }

    /** Enters one of this document's templates (Phase 15h). */
    fun enterTemplate(key: String) = view.enterTemplate(key)

    /** Drops a toolbox item dragged from the Toolbox tool window at a point of this editor ([ToolboxDrop]). */
    fun dropTool(itemId: String, x: Int, y: Int) = view.dropTool(itemId, x, y)

    override fun getComponent(): JComponent = view.browser.component

    override fun getPreferredFocusedComponent(): JComponent = view.browser.component

    override fun getName(): String = "WPF NT Designer"

    override fun getFile(): VirtualFile = file

    override fun setState(state: FileEditorState) {}

    override fun isModified(): Boolean = false

    override fun isValid(): Boolean = file.isValid

    override fun addPropertyChangeListener(listener: PropertyChangeListener) {}

    override fun removePropertyChangeListener(listener: PropertyChangeListener) {}

    override fun dispose() {}
}
