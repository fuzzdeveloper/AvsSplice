// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;

namespace AvsSplice.App.Dialogs;

/// <summary>
/// Shows the licence and third-party notices shipped next to the app. Both files are optional:
/// a development build has neither, so the dialog then shows the licence terms in summary only.
/// </summary>
public partial class AboutDialog : Window
{
    private const string ProjectUrl = "https://github.com/fuzzdeveloper/AvsSplice";

    private readonly string? _licensePath = FindShippedFile("LICENSE.txt");
    private readonly string? _noticesPath = FindShippedFile("THIRD-PARTY-NOTICES.txt");

    public AboutDialog()
    {
        InitializeComponent();
        VersionText.Text = "Version " + VersionString();
        LicenseBox.Text = ReadOrExplain(_licensePath,
            "The full licence text is not installed with this build.\n\n" +
            "AvsSplice is licensed under the GNU General Public License, version 2 or\n" +
            "(at your option) any later version. See " + ProjectUrl + " for the full text.");
        NoticesBox.Text = ReadOrExplain(_noticesPath,
            "Third-party notices were not found with this build.");
        OpenLicenseButton.Visibility = _licensePath is null ? Visibility.Collapsed : Visibility.Visible;
        OpenNoticesButton.Visibility = _noticesPath is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string? FindShippedFile(string name)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, name);
            return File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    private static string ReadOrExplain(string? path, string explanation)
    {
        if (path is null) return explanation;
        try { return File.ReadAllText(path); }
        catch (Exception e) { return explanation + "\n\nCould not read " + path + ": " + e.Message; }
    }

    private static string VersionString()
    {
        var assembly = typeof(AboutDialog).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }
        return assembly.GetName().Version?.ToString(3) ?? "unknown";
    }

    private void OnOpenLicense(object sender, RoutedEventArgs e) => Open(_licensePath);

    private void OnOpenNotices(object sender, RoutedEventArgs e) => Open(_noticesPath);

    private static void Open(string? path)
    {
        if (path is null) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { /* no handler for .txt: the text is already visible above */ }
    }

    private void OnOpenProject(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(ProjectUrl) { UseShellExecute = true }); }
        catch (Exception) { /* no default browser */ }
    }
}
