using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Cotabby.App.Hosting;

/// <summary>An explicit profile is a complete data boundary; invalid arguments never fall back.</summary>
internal sealed record LaunchProfile(string? DataDirectory, bool QuitRequested = false)
{
    private const string DefaultMutex = "Local\\Cotabby.SingleInstance.{6f3b1d44-2c1b-4d0f-8c3d-2a1f1f7b1b2a}";

    public string LogPath => DataDirectory is null ? AppHost.LogPath : Path.Combine(DataDirectory, "cotabby.log");
    public string? ModelsDirectory => DataDirectory is null ? null : Path.Combine(DataDirectory, "models");
    public string MutexName => DataDirectory is null ? DefaultMutex
        : "Local\\Cotabby.Profile." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DataDirectory.ToUpperInvariant())));

    public static LaunchProfile Parse(string[] args)
    {
        string? directory = null;
        bool quit = false;
        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];
            if (argument.Equals("--quit", StringComparison.OrdinalIgnoreCase)) { quit = true; continue; }
            if (!argument.Equals("--data-dir", StringComparison.OrdinalIgnoreCase)
                && !argument.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase)) continue;
            if (directory is not null) throw new ArgumentException("Specify --data-dir only once.");
            string value = argument.Contains('=') ? argument[(argument.IndexOf('=') + 1)..]
                : ++i < args.Length ? args[i] : "";
            if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
                throw new ArgumentException("--data-dir requires an absolute directory path.");
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            if (directory == Path.GetPathRoot(directory))
                throw new ArgumentException("--data-dir must be a dedicated directory, not a drive root.");
        }
        if (quit && directory is null) throw new ArgumentException("--quit requires an explicit --data-dir.");
        return new(directory, quit);
    }
}
