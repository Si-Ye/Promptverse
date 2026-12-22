using System.IO;

namespace Cotabby.App.Settings;

/// <summary>Fine adjustments in DIPs, applied only to inline text. Zero keeps automatic alignment.</summary>
public readonly record struct GhostAlignment(double X, double Y, double Size)
{
    public const double OffsetLimit = 12;
    public const double SizeLimit = 6;

    public GhostAlignment Normalized() => new(Limit(X, OffsetLimit), Limit(Y, OffsetLimit), Limit(Size, SizeLimit));

    private static double Limit(double value, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, -max, max) : 0;

    public static string? ProcessKey(string name)
    {
        name = name.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4].TrimEnd();
        return name is "" or "." or ".." || name.Length > 255 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? null : name;
    }
}
