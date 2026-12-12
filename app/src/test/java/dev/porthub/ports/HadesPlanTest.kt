package dev.porthub.ports

import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

class HadesPlanTest {
    @get:Rule val tmp = TemporaryFolder()

    private val recipe = RecipeRepository.parse(File("../tools/hades-runner/recipe.json").readText()).single()

    @Test fun selectsVulkanReleaseAndContentOnly() {
        assertEquals(listOf(1145360), recipe.steamAppIds)
        assertEquals(listOf(1145361, 1145363), recipe.steam.depots)
        assertEquals(recipe.steam.files, recipe.data.include)
        val source = tmp.newFolder()
        val engine = "x64Vk/EngineWin64sv.dll"
        val expected = recipe.data.requiredFiles + listOf("x64Vk/CursorDefault.cur", "Content/Audio/Music.bank")
        val skip = listOf("x64/Hades.exe", "x86/Hades.exe", "Debug/x64Vk/Hades.exe", "x64Vk/Hades.pdb",
            "Content/Movies/MainMenuLoop.bik", "Content/Win/Packages/Launch.pkg", "Content/Win/EffectsForgeD3D11/test")
        for (path in expected + skip) File(source, path).apply { parentFile?.mkdirs(); writeText(path) }
        val plan = DataPlacer.planFiles(source, recipe.data)
        assertEquals(expected.toSet(), plan.files.map { it.second }.toSet())
        assertTrue(plan.missing.isEmpty())
        assertTrue(File(source, engine).delete())
        assertEquals(listOf(engine), DataPlacer.planFiles(source, recipe.data).missing)
    }

    @Test fun checkLocalCopyWhenAvailable() {
        val path = System.getenv("PORTHUB_HADES_DIR") ?: return
        val plan = DataPlacer.planFiles(File(path), recipe.data)
        assertEquals(emptyList<String>(), plan.missing)
        assertEquals(listOf("x64Vk/Hades.exe"), plan.files.map { it.second }.filter { it.endsWith(".exe", true) })
        println("Hades Vulkan selection: ${plan.files.size} files, ${plan.totalBytes} bytes")
    }
}
