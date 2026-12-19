plugins {
    id("com.android.application")
}

// Same key as the companion (build/build-companion.ps1); without it the debug key.
val releaseKeystore: String? = System.getenv("DDS_COMPANION_KEYSTORE")

android {
    namespace = "com.cjrlabs.dds.wipe"
    compileSdk = 37
    buildToolsVersion = "37.0.0"

    defaultConfig {
        applicationId = "com.cjrlabs.dds.wipe"
        minSdk = 24
        // Deliberately Android 13: from targetSdk 34 on, Android refuses wipeData() on the main user for plain
        // device admins (IllegalStateException). Older targets keep the factory reset. Nothing else lives in this
        // APK, so the old target costs nothing elsewhere. The PC installs it only to erase and removes it when refused.
        @Suppress("OldTargetApi", "ExpiredTargetSdkVersion")
        targetSdk = 33
        versionCode = 1
        versionName = "1.0"
    }

    signingConfigs {
        if (releaseKeystore != null) {
            create("release") {
                storeFile = file(releaseKeystore)
                storePassword = System.getenv("DDS_COMPANION_KEYSTORE_PASSWORD")
                keyAlias = "companion"
                keyPassword = System.getenv("DDS_COMPANION_KEYSTORE_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
            signingConfig = if (releaseKeystore != null) signingConfigs.getByName("release") else signingConfigs.getByName("debug")
        }
    }

    lint {
        // targetSdk 33 is the point of this APK (see above); it never goes to a store.
        disable += setOf("ExpiredTargetSdkVersion", "OldTargetApi")
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    dependenciesInfo {
        includeInApk = false
        includeInBundle = false
    }
}
