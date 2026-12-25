namespace EkranStudio.Core.Utils;

public sealed class AppLogger
{
    private const long MaxLogBytes = 1024 * 1024;
    private readonly object _lock = new();
    public string LogPath { get; }

    public AppLogger(string userDataDir)
    {
        string logDir = Path.Combine(userDataDir, "logs");
        Directory.CreateDirectory(logDir);
        LogPath = Path.Combine(logDir, "app.log");
    }

    public void Info(string scope, string message) => Write("INFO", scope, message);
    public void Warn(string scope, string message) => Write("WARN", scope, message);
    public void Error(string scope, string message) => Write("ERROR", scope, message);

    public void Write(string level, string scope, string message)
    {
        string line = $"[{DateTime.UtcNow:O}] [{level}] [{scope}] {message}{Environment.NewLine}";
        lock (_lock)
        {
            try
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes)
                {
                    string prev = LogPath + ".prev";
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(LogPath, prev);
                }
                File.AppendAllText(LogPath, line, System.Text.Encoding.UTF8);
            }
            catch
            {
                // Ignore logging IO failures
            }
        }
    }
}
