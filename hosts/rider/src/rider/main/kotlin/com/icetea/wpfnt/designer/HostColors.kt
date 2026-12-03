// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import com.google.gson.JsonObject
import java.awt.Color

/** The IDE theme's colours as the web client takes them (host.ts `HostColors`, Phase 16j). */
object HostColors {
    /** `#rrggbb`, or `#rrggbbaa` when the colour is translucent. */
    fun css(c: Color): String =
        if (c.alpha == 255) "#%02x%02x%02x".format(c.red, c.green, c.blue) else "#%02x%02x%02x%02x".format(c.red, c.green, c.blue, c.alpha)

    /** The colours as JSON, by the client's names; missing ones are left out. */
    fun json(colors: Map<String, Color?>): String = JsonObject().apply {
        for ((name, color) in colors) if (color != null) addProperty(name, css(color))
    }.toString()

    /**
     * The client's theme kind: "highContrast" under a high-contrast look and feel (JetBrains' High Contrast theme, id
     * `JetBrainsHighContrastTheme`, or another theme named so), else "light" or "dark" by brightness.
     */
    fun themeKind(bright: Boolean, themeId: String?, themeName: String?): String = when {
        themeId?.contains("HighContrast", ignoreCase = true) == true -> "highContrast"
        themeName?.replace(" ", "")?.contains("HighContrast", ignoreCase = true) == true -> "highContrast"
        bright -> "light"
        else -> "dark"
    }
}
