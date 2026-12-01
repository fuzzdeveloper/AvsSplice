using System.Windows;
using System.Windows.Input;

namespace AvsSplice.App.Dialogs;

/// <summary>
/// Room for a multiline AviSynth block. Typing only edits a draft: Apply/OK commit it as one
/// undoable project edit and reload the preview. Cancel drops the draft but keeps earlier Applys.
/// </summary>
public partial class CustomCodeDialog : Window
{
    private readonly Action<string> _apply;
    private string _baseline;

    public CustomCodeDialog(Window owner, string title, string hint, string code, Action<string> apply)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        HintText.Text = hint + " Use ProjectVideoSource(path) / ProjectAudioSource(path) to load files with the project's selected source loader.";
        CodeBox.Text = code;
        _baseline = Normalize(code);
        _apply = apply;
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

    private static string Normalize(string code) => code.Replace("\r\n", "\n").Replace('\r', '\n');

    private void ApplyDraft()
    {
        string text = CodeBox.Text;
        if (Normalize(text) == _baseline) return;
        _apply(text);
        _baseline = Normalize(text);
    }

    private void OnApply(object sender, RoutedEventArgs e) => ApplyDraft();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        ApplyDraft();
        DialogResult = true;
    }
}
