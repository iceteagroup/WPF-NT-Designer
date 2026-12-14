// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.command.WriteCommandAction
import com.intellij.openapi.diagnostic.logger
import com.intellij.openapi.editor.Document
import com.intellij.openapi.editor.event.DocumentEvent
import com.intellij.openapi.editor.event.DocumentListener
import com.intellij.openapi.project.Project
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileDocumentManagerListener
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.util.Alarm
import java.util.concurrent.CompletableFuture

/**
 * Keeps an IntelliJ [Document] and the server's copy of a designer document equal (as in VS Code). The
 * document is the source of truth: designer edits (`document/sourceChanged`) become undoable write commands; changes
 * made in the IDE (typing, undo, redo, VCS) go to the server as `document/update`. If the document moved on since
 * the text both last agreed on, a designer edit is not applied and the document is sent instead.
 *
 * Other files (Phase 16g): the server reads them through `host/readFile` (the IDE's document of the file, so
 * unsaved changes count) and edits them through `host/editFile`, which carries this document's edit of the same
 * designer step too. Both are made in one write command, so Rider's undo reverts both files in one step. Nothing is
 * saved. Not tried in Rider (no Rider here); written to the IntelliJ API.
 */
class DocumentSync(
    private val project: Project,
    private val document: Document,
    private val rpc: RpcClient,
    val documentId: Int,
    parent: Disposable,
) : Disposable {
    private val log = logger<DocumentSync>()
    private val alarm = Alarm(Alarm.ThreadToUse.POOLED_THREAD, this)
    private var agreed: String = ""
    private var applying = false
    private var synced = false

    init {
        com.intellij.openapi.util.Disposer.register(parent, this)
        rpc.on("document/sourceChanged") { params ->
            if (params.get("documentId")?.asInt != documentId) return@on
            // Edits of another file (a new handler's code-behind, App.xaml of a new resource) are on disk already.
            val path = params.get("path")?.takeIf { !it.isJsonNull }?.asString
            val file = com.intellij.openapi.fileEditor.FileDocumentManager.getInstance().getFile(document)?.path
            if (file != null && !TextSync.isSameFile(path, file)) return@on
            val edits = params.getAsJsonArray("edits").map {
                val e = it.asJsonObject
                TextEdit(e.get("start").asInt, e.get("length").asInt, e.get("newText").asString)
            }
            val baseHash = params.get("baseHash")?.takeIf { !it.isJsonNull }?.asString
            ApplicationManager.getApplication().invokeLater({ applyServerEdits(edits, baseHash) }, project.disposed)
        }
        rpc.onRequest("host/readFile") { params -> onEdt { readFile(params.get("path").asString) } }
        rpc.onRequest("host/editFile") { params -> onEdt { editFile(params) } }
        // An agent's open_document (MCP): the file in the designer, or its designer brought forward.
        rpc.onRequest("host/openDocument") { params -> onEdt { openDocument(params.get("path").asString) } }
        document.addDocumentListener(object : DocumentListener {
            override fun documentChanged(event: DocumentEvent) {
                if (!applying) {
                    alarm.cancelAllRequests()
                    alarm.addRequest({ ApplicationManager.getApplication().invokeLater({ send() }, project.disposed) }, 150)
                }
            }
        }, this)
        // The file was loaded again from disk (Reload from Disk, a rollback) to the text the server already has: no
        // document change is sent, yet the split view's pane can show typing that did not parse and never reached the
        // document. The document goes to the server anyway, which tells its other clients to read the text again.
        ApplicationManager.getApplication().messageBus.connect(this).subscribe(FileDocumentManagerListener.TOPIC, object : FileDocumentManagerListener {
            override fun fileContentReloaded(file: VirtualFile, reloaded: Document) {
                if (reloaded === document && !applying && document.text == agreed) {
                    ApplicationManager.getApplication().invokeLater({ send(force = true, refresh = true) }, project.disposed)
                }
            }
        })
    }

    /** Attaches to the document and sends the IDE's text (line separators normalized, unsaved changes included). */
    fun start() {
        val attach = JsonObject().apply { addProperty("documentId", documentId) }
        rpc.request("document/attach", attach).whenComplete { _, error ->
            if (error != null) log.warn("Attaching to designer document $documentId failed", error)
            else ApplicationManager.getApplication().invokeLater({ send(force = true) }, project.disposed)
        }
    }

    override fun dispose() {
        rpc.close()
    }

    // A refresh (after a reload to the agreed text, which the server should have) is not the document moving on: refused
    // as stale, a designer edit reached the server first and its document/sourceChanged, on the agreed text, is on its
    // way. The agreed text stays and nothing is sent again, so that edit applies instead of being overwritten.
    private fun send(force: Boolean = false, refresh: Boolean = false) {
        val text = document.text
        if (!force && text == agreed) return
        if (refresh && text != agreed) return send() // the document moved on since the reload: an ordinary send
        // After the first sync the update names the text it was computed against (Phase 16g): when a designer edit
        // reached the server first, the server refuses it with its text; the document is then sent again against that.
        val params = JsonObject().apply {
            addProperty("documentId", documentId)
            addProperty("text", text)
            if (synced) addProperty("baseHash", TextSync.hash(agreed))
        }
        synced = true
        agreed = text
        rpc.request("document/update", params).thenAccept { result ->
            val answer = result?.takeIf { it.isJsonObject }?.asJsonObject ?: return@thenAccept
            val server = answer.get("text")?.takeIf { !it.isJsonNull }?.asString
            if (refresh && answer.get("stale")?.takeIf { !it.isJsonNull }?.asBoolean == true) return@thenAccept
            if (answer.get("stale")?.takeIf { !it.isJsonNull }?.asBoolean == true && server != null) {
                ApplicationManager.getApplication().invokeLater({
                    agreed = server
                    if (document.text != server) send(force = true)
                }, project.disposed)
            } else if (answer.get("rebased")?.takeIf { !it.isJsonNull }?.asBoolean == true && server != null) {
                // Phase 16h: the server re-applied designer edits this document lacked on the text sent.
                ApplicationManager.getApplication().invokeLater({
                    when (TextSync.rebasedAction(document.text, text, server)) {
                        RebasedAction.AGREE -> agreed = server
                        RebasedAction.APPLY -> applyServerEdits(listOf(TextSync.diff(text, server)), TextSync.hash(text))
                        RebasedAction.SEND -> send() // against the text sent: the server rebases again
                    }
                }, project.disposed)
            }
        }.exceptionally { log.warn("document/update failed", it); null }
    }

    private fun onEdt(work: () -> JsonObject): CompletableFuture<com.google.gson.JsonElement> {
        val future = CompletableFuture<com.google.gson.JsonElement>()
        ApplicationManager.getApplication().invokeLater({
            try {
                future.complete(work())
            } catch (e: Exception) {
                future.completeExceptionally(e)
            }
        }, project.disposed)
        return future
    }

    // The IDE's document of a file (its unsaved text), loaded from disk when no editor has it yet.
    private fun documentOf(path: String): Document? =
        LocalFileSystem.getInstance().refreshAndFindFileByPath(path.replace('\\', '/'))?.let { FileDocumentManager.getInstance().getDocument(it) }

    // Only files under the project's folder (defence in depth): the server never names others.
    private fun inProject(path: String): String {
        val base = project.basePath?.replace('\\', '/')?.trimEnd('/') ?: throw IllegalStateException("The project has no folder.")
        val file = path.replace('\\', '/')
        if (!file.startsWith("$base/", ignoreCase = TextSync.pathsIgnoreCase)) throw IllegalArgumentException("${file.substringAfterLast('/')} is not in the project.")
        return path
    }

    private fun openDocument(path: String): JsonObject {
        val file = LocalFileSystem.getInstance().refreshAndFindFileByPath(inProject(path).replace('\\', '/'))
        if (file == null || !file.name.endsWith(".xaml", ignoreCase = true)) {
            return JsonObject().apply { addProperty("opened", false); addProperty("message", "${path.substringAfterLast('/').substringAfterLast('\\')} is not a .xaml file in the project.") }
        }
        val manager = com.intellij.openapi.fileEditor.FileEditorManager.getInstance(project)
        manager.openFile(file, true)
        manager.setSelectedEditor(file, DESIGNER_EDITOR_TYPE)
        return JsonObject().apply { addProperty("opened", true) }
    }

    private fun readFile(path: String): JsonObject =
        JsonObject().apply { documentOf(inProject(path))?.let { addProperty("text", it.text) } }

    // host/editFile: the other file's edit and this document's in one write command (one undo step); nothing when either
    // document is no longer the text the server computed the edit against (this document is then sent, afterwards).
    private fun editFile(params: JsonObject): JsonObject {
        val path = inProject(params.get("path").asString)
        val name = path.substringAfterLast('/').substringAfterLast('\\')
        fun edits(key: String) = params.getAsJsonArray(key)?.map {
            val e = it.asJsonObject
            TextEdit(e.get("start").asInt, e.get("length").asInt, e.get("newText").asString)
        }
        val own = if (params.get("documentId")?.asInt == documentId) edits("documentEdits")?.takeIf { it.isNotEmpty() } else null
        fun refuse(message: String): JsonObject {
            if (own != null) ApplicationManager.getApplication().invokeLater({ send(force = true) }, project.disposed)
            return JsonObject().apply {
                addProperty("applied", false)
                addProperty("message", message)
            }
        }
        val other = documentOf(path) ?: return refuse("$name could not be opened as text.")
        val before = other.text
        if (TextSync.hash(before) != params.get("baseHash")?.asString) return refuse("$name changed in the editor meanwhile; try again.")
        val documentBase = params.get("documentBaseHash")?.takeIf { !it.isJsonNull }?.asString
        // The document's edit applies to the document as it is when the server computed it against this text (a retry
        // after a refusal, Phase 16h), else to the agreed text when the document has not moved on.
        val current = document.text
        val baseText = when {
            own == null -> null
            documentBase != null && TextSync.hash(current) == documentBase -> current
            current == agreed && (documentBase == null || TextSync.hash(agreed) == documentBase) -> agreed
            else -> null
        }
        if (own != null && baseText == null) {
            if (current == agreed) return refuse("The XAML changed in the editor meanwhile; try again.")
            // Typed meanwhile: the text goes back with the refusal and is agreed on, not sent; the server
            // re-applies its edit on it and asks again, or takes it.
            agreed = current
            return JsonObject().apply {
                addProperty("applied", false)
                addProperty("message", "The XAML changed in the editor meanwhile; try again.")
                addProperty("documentText", current)
            }
        }
        val otherChange = TextSync.diff(before, TextSync.apply(before, edits("edits") ?: emptyList()))
        val next = if (own != null && baseText != null) TextSync.apply(baseText, own) else null
        applying = true
        try {
            WriteCommandAction.runWriteCommandAction(project, params.get("label")?.asString ?: "WPF NT Designer Edit", null, {
                other.replaceString(otherChange.start, otherChange.start + otherChange.length, otherChange.newText)
                if (next != null && baseText != null) {
                    val change = TextSync.diff(baseText, next)
                    document.replaceString(change.start, change.start + change.length, change.newText)
                }
            })
        } finally {
            applying = false
        }
        if (next != null) {
            if (document.text == next) agreed = next else ApplicationManager.getApplication().invokeLater({ send() }, project.disposed)
        }
        return JsonObject().apply { addProperty("applied", true) }
    }

    private fun applyServerEdits(edits: List<TextEdit>, baseHash: String?) {
        if (document.text != agreed) {
            send() // the IDE's text changed meanwhile: it wins
            return
        }
        if (baseHash != null && TextSync.hash(agreed) != baseHash) {
            send(force = true) // the server's text is not the agreed one (Phase 16g): resync, apply nothing
            return
        }
        val next = TextSync.apply(agreed, edits)
        val change = TextSync.diff(agreed, next)
        applying = true
        try {
            WriteCommandAction.runWriteCommandAction(project, "WPF NT Designer Edit", null, {
                document.replaceString(change.start, change.start + change.length, change.newText)
            })
        } finally {
            applying = false
        }
        if (document.text == next) agreed = next else send()
    }
}
