// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>Saved names that changed: old files still load, and saving only writes the new ones.</summary>
public class ProjectFileMigrationTests
{
    [Fact]
    public void SavedFadeInFadeOutKindLoadsAsFadeOutFadeIn_AndResavesUnderTheNewName()
    {
        var p = ProjectFile.Deserialize(
            "{\"timeline\":{\"main\":[{\"id\":\"s1\",\"out\":29,\"transitionOut\":{\"kind\":\"fadeInFadeOut\",\"frames\":5}}]}}");
        Assert.Equal(TransitionKind.FadeOutFadeIn, p.Timeline.Main[0].TransitionOut!.Kind);
        Assert.Equal(5, p.Timeline.Main[0].TransitionOut!.Frames);
        string json = ProjectFile.Serialize(p);
        Assert.Contains("\"kind\": \"fadeOutFadeIn\"", json);
        Assert.DoesNotContain("fadeInFadeOut", json);
        Assert.Equal(TransitionKind.FadeOutFadeIn, ProjectFile.Deserialize(json).Timeline.Main[0].TransitionOut!.Kind);
    }

    [Fact]
    public void OtherKindsAndUnrelatedTextSurviveUnchanged()
    {
        // Only a "kind" field holds a transition kind: matching text elsewhere is the user's own.
        var p = ProjectFile.Deserialize(
            "{\"timeline\":{\"main\":[{\"id\":\"s1\",\"out\":29,\"label\":\"fadeInFadeOut\"," +
            "\"transitionOut\":{\"kind\":\"cutFadeIn\",\"frames\":5}}]}}");
        var seg = p.Timeline.Main[0];
        Assert.Equal(TransitionKind.CutFadeIn, seg.TransitionOut!.Kind);
        Assert.Equal("fadeInFadeOut", seg.Label);
    }
}
