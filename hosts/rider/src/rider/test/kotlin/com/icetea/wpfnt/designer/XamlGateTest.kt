// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.file.Files

class XamlGateTest {
    @Test
    fun mauiWinUiAndStockWpfProjectsAreNotDesigned() {
        assertFalse(XamlGate.designable("<Project><PropertyGroup><UseMaui>true</UseMaui></PropertyGroup></Project>"))
        assertFalse(XamlGate.designable("<Project><PropertyGroup><UseWinUI>True</UseWinUI></PropertyGroup></Project>"))
        assertFalse(XamlGate.designable("<Project><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>"))
    }

    @Test
    fun wpfNtProjectsAndOthersAre() {
        assertTrue(XamlGate.designable("<Project><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup><Import Project=\"WpfNtApp.targets\"/></Project>"))
        assertTrue(XamlGate.designable("<Project><PropertyGroup><UsesWpfNt>true</UsesWpfNt></PropertyGroup></Project>"))
        assertTrue(XamlGate.designable("<Project Sdk=\"IceTeaGroup.WPF-NT/1.0.0\"><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>"))
        assertTrue(XamlGate.designable("<Project Sdk=\"WPF-NT/1.0.0\"><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>"))
        assertTrue(XamlGate.designable("<Project Sdk=\"Microsoft.NET.Sdk\"/>"))
    }

    @Test
    fun theNearestProjectDecidesAndAFileOutsideAnyKeepsTheTab() {
        val root = Files.createTempDirectory("xamlgate").toFile()
        try {
            val views = root.resolve("App/Views").apply { mkdirs() }
            root.resolve("App/App.csproj").writeText("<Project><PropertyGroup><UseMaui>true</UseMaui></PropertyGroup></Project>")
            val page = views.resolve("MainPage.xaml").apply { writeText("<ContentPage/>") }
            assertEquals("App.csproj", XamlGate.projectOf(page.path)?.name)
            assertFalse(XamlGate.claims(page.path))
            val loose = root.resolve("Loose.xaml").apply { writeText("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>") }
            assertTrue(XamlGate.projectOf(loose.path) == null || XamlGate.claims(loose.path))
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun mauiXamlIsTheMauiNtDesignersEvenInAProjectTheDesignerTakes() {
        assertTrue(XamlGate.isMauiXaml("<ContentPage xmlns=\"http://schemas.microsoft.com/dotnet/2021/maui\"/>"))
        assertTrue(XamlGate.isMauiXaml("<!-- <Window/> --><m:ContentPage xmlns:m=\"http://schemas.microsoft.com/dotnet/2021/maui\"/>"))
        assertTrue(XamlGate.isMauiXaml("<ContentPage/>"))
        assertFalse(XamlGate.isMauiXaml("<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>"))
        val root = Files.createTempDirectory("xamlgate").toFile()
        try {
            root.resolve("App.csproj").writeText("<Project Sdk=\"Microsoft.NET.Sdk\"/>")
            val page = root.resolve("MainPage.xaml").apply { writeText("<ContentPage xmlns=\"http://schemas.microsoft.com/dotnet/2021/maui\"/>") }
            val window = root.resolve("MainWindow.xaml").apply { writeText("<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>") }
            assertFalse(XamlGate.claims(page.path))
            assertTrue(XamlGate.claims(window.path))
        } finally {
            root.deleteRecursively()
        }
    }
}
