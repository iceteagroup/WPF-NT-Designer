// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Test

class SourceNavigationTest {
    @Test
    fun linesAndColumnsAreOneBased() {
        assertEquals(Pair(9, 4), SourceNavigation.position(10, 5))
        assertEquals(Pair(0, 0), SourceNavigation.position(null, null))
        assertEquals(Pair(0, 0), SourceNavigation.position(0, -3))
    }
}
