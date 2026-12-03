// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.
// Layout adapted from JetBrains/resharper-rider-plugin (Apache-2.0, see THIRD-PARTY-NOTICES.md).

pluginManagement {
    repositories {
        gradlePluginPortal()
        mavenCentral()
    }
    resolutionStrategy {
        eachPlugin {
            // rd-gen is published as a plain Maven artifact, not as a Gradle plugin marker.
            if (requested.id.id == "com.jetbrains.rdgen") {
                useModule("com.jetbrains.rd:rd-gen:${requested.version}")
            }
        }
    }
}

rootProject.name = "wpfnt-designer-rider"

include(":protocol")
