// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.intellij.openapi.Disposable
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Disposer
import java.awt.AWTEvent
import java.awt.Point
import java.awt.Toolkit
import java.awt.event.AWTEventListener
import java.awt.event.KeyEvent
import java.awt.event.MouseEvent
import javax.swing.SwingUtilities

/**
 * Drops a toolbox item dragged from the Toolbox tool window onto the designer under the pointer. Each JCEF browser
 * keeps its own HTML drags, so the panel page reports the drag (`toolboxDrag`) and this follows the mouse until the
 * button is released (Escape or a new press cancels), then asks the designer page to drop the item there.
 */
object ToolboxDrop {
    private var active: AWTEventListener? = null

    /** Starts following a drag of [itemId]; called on the EDT while the button is still down. */
    fun start(project: Project, itemId: String, parent: Disposable) {
        stop()
        val listener = object : AWTEventListener {
            override fun eventDispatched(event: AWTEvent) {
                when {
                    event is KeyEvent && event.id == KeyEvent.KEY_PRESSED && event.keyCode == KeyEvent.VK_ESCAPE -> stop()
                    event is MouseEvent && event.id == MouseEvent.MOUSE_PRESSED -> stop()
                    event is MouseEvent && event.id == MouseEvent.MOUSE_RELEASED && event.button == MouseEvent.BUTTON1 -> {
                        stop()
                        drop(project, itemId, event.locationOnScreen)
                    }
                }
            }
        }
        active = listener
        Toolkit.getDefaultToolkit().addAWTEventListener(listener, AWTEvent.MOUSE_EVENT_MASK or AWTEvent.KEY_EVENT_MASK)
        Disposer.register(parent) { if (active === listener) stop() }
    }

    private fun stop() {
        active?.let { Toolkit.getDefaultToolkit().removeAWTEventListener(it) }
        active = null
    }

    private fun drop(project: Project, itemId: String, screen: Point) {
        if (project.isDisposed) return
        for (editor in FileEditorManager.getInstance(project).selectedEditors) {
            if (editor !is DesignerFileEditor) continue
            val component = editor.component
            if (!component.isShowing) continue
            val local = Point(screen)
            SwingUtilities.convertPointFromScreen(local, component)
            if (component.contains(local)) {
                editor.dropTool(itemId, local.x, local.y)
                return
            }
        }
    }
}
