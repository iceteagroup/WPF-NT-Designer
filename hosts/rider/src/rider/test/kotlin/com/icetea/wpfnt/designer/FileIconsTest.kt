// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class FileIconsTest {
    private val files = setOf("MainWindow.xaml", "MainWindow.xaml.cs", "App.xaml", "App.xaml.cs", "Styles.xaml", "Loose.xaml.cs")
    private fun kind(name: String) = XamlViews.kind(name) { it in files }

    @Test
    fun viewsAndTheirCodeBehindGetTheMark() {
        assertEquals(XamlViews.Kind.View, kind("MainWindow.xaml"))
        assertEquals(XamlViews.Kind.CodeBehind, kind("MainWindow.xaml.cs"))
    }

    @Test
    fun theApplicationAndResourceDictionariesDoNot() {
        assertNull(kind("App.xaml"))
        assertNull(kind("App.xaml.cs"))
        assertNull(kind("Styles.xaml"))
        assertNull(kind("Loose.xaml.cs"))
    }

    /** a VB view's .xaml.vb, and VB's Application.xaml. */
    @Test
    fun visualBasicViewsGetTheMark() {
        val vb = setOf("MainWindow.xaml", "MainWindow.xaml.vb", "Application.xaml", "Application.xaml.vb", "Loose.xaml.vb")
        fun kind(name: String) = XamlViews.kind(name) { it in vb }
        assertEquals(XamlViews.Kind.View, kind("MainWindow.xaml"))
        assertEquals(XamlViews.Kind.CodeBehind, kind("MainWindow.xaml.vb"))
        assertNull(kind("Application.xaml"))
        assertNull(kind("Application.xaml.vb"))
        assertNull(kind("Loose.xaml.vb"))
    }
}
