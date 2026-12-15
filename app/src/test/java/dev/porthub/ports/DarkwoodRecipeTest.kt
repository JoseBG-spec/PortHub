package dev.porthub.ports

import dev.porthub.steam.SteamCloudSaves
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

class DarkwoodRecipeTest {
    private val recipe = RecipeRepository.parse(File("src/main/assets/recipes.json").readText()).single { it.id == "darkwood-unity" }

    @Test fun itIsAOneClickLinuxBuild() {
        assertEquals(listOf(274520), recipe.steamAppIds)
        assertEquals("linux", recipe.steam?.os)
        assertEquals(SetupLevel.ONE_CLICK, SetupLevel.of(recipe))
    }

    @Test fun itsStreamedDataGoesToSharedStorage() {
        val u = recipe.unity!!
        assertTrue(u.streamsInShared)
        assertFalse(u.dataZips)
        assertFalse("Darkwood has no StreamingAssets folder", u.streaming)
        assertEquals(60, u.frameRate)
        assertFalse(u.player.patchLibunity)
    }

    @Test fun steamCloudSavesLandWhereTheGameReadsThem() {
        val saves = recipe.saves!!
        assertEquals("PortHub/Darkwood/Saves", saves.target)
        val root = "%WinAppDataLocalLow%Acid Wizard Studio/Darkwood/"
        assertEquals("1_4Save/prof1/sav.dat", SteamCloudSaves.localPath(root + "1_4Save/prof1/sav.dat", saves))
        assertEquals("1_4Save/profs.dat", SteamCloudSaves.localPath(root + "1_4Save/profs.dat", saves))
        assertNull(SteamCloudSaves.localPath(root + "Player.log", saves))
        assertNull(SteamCloudSaves.localPath(root + "1_4Save/../../evil", saves))
    }
}
