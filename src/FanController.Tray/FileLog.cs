namespace FanController.Tray;

/// <summary>
/// Events (not every tick) to a file, since a tray app has no console. Kept under 1 MiB: the
/// older half moves to a .old.log. A failure to write is swallowed: logging must never take
/// the fans down.
/// </summary>
internal sealed class FileLog(string path)
{
    private const long MaxBytes = 1 << 20;
    private readonly Lock _gate = new();

    public string Path { get; } = path;

    public void Write(string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var info = new FileInfo(Path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(Path, System.IO.Path.ChangeExtension(Path, ".old.log"), overwrite: true);
                File.AppendAllText(Path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
