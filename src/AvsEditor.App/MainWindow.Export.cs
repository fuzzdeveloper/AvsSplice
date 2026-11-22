using System.IO;
using System.Windows.Input;
using AvsEditor.App.Dialogs;
using AvsEditor.Core.Generation;

namespace AvsEditor.App;

public partial class MainWindow
{
    private void OnExport(object sender, ExecutedRoutedEventArgs e)
    {
        Preview.Stop();
        var fps = _project.Settings.Fps;
        var g = ScriptGenerator.Generate(_project, GeneratorOptions());
        string baseName = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : "video";
        string baseDir = _projectPath != null ? Path.GetDirectoryName(_projectPath)!
            : _project.Media.FirstOrDefault() is { } m ? Path.GetDirectoryName(m.Path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        var timeline = new ExportSource(
            () =>
            {
                if (g.FrameCount == 0) return (null, "The timeline is empty.");
                if (g.Errors.Count > 0) return (null, "Fix these first:\n" + string.Join("\n", g.Errors));
                string path = Path.Combine(_tempDir, "export.avs");
                File.WriteAllText(path, g.Text);
                return (path, null);
            },
            fps.SecondsFor(g.FrameCount),
            Path.Combine(baseDir, baseName + ".mp4"));

        new ExportDialog(_settings, timeline, _tempDir) { Owner = this }.ShowDialog();
    }
}
