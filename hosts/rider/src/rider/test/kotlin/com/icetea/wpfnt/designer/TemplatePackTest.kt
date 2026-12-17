package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files

/** The bundled template pack: which version is bundled and installed, and when to install it. No IntelliJ platform. */
class TemplatePackTest {
    private val listed = listOf(
        "Currently installed items:",
        "   Microsoft.DotNet.Common.ProjectTemplates.10.0",
        "      Version: 10.0.100",
        "   ${TemplatePack.ID}",
        "      Version: 1.0.0-preview.8",
        "      Details:",
        "         Author: Ice Tea Group",
    ).joinToString("\r\n")

    @Test
    fun readsTheInstalledVersion() {
        assertEquals("1.0.0-preview.8", TemplatePack.installedVersion(listed))
        assertEquals("1.0.0-preview.8", TemplatePack.installedVersion(listed.replace(TemplatePack.ID, TemplatePack.ID.lowercase())))
        assertNull(TemplatePack.installedVersion("Currently installed items:\n   Other.Templates\n      Version: 2.0.0"))
        assertEquals("1.0.0-preview.10", TemplatePack.installedVersion("$listed\r\n   ${TemplatePack.ID}\r\n      Version: 1.0.0-preview.10"))
    }

    @Test
    fun ordersNuGetVersions() {
        assertTrue(TemplatePack.compareVersions("1.0.0-preview.8", "1.0.0-preview.10") < 0)
        assertTrue(TemplatePack.compareVersions("1.0.0", "1.0.0-preview.9") > 0)
        assertTrue(TemplatePack.compareVersions("1.0.1-preview.1", "1.0.0") > 0)
        assertEquals(0, TemplatePack.compareVersions("1.0.0-preview.8", "1.0.0-preview.8"))
    }

    @Test
    fun installsWhenNoneOrAnOlderPackIsInstalled() {
        assertTrue(TemplatePack.needsInstall(null, "1.0.0-preview.8"))
        assertTrue(TemplatePack.needsInstall("1.0.0-preview.7", "1.0.0-preview.8"))
        assertFalse(TemplatePack.needsInstall("1.0.0-preview.8", "1.0.0-preview.8"))
        assertFalse(TemplatePack.needsInstall("1.0.0-preview.9", "1.0.0-preview.8"))
    }

    @Test
    fun findsTheNewestBundledPackage() {
        val folder = Files.createTempDirectory("templates").toFile()
        try {
            assertNull(TemplatePack.bundled(folder))
            File(folder, "${TemplatePack.ID}.1.0.0-preview.9.nupkg").writeText("")
            File(folder, "${TemplatePack.ID}.1.0.0-preview.10.nupkg").writeText("")
            File(folder, "Other.Templates.9.0.0.nupkg").writeText("")
            assertEquals("1.0.0-preview.10", TemplatePack.bundled(folder)?.first)
        } finally {
            folder.deleteRecursively()
        }
        assertNull(TemplatePack.bundled(null))
    }
}
