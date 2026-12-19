// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Generation;

/// <summary>What a <see cref="ScriptProblem"/> is about, so the UI can word it without script names.</summary>
public enum ScriptProblemKind
{
    /// <summary>The main track, or a media source loaded for it.</summary>
    Video,
    Overlay,
    Text,
    Audio,
    /// <summary>The project as a whole (settings, transitions, global fades, …).</summary>
    Project,
}

/// <summary>
/// One problem found while generating the script. <see cref="Text"/> reads on its own – the
/// timeline bar shows it as it is, because script variable names mean nothing there (Simple
/// mode doesn't even show the Script tab) – while <see cref="Describe"/> prefixes the variable
/// so the Script tab still says exactly which line to look at.
/// </summary>
public sealed class ScriptProblem
{
    /// <summary>True: the script is unusable as it stands. False: a warning.</summary>
    public bool IsError { get; init; }

    public ScriptProblemKind Kind { get; init; } = ScriptProblemKind.Project;

    /// <summary>Name of the group whose contents the problem is in, or "" for the project timeline.</summary>
    public string Group { get; init; } = "";

    /// <summary>Timeline the problem is in: "root" for the project timeline, otherwise the group id.</summary>
    public string? TimelineId { get; init; }

    /// <summary>Id of the timeline item the problem is about, when it concerns one.</summary>
    public string? ItemId { get; init; }

    /// <summary>Variable in the generated script ("s2", "o3", "a1", "m1"), or "" when there is none.</summary>
    public string Variable { get; init; } = "";

    /// <summary>What is wrong, worded so that it makes sense without the variable name.</summary>
    public string Text { get; init; } = "";

    /// <summary>Text for the Script tab: "group \"Intro\" › o3: Overlay is cut off…", or just the text.</summary>
    public string Describe() =>
        (Group.Length > 0 ? $"group \"{Group}\" › " : "") +
        (Variable.Length > 0 ? Variable + ": " : "") + Text;

    public override string ToString() => (IsError ? "Error: " : "Warning: ") + Describe();
}
