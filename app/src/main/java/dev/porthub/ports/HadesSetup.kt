package dev.porthub.ports

import android.content.Context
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
    private val binaries = setOf("Hades.exe", "EngineWin64sv.dll", "bink2w64.dll")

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

    suspend fun build(ctx: Context, recipe: Recipe, plan: DataPlacer.Plan, builder: EmbedBuilder,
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
        try {
            DataOutputStream(index.outputStream().buffered()).use { out ->
                inventory(plan.files, out) { bytes ->
                    ensureActive()
                    progress(bytes.toFloat() / plan.totalBytes.coerceAtLeast(1), "Checking Steam files")
                }
            }
            builder.build(recipe, audio.map { it to it.name } + (index to "files.bin"), progress)
        } finally {
            index.delete()
        }
    }
}
