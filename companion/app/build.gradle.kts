plugins {
    id("com.android.application")
}

// Release signing comes from build/build-companion.ps1 (key under %APPDATA%\DroidDeviceStudio-release, password via
// DPAPI). Without it the release build is signed with the debug key and only good for development.
val releaseKeystore: String? = System.getenv("DDS_COMPANION_KEYSTORE")

android {
    namespace = "com.cjrlabs.dds.companion"
    compileSdk = 37

    // Must match build/android-toolchain.json, otherwise Gradle tries to download its own default version.
    buildToolsVersion = "37.0.0"

    defaultConfig {
        applicationId = "com.cjrlabs.dds.companion"
        minSdk = 24
        targetSdk = 37
        // The PC compares versionCode to decide whether to install an update. Bump it with every change.
        versionCode = 10
        versionName = "1.9"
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
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = if (releaseKeystore != null) signingConfigs.getByName("release") else signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    // No AndroidX, no libraries: the APK stays tiny and has nothing to update for security reasons.
    dependenciesInfo {
        includeInApk = false
        includeInBundle = false
    }
}
