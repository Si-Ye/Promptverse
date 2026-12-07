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
            directory = CanonicalDirectory(value);
            if (directory == Path.GetPathRoot(directory))
                throw new ArgumentException("--data-dir must be a dedicated directory, not a drive root.");
            foreach (var folder in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
            {
                string reserved = CanonicalDirectory(Path.Combine(Environment.GetFolderPath(folder), "Cotabby"));
                if (Contains(directory, reserved) || Contains(reserved, directory))
                    throw new ArgumentException("--data-dir must not overlap the default Cotabby data, model, or log directories.");
            }
        }
        if (quit && directory is null) throw new ArgumentException("--quit requires an explicit --data-dir.");
        return new(directory, quit);
    }

    private static bool Contains(string parent, string child) =>
        parent.Equals(child, StringComparison.OrdinalIgnoreCase)
        || child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string CanonicalDirectory(string value)
    {
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException("--data-dir requires a regular absolute directory path.");
        string full = Path.GetFullPath(value);
        string root = Path.GetPathRoot(full)!;
        string current = root;
        try
        {
            foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.TrimEnd(' ', '.');
                if (name.Length == 0) throw new ArgumentException("--data-dir contains an invalid directory component.");
                current = Path.Combine(current, name);
                // Resolve existing junction/symlink prefixes using metadata only. Never open settings,
                // enumerate a directory, create a profile, or read any of its contents here.
                var info = new DirectoryInfo(current);
                if (info.Exists && info.LinkTarget is not null)
                    current = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                        ?? throw new ArgumentException("--data-dir contains an unresolved directory link.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException("--data-dir directory metadata could not be resolved.", ex);
        }
        return Path.TrimEndingDirectorySeparator(current);
    }
}
