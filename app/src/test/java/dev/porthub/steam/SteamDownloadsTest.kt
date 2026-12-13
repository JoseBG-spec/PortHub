package dev.porthub.steam

import org.junit.Assert.*
import org.junit.Test

class SteamDownloadsTest {
    @Test fun retriesOnlyMissingListsBeforeTransferAndStopsAfterSixAttempts() {
        val missing = "Depot 1145361, 1145363 not listed for app 1145360"
        assertEquals(listOf(3, 6, 9, 9, 9, null), (1..6).map {
            SteamDownloads.depotRetrySeconds(it, missing, false)
        })
        assertEquals(3, SteamDownloads.depotRetrySeconds(1, "Couldn't find any depots", false))
        assertNull(SteamDownloads.depotRetrySeconds(1, missing, true))
        assertNull(SteamDownloads.depotRetrySeconds(1, "No license", false))
        assertNull(SteamDownloads.depotRetrySeconds(1, null, false))
    }
}
