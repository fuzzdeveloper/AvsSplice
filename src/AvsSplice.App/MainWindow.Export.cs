using System.IO;
using System.Windows.Input;
using AvsSplice.App.Dialogs;
using AvsSplice.Core.Generation;

namespace AvsSplice.App;

public partial class MainWindow
{
    private void OnExport(object sender, ExecutedRoutedEventArgs e)
    {
        Preview.Stop();
        var fps = _project.Settings.Fps;
        var g = ScriptGenerator.Generate(_project, GeneratorOptions());
        // An unsaved project has no name, so suggest the first clip's file name (empty clips and
        // empty groups skipped) rather than a generic "video".
        string baseName = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath)
            : _project.FirstMedia() is { } first ? Path.GetFileNameWithoutExtension(first.Path) + "-exported"
            : "video";
        string baseDir = _projectPath != null ? Path.GetDirectoryName(_projectPath)!
            : _project.Media.FirstOrDefault() is { } m ? Path.GetDirectoryName(m.Path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        var timeline = new ExportSource(
            () =>
            {
                if (g.FrameCount == 0) return (null, "The timeline is empty.");
                if (g.Errors.Count > 0) return (null, "Fix these first:\n" + string.Join("\n", g.Errors.Select(e => e.Describe())));
                string path = Path.Combine(baseDir, $".avssplice-export-{Environment.ProcessId}-{Guid.NewGuid():N}.avs");
                File.WriteAllText(path, g.Text);
                return (path, null);
            },
            fps.SecondsFor(g.FrameCount),
            Path.Combine(baseDir, baseName + ".mp4"), g.FrameCount);

        new ExportDialog(_settings, timeline, _tempDir) { Owner = this }.ShowDialog();
    }
}
