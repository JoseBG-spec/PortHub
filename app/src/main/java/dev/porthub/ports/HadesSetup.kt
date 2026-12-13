package dev.porthub.ports

import android.content.Context
import android.net.Uri
import androidx.core.content.FileProvider
import java.io.DataOutputStream
import java.io.File
import java.security.MessageDigest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

/** Sign a small runner with an inventory of the player's files. The runner
 * receives read access to this Steam download only while importing it. */
object HadesSetup {
    const val PACKAGE = "dev.porthub.hades"
    private const val VULKAN_1_1 = 0x00401000
    internal fun incompatibility(sdk: Int, arm64: Boolean, vulkan11: Boolean, pages: Long): String? = when {
        sdk < 31 -> "Hades needs Android 12 or later to restore its Vulkan surface after leaving the game."
        !arm64 -> "Hades needs a 64-bit ARM Android device."
        !vulkan11 -> "Hades needs a Vulkan 1.1 graphics driver. There is no OpenGL fallback."
        pages != 4096L -> "This experimental Hades build supports 4 KB memory pages only. Its audio libraries are not ready for 16 KB devices."
        else -> null
    }

    fun incompatibility(ctx: Context) = incompatibility(
        android.os.Build.VERSION.SDK_INT, "arm64-v8a" in android.os.Build.SUPPORTED_ABIS,
        ctx.packageManager.hasSystemFeature(android.content.pm.PackageManager.FEATURE_VULKAN_HARDWARE_VERSION, VULKAN_1_1),
        android.system.Os.sysconf(android.system.OsConstants._SC_PAGESIZE)
    )
    private val binaries = setOf("Hades.exe", "EngineWin64sv.dll", "bink2w64.dll")

    fun sourceUri(ctx: Context, root: File): Uri {
        val file = File(root, "x64Vk/Hades.exe")
        val uri = FileProvider.getUriForFile(ctx, ctx.packageName + ".hades.files", file)
        val folder = uri.pathSegments.first()
        check(folder == "game" || folder == "internal")
        return uri.buildUpon().path("/$folder/").build()
    }

    internal fun destination(path: String): String {
        require(path.split('/').none { it == "." || it == ".." || it.isEmpty() || '\\' in it })
        if (path.startsWith("Content/")) return path
        require(path.startsWith("x64Vk/") && path.substringAfter('/') in binaries)
        return path.substringAfter('/')
    }

    internal fun inventory(files: List<Pair<File, String>>, output: DataOutputStream, progress: (Long) -> Unit) {
        val digest = MessageDigest.getInstance("SHA-256")
        val buf = ByteArray(256 * 1024)
        var done = 0L
        output.writeInt(files.size)
        for ((file, relative) in files) {
            output.writeUTF(relative)
            output.writeUTF(destination(relative))
            val length = file.length()
            output.writeLong(length)
            file.inputStream().use { input ->
                while (true) {
                    val n = input.read(buf)
                    if (n < 0) break
                    digest.update(buf, 0, n)
                    done += n
                }
            }
            output.write(digest.digest())
            progress(done)
        }
    }

    suspend fun build(ctx: Context, recipe: Recipe, root: File, plan: DataPlacer.Plan, builder: EmbedBuilder,
                      progress: (Float?, String) -> Unit) = withContext(Dispatchers.IO) {
        check(recipe.apk.packageName == PACKAGE && recipe.embed?.assetsDir == "install")
        check(plan.missing.isEmpty()) { "Missing ${plan.missing.joinToString()}" }
        val spec = requireNotNull(recipe.hadesAudio)
        val audio = FmodFiles(ctx).ensure(spec, progress)
        check(audio.map { it.name }.toSet() == setOf("libfmod.so", "libfmodstudio.so"))
        for (library in audio) {
            val sha = MessageDigest.getInstance("SHA-256").digest(library.readBytes()).joinToString("") { "%02x".format(it) }
            check(sha == spec.files["fmod/libs/android/arm64/${library.name}"]) { "Invalid ${library.name}" }
        }
        if (ctx.packageManager.getLaunchIntentForPackage(PACKAGE) == null) check(ctx.filesDir.usableSpace > plan.totalBytes) {
            "Hades needs room for a private copy of the Steam download"
        }
        val base = builder.baseApk(recipe)
        ctx.assets.open("hades/runner.apk").use { input -> base.outputStream().use { input.copyTo(it) } }
        val index = File.createTempFile("hades", ".bin", ctx.cacheDir)
        val host = File.createTempFile("host", ".txt", ctx.cacheDir)
        try {
            host.writeText(sourceUri(ctx, root).toString())
            DataOutputStream(index.outputStream().buffered()).use { out ->
                inventory(plan.files, out) { bytes ->
                    ensureActive()
                    progress(bytes.toFloat() / plan.totalBytes.coerceAtLeast(1), "Checking Steam files")
                }
            }
            builder.build(recipe, audio.map { it to it.name } + listOf(index to "files.bin", host to "authority"), progress)
        } finally {
            index.delete()
            host.delete()
        }
    }
}
