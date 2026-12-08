// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

/// <summary>Live editor context and operations; the bin never accesses shell controls.</summary>
internal interface IMediaBinEditor
{
    Project Project { get; }
    bool SimpleMode { get; }
    bool FormatPending { get; }
    (string Text, bool Error) MediaStatus(string id);
    int Uses(MediaItem media);
    void ImportMedia();
    void AddSelectedMedia();
    void AddSelectedAudio();
    void AddSelectedOverlay();
    void ShowSelectedSource();
    void ActivateSelectedMedia();
    void ReloadSelectedMedia();
    void RelinkSelectedMedia();
    void LocateMissingMedia();
    void RemoveSelectedMedia();
    void ReplaceAudio(string mediaId, string? audioId);
}
