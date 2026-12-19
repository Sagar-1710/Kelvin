using System.Diagnostics;
using System.IO;

namespace Kelvin.Core;

/// <summary>
/// Registers Kelvin as a logon task with the highest privileges. Hardware
/// access needs administrator rights, so a plain Run-key entry is not enough.
/// </summary>
public static class AutoStartService
{
    public const string TaskName = "Kelvin";

    public static bool TrySetEnabled(bool enabled, out string message)
    {
        message = string.Empty;
        try
        {
            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    message = "Executable path not found.";
                    return false;
                }

                var result = Run("/Create", "/TN", TaskName, "/TR", $"\"{exe}\" --autostart",
                    "/SC", "ONLOGON", "/RL", "HIGHEST", "/F");
                if (result.ExitCode == 0)
                    return true;

                message = FirstLine(result.Error, result.Output, $"schtasks exit code {result.ExitCode}");
                return false;
            }
            else
            {
                var query = Run("/Query", "/TN", TaskName);
                if (query.ExitCode != 0)
                    return true; // No task to remove.

                var result = Run("/Delete", "/TN", TaskName, "/F");
                if (result.ExitCode == 0)
                    return true;

                message = FirstLine(result.Error, result.Output, $"schtasks exit code {result.ExitCode}");
                return false;
            }
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        using Process? process = Process.Start(start);
        if (process is null)
            return (-1, string.Empty, "Could not start schtasks.exe.");

        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(20000))
        {
            try { process.Kill(true); } catch { }
            return (-1, output, "schtasks.exe timed out.");
        }

        return (process.ExitCode, output, error);
    }

    private static string FirstLine(string error, string output, string fallback)
    {
        string text = string.IsNullOrWhiteSpace(error) ? output : error;
        string? line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return string.IsNullOrWhiteSpace(line) ? fallback : line;
    }
}
