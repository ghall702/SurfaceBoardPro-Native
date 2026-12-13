using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Settings;

namespace WhiteboardPro.Core.Diagnostics;

/// <summary>
/// Small rolling text log in %LocalAppData%\WhiteboardPro\Logs. Every line passes through
/// <see cref="DeviceKey.Redact"/>, so a device key can never end up on disk even by mistake.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;
    public static event Action<string>? Written; // tests / debug overlay

    private static string File
    {
        get
        {
            if (_file is not null) return _file;
            Directory.CreateDirectory(AppPaths.Logs);
            _file = Path.Combine(AppPaths.Logs, "whiteboard-pro.log");
            try
            {
                var fi = new FileInfo(_file);
                if (fi.Exists && fi.Length > 2_000_000) System.IO.File.Move(_file, _file + ".1", overwrite: true);
            }
            catch (IOException) { }
            return _file;
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {DeviceKey.Redact(message)}";
        Written?.Invoke(line);
        lock (Gate)
        {
            try { System.IO.File.AppendAllText(File, line + Environment.NewLine); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
