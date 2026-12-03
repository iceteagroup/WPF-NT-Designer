// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package model.rider

import com.jetbrains.rd.generator.nova.Ext
import com.jetbrains.rd.generator.nova.PredefinedType.bool
import com.jetbrains.rd.generator.nova.PredefinedType.double
import com.jetbrains.rd.generator.nova.PredefinedType.int
import com.jetbrains.rd.generator.nova.PredefinedType.string
import com.jetbrains.rd.generator.nova.call
import com.jetbrains.rd.generator.nova.field
import com.jetbrains.rd.generator.nova.nullable
import com.jetbrains.rider.model.nova.ide.SolutionModel

/**
 * The protocol between the Rider frontend (Kotlin) and the ReSharper backend plugin (C#): the frontend asks the
 * backend for the designer server of a XAML file's project; the backend starts it on first use.
 */
@Suppress("unused")
object WpfNtDesignerModel : Ext(SolutionModel.Solution) {
    private val StartServerRequest = structdef {
        field("file", string)
        field("serverPath", string)
        field("dotnetPath", string)
        field("mcp", bool)
        // The snapping options (Phase 16b) a new server starts with, from the settings page (Phase 16j).
        field("snapToGrid", bool)
        field("snapToSnapLines", bool)
        field("showGrid", bool)
        field("gridSize", double)
    }

    private val ServerInfo = structdef {
        field("port", int)
        field("token", string)
        field("project", string.nullable)
        field("mcp", bool)
    }

    init {
        call("startServer", StartServerRequest, ServerInfo)
    }
}
