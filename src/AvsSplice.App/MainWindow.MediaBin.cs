// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Media-bin/editor coordination; file work and project edits stay in the editor.</summary>
public partial class MainWindow : IMediaBinEditor
{
    private void RefreshBin()
    {
        MediaBin.Refresh();
        UpdateSourceTab();
    }

    Project IMediaBinEditor.Project => _project;
    bool IMediaBinEditor.SimpleMode => SimpleMode;
    bool IMediaBinEditor.FormatPending => _matchFirstClip;
    (string Text, bool Error) IMediaBinEditor.MediaStatus(string id) =>
        _mediaStatus.TryGetValue(id, out var status) ? status : ("", false);
    int IMediaBinEditor.Uses(MediaItem media) => Uses(media);
    void IMediaBinEditor.ImportMedia() => ChooseMediaToImport();
    void IMediaBinEditor.AddSelectedMedia() => OnAddSelectedMedia(this, new());
    void IMediaBinEditor.AddSelectedAudio() => OnAddSelectedMediaAudio(this, new());
    void IMediaBinEditor.AddSelectedOverlay() => OnAddSelectedMediaOverlay(this, new());
    void IMediaBinEditor.ShowSelectedSource() => ShowSelectedSource();
    void IMediaBinEditor.ActivateSelectedMedia() => ActivateSelectedMedia();
    void IMediaBinEditor.ReloadSelectedMedia() => OnReloadMediaInfo(this, new());
    void IMediaBinEditor.RelinkSelectedMedia() => OnLocateMedia(this, new());
    void IMediaBinEditor.LocateMissingMedia() => OnLocateMissingMedia(this, new());
    void IMediaBinEditor.RemoveSelectedMedia() => RemoveSelectedMedia();
    void IMediaBinEditor.ReplaceAudio(string mediaId, string? audioId)
    {
        if (_project.FindMedia(mediaId) is { } media) SetAudioReplacement(media, audioId);
    }
}
