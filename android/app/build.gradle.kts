import java.util.Properties

plugins {
    id("com.android.application")
}

val keystorePropsFile = rootProject.file("keystore/keystore.properties")
val keystoreProps = Properties()
if (keystorePropsFile.exists()) {
    keystorePropsFile.inputStream().use { keystoreProps.load(it) }
}

// Version comes from -PversionName / -PversionCode (CI), falling back to the
// repository VERSION file so local builds stay in sync with desktop builds.
fun versionFromFile(): String {
    val file = rootProject.file("../VERSION")
    return if (file.exists()) file.readText().trim().ifEmpty { "1.0.0" } else "1.0.0"
}

fun computedVersionCode(name: String): Int {
    val core = name.substringBefore('-').split('.').mapNotNull { it.toIntOrNull() }
    val major = core.getOrElse(0) { 1 }
    val minor = core.getOrElse(1) { 0 }
    val patch = core.getOrElse(2) { 0 }
    return major * 10000 + minor * 100 + patch
}

val resolvedVersionName = (project.findProperty("versionName") as String?)?.takeIf { it.isNotBlank() } ?: versionFromFile()
val resolvedVersionCode = (project.findProperty("versionCode") as String?)?.toIntOrNull() ?: computedVersionCode(resolvedVersionName)

android {
    namespace = "com.githubgreen.app"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.githubgreen.app"
        minSdk = 29
        targetSdk = 34
        versionCode = resolvedVersionCode
        versionName = resolvedVersionName
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    signingConfigs {
        if (keystorePropsFile.exists()) {
            create("release") {
                storeFile = rootProject.file(keystoreProps.getProperty("storeFile"))
                storePassword = keystoreProps.getProperty("storePassword")
                keyAlias = keystoreProps.getProperty("keyAlias")
                keyPassword = keystoreProps.getProperty("keyPassword")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release")
        }
    }

    lint {
        abortOnError = false
        checkReleaseBuilds = false
    }
}
