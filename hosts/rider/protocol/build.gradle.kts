// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.
// Adapted from JetBrains/resharper-rider-plugin (Apache-2.0, see THIRD-PARTY-NOTICES.md).

import com.jetbrains.rd.generator.gradle.RdGenTask

plugins {
    id("org.jetbrains.kotlin.jvm")
    id("com.jetbrains.rdgen") version libs.versions.rdGen
}

repositories {
    mavenCentral()
}

kotlin {
    jvmToolchain(25)
}

dependencies {
    implementation(libs.kotlinStdLib)
    implementation(libs.rdGen)
    implementation(project(mapOf("path" to ":", "configuration" to "riderModel")))
}

val DotnetPluginId: String by rootProject

rdgen {
    val csOutput = File(rootDir, "src/dotnet/$DotnetPluginId/Model")
    val ktOutput = File(rootDir, "src/rider/main/kotlin/com/icetea/wpfnt/designer/model")

    verbose = false
    packages = "model.rider"

    generator {
        language = "kotlin"
        transform = "asis"
        root = "com.jetbrains.rider.model.nova.ide.IdeRoot"
        namespace = "com.icetea.wpfnt.designer.model"
        directory = "$ktOutput"
    }

    generator {
        language = "csharp"
        transform = "reversed"
        root = "com.jetbrains.rider.model.nova.ide.IdeRoot"
        namespace = "WpfNT.Designer.Rider.Model"
        directory = "$csOutput"
    }
}

tasks.withType<RdGenTask> {
    val classPath = sourceSets["main"].runtimeClasspath
    dependsOn(classPath)
    classpath(classPath)
}
