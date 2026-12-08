// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AvsSplice.App.Dialogs;

/// <summary>The standard Windows colour dialog; no WinForms or third-party UI dependency.</summary>
internal static class NativeColorDialog
{
    // Windows remembers custom swatches for the lifetime of this editor process.
    private static readonly int[] CustomColors = Enumerable.Repeat(0xFFFFFF, 16).ToArray();

    public static int? Show(Window owner, int rgb)
    {
        var pinned = GCHandle.Alloc(CustomColors, GCHandleType.Pinned);
        try
        {
            var data = new ChooseColorData
            {
                Size = Marshal.SizeOf<ChooseColorData>(),
                Owner = new WindowInteropHelper(owner).EnsureHandle(),
                Result = SwapRedBlue(rgb),
                CustomColors = pinned.AddrOfPinnedObject(),
                Flags = 0x00000001 | 0x00000002, // CC_RGBINIT | CC_FULLOPEN
            };
            if (ChooseColor(ref data)) return SwapRedBlue(data.Result);
            int error = CommDlgExtendedError();
            if (error != 0) throw new InvalidOperationException($"Windows colour dialog failed (0x{error:X}).");
            return null; // Cancel does not change the field.
        }
        finally { pinned.Free(); }
    }

    // AviSynth/UI hex is RRGGBB; Windows COLORREF is 00BBGGRR.
    private static int SwapRedBlue(int color) =>
        ((color & 0xFF) << 16) | (color & 0xFF00) | ((color >> 16) & 0xFF);

    [StructLayout(LayoutKind.Sequential)]
    private struct ChooseColorData
    {
        public int Size;
        public nint Owner;
        public nint Instance;
        public int Result;
        public nint CustomColors;
        public int Flags;
        public nint CustomData;
        public nint Hook;
        public nint TemplateName;
    }

    [DllImport("comdlg32.dll", EntryPoint = "ChooseColorW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChooseColor(ref ChooseColorData data);

    [DllImport("comdlg32.dll", ExactSpelling = true)]
    private static extern int CommDlgExtendedError();
}
