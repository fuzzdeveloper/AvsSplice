// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace AvsSplice.App.Controls;

/// <summary>Row in the media bin. Mutable so refreshes update it in place instead of
/// replacing the ListBox item under the mouse/selection.</summary>
public sealed class MediaRow(string id) : INotifyPropertyChanged
{
    private string _title = "", _details = "", _status = "", _path = "";
    private Brush _statusBrush = Brushes.Transparent;

    public string Id { get; } = id;
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Details { get => _details; set => Set(ref _details, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public Brush StatusBrush { get => _statusBrush; set => Set(ref _statusBrush, value); }
    public string Path { get => _path; set => Set(ref _path, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>UI Automation names the list item after the data object, so the row reads as the
    /// file name instead of the type name.</summary>
    public override string ToString() => string.IsNullOrEmpty(_title) ? _path : _title;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

