// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AvsSplice.App;

public partial class MainWindow
{
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Dark native caption on Windows 10 20H1+ / Windows 11. Unsupported
        // Windows versions return a failure HRESULT; leave their caption alone.
        int enabled = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,
            20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
