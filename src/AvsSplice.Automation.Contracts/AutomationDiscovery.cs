// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;

namespace AvsSplice.Automation.Contracts;

/// <summary>One running editor's discovery record in %APPDATA%\AvsSplice\automation\instances.</summary>
public sealed class AutomationDiscoveryInfo
{
    public string InstanceId { get; set; } = "";
    public int Pid { get; set; }
    public string PipeName { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public int ProtocolVersion { get; set; }
    public string Token { get; set; } = "";
    public string? ProjectPath { get; set; }
    public string ProjectTitle { get; set; } = "";
    public DateTimeOffset StartedUtc { get; set; }
}

public static class AutomationDiscoveryStore
{
    public static string DefaultInstancesFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AvsSplice", "automation", "instances");

    public static string FilePath(string folder, string instanceId) => Path.Combine(folder, instanceId + ".json");

    public static void Write(string folder, AutomationDiscoveryInfo info)
    {
        Directory.CreateDirectory(folder);
        string path = FilePath(folder, info.InstanceId);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(info, AutomationProtocol.JsonIndented));
        File.Move(tmp, path, overwrite: true);
    }

    public static void Delete(string folder, string instanceId)
    {
        try { File.Delete(FilePath(folder, instanceId)); } catch { /* ignore */ }
        try { File.Delete(FilePath(folder, instanceId) + ".tmp"); } catch { /* ignore */ }
    }

    public static List<(string Path, AutomationDiscoveryInfo Info)> ReadAll(string folder)
    {
        var result = new List<(string, AutomationDiscoveryInfo)>();
        string[] files;
        try { files = Directory.GetFiles(folder, "*.json"); } catch { return result; }
        foreach (string file in files)
        {
            try
            {
                var info = JsonSerializer.Deserialize<AutomationDiscoveryInfo>(File.ReadAllText(file), AutomationProtocol.Json);
                if (info is { InstanceId.Length: > 0, PipeName.Length: > 0 }) result.Add((file, info));
            }
            catch { /* corrupt or mid-write file: ignored */ }
        }
        return result;
    }

    public static bool TryDeleteStaleIfProcessGone(string path, AutomationDiscoveryInfo info)
    {
        if (IsProcessRunning(info.Pid)) return false;
        try { File.Delete(path); } catch { /* ignore */ }
        return true;
    }

    public static bool IsProcessRunning(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch { return true; }
    }
}
