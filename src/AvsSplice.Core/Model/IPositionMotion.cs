// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Model;

/// <summary>Shared integer-pixel position keyframes for pictures and text anchors.</summary>
public interface IPositionMotion
{
    int Start { get; set; }
    int Length { get; set; }
    List<OverlayKeyframe> Keyframes { get; set; }
    bool IsAnimated { get; }
    (int X, int Y) PositionAt(int localFrame);
    void SetStaticPosition(int x, int y);
}
