// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.openapi.Disposable
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileEditor.FileEditorManagerEvent
import com.intellij.openapi.fileEditor.FileEditorManagerListener
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.wm.ToolWindow
import com.intellij.openapi.wm.ToolWindowFactory
import com.intellij.util.messages.Topic

/** The designer whose document the tool windows show: the selected designer tab, or the last one. */
fun interface ActiveDesigner {
    fun designerChanged(designer: DesignerFileEditor)

    companion object {
        @JvmField
        val TOPIC: Topic<ActiveDesigner> = Topic.create("WPF NT active designer", ActiveDesigner::class.java)
    }
}

/**
 * Properties, Document Outline and Toolbox as Rider tool windows (Phase 9a): each is a panel page of the web
 * client attached to the active designer's document, so selection and edits stay in sync with it.
 */
abstract class DesignerPanelFactory(private val panel: String) : ToolWindowFactory, DumbAware {
    override fun createToolWindowContent(project: Project, toolWindow: ToolWindow) {
        val disposable: Disposable = toolWindow.disposable
        val view = DesignerBrowser(disposable) { message ->
            if (message.type == "toolboxDrag" && message.itemId != null) ToolboxDrop.start(project, message.itemId, disposable)
            // The property grid's Go To Source and Edit Resource (Phase 16n), the events tab's handler (openCode; Phase 16q).
            if (message.type == "reveal" || message.type == "openCode") message.path?.let { SourceNavigation.open(project, it, message.line, message.column) }
        }
        view.showMessage("Open a XAML file in the WPF NT designer.")
        // The document shown: a server's port and the document's id there (ids are per server, and the designers of
        // files of different projects, or of files outside any, have servers of their own).
        var shown: Pair<Int, Int>? = null
        fun show(designer: DesignerFileEditor) {
            val server = designer.server ?: return
            val id = designer.documentId ?: return
            if (shown == Pair(server.port, id)) return
            shown = Pair(server.port, id)
            view.load(server.port, server.token, mapOf("panel" to panel, "document" to id.toString()))
        }
        val content = toolWindow.contentManager.factory.createContent(view.browser.component, null, false)
        toolWindow.contentManager.addContent(content)
        val connection = project.messageBus.connect(disposable)
        connection.subscribe(ActiveDesigner.TOPIC, ActiveDesigner { show(it) })
        connection.subscribe(FileEditorManagerListener.FILE_EDITOR_MANAGER, object : FileEditorManagerListener {
            override fun selectionChanged(event: FileEditorManagerEvent) {
                (event.newEditor as? DesignerFileEditor)?.let(::show)
            }
        })
        (FileEditorManager.getInstance(project).selectedEditor as? DesignerFileEditor)?.let(::show)
    }
}

class PropertiesToolWindowFactory : DesignerPanelFactory("properties")

class OutlineToolWindowFactory : DesignerPanelFactory("outline")

class ToolboxToolWindowFactory : DesignerPanelFactory("toolbox")

class DataToolWindowFactory : DesignerPanelFactory("data")

/** The Resources panel (Phase 16s). */
class ResourcesToolWindowFactory : DesignerPanelFactory("resources")
