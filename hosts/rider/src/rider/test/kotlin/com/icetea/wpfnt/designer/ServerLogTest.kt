// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

package com.icetea.wpfnt.designer

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ServerLogTest {
    // The same lines as hosts/common HostLog.Line (HostLogTests), which Visual Studio's Output pane shows.
    @Test
    fun entriesAreWrittenAsTheSharedHostLogLines() {
        assertEquals(
            "[warning] WpfNT.Designer.Server.Rpc.DesignerSession: /p/View.xaml(3,1): load error xaml-syntax; the designer shows it.",
            ServerLog.line("warning", "WpfNT.Designer.Server.Rpc.DesignerSession", "/p/View.xaml(3,1): load error xaml-syntax; the designer shows it."),
        )
        assertEquals("[information] C: one two", ServerLog.line(null, "C", "one\ntwo"))
        assertTrue(ServerLog.isError("critical"))
        assertFalse(ServerLog.isError("warning"))
    }
}
