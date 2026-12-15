import java.net.URI
import java.security.MessageDigest
import java.util.zip.ZipInputStream

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

/**
 * The voice widget's wake word ("Nandi Ji", WakeWord.kt) listens with Vosk's small offline Hindi model (Apache 2.0,
 * alphacephei.com/vosk/models). It is too big for the repository, so the build downloads it once, checks it against
 * this SHA-256, and puts it in the app's assets as wakeword-model/. A build that cannot download it fails here.
 */
abstract class FetchWakeModel : DefaultTask() {
    @get:Input abstract val url: Property<String>
    @get:Input abstract val sha256: Property<String>
    @get:OutputDirectory abstract val outputDir: DirectoryProperty

    @TaskAction
    fun fetch() {
        val zip = File(temporaryDir, "model.zip")
        if (!zip.exists() || hash(zip) != sha256.get()) {
            URI(url.get()).toURL().openStream().use { input -> zip.outputStream().use { input.copyTo(it) } }
            val got = hash(zip)
            if (got != sha256.get()) { zip.delete(); throw GradleException("wake word model: SHA-256 $got, expected ${sha256.get()}") }
        }
        val root = outputDir.get().asFile
        root.deleteRecursively()
        val target = File(root, "wakeword-model").canonicalFile
        ZipInputStream(zip.inputStream().buffered()).use { z ->
            while (true) {
                val e = z.nextEntry ?: break
                // the zip holds one top folder (the model's name); its contents go straight into wakeword-model/
                val rel = e.name.substringAfter('/', "")
                if (rel.isEmpty() || e.isDirectory || rel.endsWith("README")) continue
                val out = File(target, rel).canonicalFile
                if (!out.path.startsWith(target.path + File.separator)) throw GradleException("wake word model: bad path ${e.name}")
                out.parentFile.mkdirs()
                out.outputStream().use { z.copyTo(it) }
            }
        }
    }

    private fun hash(f: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        f.inputStream().use { input ->
            val buf = ByteArray(1 shl 16)
            while (true) { val n = input.read(buf); if (n < 0) break; md.update(buf, 0, n) }
        }
        return md.digest().joinToString("") { "%02x".format(it) }
    }
}

val fetchWakeModel = tasks.register<FetchWakeModel>("fetchWakeModel") {
    url.set("https://alphacephei.com/vosk/models/vosk-model-small-hi-0.22.zip")
    sha256.set("7c50a10866889f0ac21d912c20537a055a597ed09fc1d3e5bcd798f9f0017e48")
    // outputDir is set by addGeneratedSourceDirectory below
}

androidComponents {
    onVariants { variant ->
        variant.sources.assets?.addGeneratedSourceDirectory(fetchWakeModel, FetchWakeModel::outputDir)
    }
}

// Release signing: values come from ~/.gradle/gradle.properties or environment variables
// (PHONEBOX_STORE_FILE, PHONEBOX_STORE_PASSWORD, PHONEBOX_KEY_ALIAS, PHONEBOX_KEY_PASSWORD).
// Without them, release builds fall back to the debug key so the project still builds anywhere.
fun signingValue(name: String): String? =
    (project.findProperty(name) as String?) ?: System.getenv(name)

android {
    namespace = "net.oxog.phonebox.deskpanel"
    compileSdk = 35

    defaultConfig {
        applicationId = "net.oxog.phonebox.deskpanel"
        minSdk = 21 // Android 5.0; see CONTRIBUTING.md before changing it
        targetSdk = 35
        versionCode = 80
        versionName = "0.11.4"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    signingConfigs {
        val storeFile = signingValue("PHONEBOX_STORE_FILE")
        if (storeFile != null && file(storeFile).exists()) {
            create("release") {
                this.storeFile = file(storeFile)
                storePassword = signingValue("PHONEBOX_STORE_PASSWORD")
                keyAlias = signingValue("PHONEBOX_KEY_ALIAS")
                keyPassword = signingValue("PHONEBOX_KEY_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }

    buildFeatures {
        buildConfig = true
    }

    lint {
        // Unsupported framework calls can crash old phones before the panel opens.
        fatal += "NewApi"
    }

    testOptions {
        // Robolectric needs the app's resources for the renderer-recovery test (#1335)
        unitTests.isIncludeAndroidResources = true
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
}

dependencies {
    implementation("androidx.webkit:webkit:1.12.1")
    // Wake word (WakeWord.kt): Vosk's offline recognizer and the JNA it calls its native library through
    implementation("com.alphacephei:vosk-android:0.3.75")
    implementation("net.java.dev.jna:jna:5.18.1@aar")
    androidTestImplementation("androidx.test:runner:1.6.2")
    androidTestImplementation("androidx.test.ext:junit:1.2.1")
    testImplementation("junit:junit:4.13.2")
    // android.jar's org.json is a stub on the JVM; the real one lets the unit tests build and read JSON
    testImplementation("org.json:json:20240303")
    // Runs MainActivity on the JVM for the WebView renderer-loss regression test (#1335)
    testImplementation("org.robolectric:robolectric:4.14.1")
}
