// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonParser
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.util.Disposer
import com.intellij.ui.JBColor
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import com.intellij.ui.jcef.JBCefBrowser
import com.intellij.ui.jcef.JBCefBrowserBase
import com.intellij.ui.jcef.JBCefJSQuery
import com.intellij.ide.ui.LafManager
import com.intellij.ide.ui.LafManagerListener
import org.cef.browser.CefBrowser
import org.cef.browser.CefFrame
import org.cef.handler.CefLoadHandlerAdapter
import java.net.URLEncoder
import java.nio.charset.StandardCharsets

/** A message the web client sends its host (shared/web-client/src/host.ts, HostMessage). */
data class HostMessage(
    val type: String,
    val documentId: Int?,
    val path: String?,
    val panel: String?,
    val message: String?,
    val name: String? = null,
    /** 1-based line and column of a `reveal` (Phase 9f). */
    val line: Int? = null,
    val column: Int? = null,
    /** The toolbox item of a `toolboxDrag`. */
    val itemId: String? = null,
    /** The template key of an `openDesigner` (Phase 15h). */
    val templateKey: String? = null,
)

/**
 * The web client in JCEF, loaded from the designer server with `host=rider` and the IDE theme and its colours
 * in the URL.
 * After each load it installs `designerHostBridge` (a JBCefJSQuery) and drains the client's message queue; when the
 * IDE theme changes it calls `designerHostApi.setTheme`.
 */
class DesignerBrowser(parent: Disposable, private val onMessage: (HostMessage) -> Unit) : Disposable {
    val browser = JBCefBrowser()
    private val query = JBCefJSQuery.create(browser as JBCefBrowserBase)

    init {
        Disposer.register(parent, this)
        Disposer.register(this, browser)
        Disposer.register(this, query)
        query.addHandler { json ->
            runCatching {
                val o = JsonParser.parseString(json).asJsonObject
                HostMessage(
                    o.get("type")?.asString.orEmpty(),
                    o.get("documentId")?.asInt,
                    o.get("path")?.asString,
                    o.get("panel")?.asString,
                    o.get("message")?.asString,
                    o.get("name")?.asString,
                    o.get("line")?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isNumber }?.asInt,
                    o.get("column")?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isNumber }?.asInt,
                    o.get("itemId")?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isString }?.asString,
                    o.get("templateKey")?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isString }?.asString,
                )
            }.getOrNull()?.let { m -> ApplicationManager.getApplication().invokeLater { onMessage(m) } }
            null
        }
        browser.jbCefClient.addLoadHandler(object : CefLoadHandlerAdapter() {
            override fun onLoadEnd(cefBrowser: CefBrowser, frame: CefFrame, httpStatusCode: Int) {
                if (!frame.isMain) return
                val bridge = "window.designerHostBridge = function (m) { ${query.inject("JSON.stringify(m)")} };" +
                    " (window.designerHostQueue || []).splice(0).forEach(window.designerHostBridge);"
                cefBrowser.executeJavaScript(bridge, cefBrowser.url, 0)
            }
        }, browser.cefBrowser)
        ApplicationManager.getApplication().messageBus.connect(this).subscribe(LafManagerListener.TOPIC, LafManagerListener {
            // The theme with its colours (a JSON object literal, which is also a JavaScript one; Phase 16j).
            browser.cefBrowser.executeJavaScript("window.designerHostApi && window.designerHostApi.setTheme('${theme()}', ${colors()})", browser.cefBrowser.url, 0)
        })
    }

    /** Loads the client page of a server with the given extra query (`file=…` or `panel=…&document=…`). */
    fun load(port: Int, token: String, query: Map<String, String>) {
        val params = mapOf("token" to token, "host" to "rider", "theme" to theme(), "colors" to colors()) + query
        val search = params.entries.joinToString("&") { (k, v) -> "$k=${URLEncoder.encode(v, StandardCharsets.UTF_8)}" }
        browser.loadURL("http://127.0.0.1:$port/?$search")
    }

    /** Drops a toolbox item at a point of the page (component pixels, which are the page's CSS pixels). */
    fun dropTool(itemId: String, x: Int, y: Int) {
        val id = com.google.gson.JsonPrimitive(itemId).toString()
        browser.cefBrowser.executeJavaScript(
            "window.designerHostApi && window.designerHostApi.dropTool && window.designerHostApi.dropTool($id, $x, $y)",
            browser.cefBrowser.url, 0)
    }

    /** Enters one of the document's templates (its key; Phase 15h), when another designer found it here. */
    fun enterTemplate(key: String) {
        val k = com.google.gson.JsonPrimitive(key).toString()
        browser.cefBrowser.executeJavaScript("window.designerHostApi && window.designerHostApi.enterTemplate && window.designerHostApi.enterTemplate($k)", browser.cefBrowser.url, 0)
    }

    fun showMessage(text: String) {
        val escaped = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
        browser.loadHTML("<html><body style=\"font-family: sans-serif; padding: 8px\">$escaped</body></html>")
    }

    override fun dispose() {}

    companion object {
        /** "light", "dark", or "highContrast" under a high-contrast look and feel (the client then keeps its system colours). */
        fun theme(): String {
            val laf = runCatching { LafManager.getInstance().currentUIThemeLookAndFeel }.getOrNull()
            return HostColors.themeKind(JBColor.isBright(), laf?.id, laf?.name)
        }

        /**
         * The look and feel's colours for the page (Phase 16j): the panel background and label text, the focus
         * colour as the accent, the list selection and the border. The client keeps one only when its text stays
         * readable (4.5:1).
         */
        fun colors(): String = HostColors.json(
            mapOf(
                "background" to UIUtil.getPanelBackground(),
                "foreground" to UIUtil.getLabelForeground(),
                "accent" to JBUI.CurrentTheme.Focus.focusColor(),
                "selectionBackground" to UIUtil.getListSelectionBackground(true),
                "selectionForeground" to UIUtil.getListSelectionForeground(true),
                "border" to JBColor.border(),
            ),
        )
    }
}
