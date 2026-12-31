namespace NetEvolve.Understudy.Runtime;

using System;

/// <summary>Paths reserved by the mock on every port.</summary>
public static class MockPaths
{
    /// <summary>Prefix that no API definition may use.</summary>
    public const string ReservedPrefix = "/_mock";

    /// <summary>Checks whether <paramref name="path"/> lies below <see cref="ReservedPrefix"/>.</summary>
    /// <param name="path">Absolute request or route path.</param>
    /// <returns><see langword="true"/> if the path is reserved.</returns>
    public static bool IsReserved(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Equals(ReservedPrefix, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(ReservedPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }
}
