using System.Diagnostics;

namespace TugaEdit.Core.Services;

/// <summary>Opens files in other applications, per OS.</summary>
public static class ExternalLauncher
{
    /// <param name="path">File to open.</param>
    /// <param name="app">App to use; null = system default for that file type.</param>
    public static void Open(string path, string? app = null)
    {
        var psi = BuildStartInfo(path, app);
        using var _ = Process.Start(psi);
    }

    internal static ProcessStartInfo BuildStartInfo(string path, string? app)
    {
        if (OperatingSystem.IsWindows())
        {
            return app is null
                ? new ProcessStartInfo(path) { UseShellExecute = true }
                : WithArgs(app, path);
        }

        if (OperatingSystem.IsMacOS())
        {
            if (app is null) return WithArgs("open", path);
            if (app.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || Directory.Exists(app))
                return WithArgs("open", "-a", app, path);
            return WithArgs(app, path);
        }

        // Linux / other Unix
        return app is null ? WithArgs("xdg-open", path) : WithArgs(app, path);
    }

    private static ProcessStartInfo WithArgs(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo(fileName) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }
}
