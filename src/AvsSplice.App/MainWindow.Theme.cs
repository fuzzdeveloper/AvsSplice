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
        // Windows 10 20H1+ / Windows 11 use attribute 20; Windows 10 1809
        // (including LTSC 2019) and 1903/1909 use its older value, 19.
        // Try the modern value first, falling back only on a failure HRESULT.
        // If neither is supported, leave the native caption alone.
        int enabled = 1;
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (DwmSetWindowAttribute(hwnd,
                20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref enabled, sizeof(int)) < 0)
            _ = DwmSetWindowAttribute(hwnd,
                19 /* older DWMWA_USE_IMMERSIVE_DARK_MODE */, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
