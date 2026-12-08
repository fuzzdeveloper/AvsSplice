// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AvsSplice.App.Dialogs;

namespace AvsSplice.App.Controls;

/// <summary>A normal hex TextBox with a compact colour-dialog button in its template.</summary>
[TemplatePart(Name = PickerPart, Type = typeof(Button))]
public sealed class ColorHexBox : TextBox
{
    private const string PickerPart = "PART_PickerButton";
    private Button? _picker;
    private static readonly DependencyPropertyKey SwatchBrushPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(SwatchBrush), typeof(Brush), typeof(ColorHexBox), new PropertyMetadata(Brushes.Transparent));
    public static readonly DependencyProperty SwatchBrushProperty = SwatchBrushPropertyKey.DependencyProperty;
    public Brush SwatchBrush => (Brush)GetValue(SwatchBrushProperty);

    /// <summary>Raised only when a colour is accepted, so the inspector can commit immediately.</summary>
    public event EventHandler? ColorChosen;

    public override void OnApplyTemplate()
    {
        if (_picker != null) _picker.Click -= OnPick;
        base.OnApplyTemplate();
        _picker = GetTemplateChild(PickerPart) as Button;
        if (_picker != null)
        {
            _picker.Click += OnPick;
            System.Windows.Automation.AutomationProperties.SetName(_picker, $"Choose colour ({Name})");
        }
        UpdateSwatch();
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        UpdateSwatch();
    }

    private bool TryColor(out int rgb) => int.TryParse(Text.Trim().TrimStart('#', '$'),
        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb) && rgb is >= 0 and <= 0xFFFFFF;

    private void UpdateSwatch()
    {
        Brush brush = Brushes.Transparent;
        if (TryColor(out int rgb))
        {
            var swatch = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            swatch.Freeze();
            brush = swatch;
        }
        SetValue(SwatchBrushPropertyKey, brush);
    }

    private void OnPick(object sender, RoutedEventArgs e)
    {
        if (!IsEnabled || IsReadOnly || Window.GetWindow(this) is not { } owner) return;
        int initial = TryColor(out int rgb) ? rgb : 0x000000;
        if (NativeColorDialog.Show(owner, initial) is not int selected) return;
        SetCurrentValue(TextProperty, selected.ToString("X6", CultureInfo.InvariantCulture));
        ColorChosen?.Invoke(this, EventArgs.Empty);
    }
}
