// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;

namespace AvsSplice.App.Dialogs;

public partial class ModeChoiceDialog : Window
{
    public bool SimpleMode { get; private set; }

    public ModeChoiceDialog() => InitializeComponent();

    private void OnSimple(object sender, RoutedEventArgs e)
    {
        SimpleMode = true;
        DialogResult = true;
    }

    private void OnAdvanced(object sender, RoutedEventArgs e) => DialogResult = true;
}
