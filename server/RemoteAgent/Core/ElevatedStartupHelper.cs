using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace RemoteAgent.Core;

public static class ElevatedStartupHelper
{
    public const string TaskName = "RemoteControlSuiteElevated";
    private const int ErrorCancelledByUser = 1223;

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsElevatedTaskEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                return false;
            }

            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(4000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string? ErrorMessage) EnableElevatedTask(string? exePath = null)
    {
        var resolvedPath = string.IsNullOrWhiteSpace(exePath) ? Environment.ProcessPath : exePath;
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
        {
            return (false, "Executable path could not be resolved.");
        }

        // schtasks.exe expects embedded quotes around paths containing spaces
        var taskCommand = $"\\\"{resolvedPath}\\\" --tray";
        var args = $"/Create /F /SC ONLOGON /RL HIGHEST /TN \"{TaskName}\" /TR \"{taskCommand}\"";
        return RunSchtasks(args);
    }

    public static (bool Success, string? ErrorMessage) DisableElevatedTask()
    {
        var args = $"/Delete /F /TN \"{TaskName}\"";
        return RunSchtasks(args);
    }

    private static (bool Success, string? ErrorMessage) RunSchtasks(string arguments)
    {
        try
        {
            bool elevated = IsRunningAsAdmin();
            var psi = elevated
                ? new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
                : new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

            using var process = Process.Start(psi);
            if (process == null)
            {
                return (false, "Failed to launch schtasks.exe.");
            }

            string stderr = string.Empty;
            if (!psi.UseShellExecute)
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return (false, "Scheduled task command timed out.");
                }
                _ = stdoutTask.Wait(250);
                stderr = stderrTask.Wait(250) ? stderrTask.Result.Trim() : string.Empty;
            }
            else
            {
                if (!process.WaitForExit(30000))
                {
                    return (false, "Scheduled task command timed out.");
                }
            }

            if (process.ExitCode == 0)
            {
                return (true, null);
            }

            return (false, string.IsNullOrWhiteSpace(stderr)
                ? $"schtasks exited with code {process.ExitCode}."
                : stderr);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledByUser)
        {
            return (false, "UAC_CANCELLED");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
