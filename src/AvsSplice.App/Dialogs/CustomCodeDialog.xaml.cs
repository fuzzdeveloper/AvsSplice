// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AvsSplice.App.Dialogs;

/// <summary>
/// Room for a multiline AviSynth block. Typing only edits a draft: Apply/OK commit it as one
/// undoable project edit and reload the preview. Cancel drops the draft but keeps earlier Applys.
/// At project level the dialog edits two independent blocks (start/end), selected with a
/// combobox; per-item dialogs hide that choice.
/// </summary>
public partial class CustomCodeDialog : Window
{
    private const string SourceHelperHint =
        " Use ProjectVideoSource(path) / ProjectAudioSource(path) to load files with the project's selected source loader.";

    private readonly Action<string[]> _apply;
    private readonly Func<int, string> _hint;
    private readonly string[] _drafts;
    private readonly string[] _baselines;
    private int _current;
    private bool _initializing;

    /// <summary>Per-item dialog: one fixed location (the item's contribution) and one hint.</summary>
    public CustomCodeDialog(Window owner, string title, string hint, string code, Action<string> apply)
        : this(owner, title, [code], _ => hint, codes => apply(codes[0]), 0, showPlacement: false)
    {
    }

    /// <summary>Project dialog: independent start and end blocks.</summary>
    public CustomCodeDialog(Window owner, string title, string startHint, string endHint,
        string startCode, string endCode, int selectedIndex, Action<string, string> apply)
        : this(owner, title, [startCode, endCode],
            index => index == 1 ? endHint : startHint,
            codes => apply(codes[0], codes[1]), selectedIndex, showPlacement: true)
    {
    }

    private CustomCodeDialog(Window owner, string title, string[] codes,
        Func<int, string> hint, Action<string[]> apply, int selectedIndex, bool showPlacement)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        _hint = hint;
        _apply = apply;
        _drafts = (string[])codes.Clone();
        _baselines = codes.Select(Normalize).ToArray();
        _initializing = true;
        PlacementPanel.Visibility = showPlacement ? Visibility.Visible : Visibility.Collapsed;
        PlacementBox.SelectedIndex = selectedIndex;
        _initializing = false;
        _current = selectedIndex;
        CodeBox.Text = _drafts[selectedIndex];
        UpdateHint();
        Loaded += (_, _) =>
        {
            CodeBox.Focus();
            CodeBox.CaretIndex = CodeBox.Text.Length;
        };
        CodeBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                ApplyDraft();
                e.Handled = true;
            }
        };
    }

    private int Section => PlacementBox.SelectedIndex == 1 ? 1 : 0;

    /// <summary>The start (0) or end (1) block last shown, so the caller can reopen there.</summary>
    public int SelectedSection => Section;

    private void UpdateHint() => HintText.Text = _hint(_current) + SourceHelperHint;

    private void OnPlacementChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        int section = Section;
        if (section == _current) return;
        _drafts[_current] = CodeBox.Text;
        _current = section;
        CodeBox.Text = _drafts[section];
        CodeBox.CaretIndex = CodeBox.Text.Length;
        UpdateHint();
    }

    private static string Normalize(string code) => code.Replace("\r\n", "\n").Replace('\r', '\n');

    private void ApplyDraft()
    {
        _drafts[_current] = CodeBox.Text;
        string[] normalized = _drafts.Select(Normalize).ToArray();
        if (normalized.SequenceEqual(_baselines)) return;
        _apply((string[])_drafts.Clone());
        Array.Copy(normalized, _baselines, normalized.Length);
    }

    private void OnApply(object sender, RoutedEventArgs e) => ApplyDraft();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        ApplyDraft();
        DialogResult = true;
    }
}
