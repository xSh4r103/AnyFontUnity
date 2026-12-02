using System.Runtime.InteropServices;
using System.Text;

namespace AnyFontUnity.Core.Management;

/// <summary>
/// Writes structured fatal and transient UI/background crash diagnostics to <c>logs/ui_crash.log</c>.
/// </summary>
public static class CrashLogWriter
{
    public const string CrashLogFileName = "ui_crash.log";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string? WriteCrashEntry(string logsDirectory, string source, Exception exception, string appVersion)
    {
        if (string.IsNullOrWhiteSpace(logsDirectory) || exception is null)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(logsDirectory);
            string logPath = Path.Combine(logsDirectory, CrashLogFileName);

            var sb = new StringBuilder();
            sb.AppendLine("============================================================");
            sb.AppendLine($"Timestamp   : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            sb.AppendLine($"App Version : v{(string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion)}");
            sb.AppendLine($"Source      : {(string.IsNullOrWhiteSpace(source) ? "Unknown" : source)}");
            sb.AppendLine($"OS          : {Environment.OSVersion}");
            sb.AppendLine($"Runtime     : {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
            sb.AppendLine("------------------------------------------------------------");
            sb.AppendLine(exception.ToString());
            sb.AppendLine();

            File.AppendAllText(logPath, sb.ToString(), Utf8NoBom);
            return logPath;
        }
        catch
        {
            return null;
        }
    }
}
