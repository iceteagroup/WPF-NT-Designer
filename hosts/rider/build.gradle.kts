// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.
// Build adapted from JetBrains/resharper-rider-plugin (Apache-2.0, see THIRD-PARTY-NOTICES.md): the Kotlin frontend is
// built with the IntelliJ Platform Gradle plugin, the ReSharper backend with dotnet, and both go into one plugin zip.

import org.jetbrains.intellij.platform.gradle.Constants

plugins {
    id("java")
    alias(libs.plugins.kotlinJvm)
    alias(libs.plugins.intellijPlatform)
}

val DotnetPluginId: String by project
val DotnetProject: String by project
val BuildConfiguration: String by project
val ProductVersion: String by project

version = extra["PluginVersion"] as String

repositories {
    mavenCentral()
    intellijPlatform {
        defaultRepositories()
    }
}

kotlin {
    jvmToolchain(25)
}

sourceSets {
    main {
        kotlin.srcDir("src/rider/main/kotlin")
        resources.srcDir("src/rider/main/resources")
    }
    test {
        kotlin.srcDir("src/rider/test/kotlin")
    }
}

// The IDE's MCP server API as the bridge implements it, declared in src/rider/mcpApi with the same binary signatures:
// compiled against, never packaged (DesignerMcpTools runs only where the IDE's MCP server plugin is).
val mcpApi: SourceSet = sourceSets.create("mcpApi") {
    kotlin.srcDir("src/rider/mcpApi/kotlin")
    compileClasspath += configurations.compileClasspath.get()
}
tasks.named<org.jetbrains.kotlin.gradle.tasks.KotlinCompile>("compileKotlin") {
    libraries.from(mcpApi.output)
}

dependencies {
    intellijPlatform {
        rider(ProductVersion) {
            useInstaller = false
        }
        bundledPlugin("com.intellij.modules.jcef")
        bundledModule("intellij.rider.rdclient.dotnet")
        testFramework(org.jetbrains.intellij.platform.gradle.TestFrameworkType.Platform)
    }
    testImplementation(libs.junit)
}

intellijPlatform {
    pluginConfiguration {
        ideaVersion {
            sinceBuild = "263"
            untilBuild = provider { null }
        }
    }
    buildSearchableOptions = false
    instrumentCode = false
}

// The rd model (protocol/) generates the Kotlin and C# sides of the frontend-backend protocol.
tasks.compileKotlin { dependsOn(":protocol:rdgen") }

val compileDotNet = tasks.register<Exec>("compileDotNet") {
    dependsOn(":protocol:rdgen")
    description = "Builds the ReSharper backend plugin."
    executable = "dotnet"
    args("build", DotnetProject, "-c", BuildConfiguration)
    workingDir = rootDir
}

// The published designer server (eng/publish-server.sh) is bundled as server/ when WPFNT_SERVER_PUBLISH names it;
// the frontend looks for it there when no server path is configured.
val serverPublish: String? = providers.environmentVariable("WPFNT_SERVER_PUBLISH").orNull

tasks.prepareSandbox {
    // The template pack the plugin installs (Templates.kt): put in hosts/rider/templates by
    // `python3 hosts/visualstudio/fetch-templates.py --out hosts/rider/templates` (CI does); without it, none is bundled.
    from(layout.projectDirectory.dir("templates")) {
        include("*.nupkg")
        into("${rootProject.name}/templates")
    }
    dependsOn(compileDotNet)
    if (serverPublish != null) {
        from(serverPublish) { into("${rootProject.name}/server") }
    }
    val output = "src/dotnet/$DotnetPluginId/bin/$DotnetPluginId/$BuildConfiguration"
    from(files("$output/$DotnetPluginId.dll", "$output/$DotnetPluginId.pdb")) {
        into("${rootProject.name}/dotnet")
    }
    doLast {
        listOf("$output/$DotnetPluginId.dll").map(::file).forEach {
            if (!it.exists()) throw GradleException("The backend plugin was not built: $it is missing.")
        }
    }
}

// rider-model.jar of the IDE: the rd model extends Rider's own solution model.
val riderModel: Configuration = configurations.create("riderModel") {
    isCanBeConsumed = true
    isCanBeResolved = false
}

artifacts {
    add(riderModel.name, provider {
        intellijPlatform.platformPath.resolve("lib/rd/rider-model.jar").toFile().also {
            check(it.isFile) { "rider-model.jar is not found at $it" }
        }
    }) {
        builtBy(Constants.Tasks.INITIALIZE_INTELLIJ_PLATFORM_PLUGIN)
    }
}
