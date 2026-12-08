using System.Reflection;

namespace Lumina;

internal static class GitBuildInfo
{
    public const string Version = "1.1.0";

    public static string CommitHash { get; } = ResolveCommitHash();

    public static string FullVersion => $"{Version} (build {CommitHash})";

    private static string ResolveCommitHash()
    {
        var attr = typeof(GitBuildInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(attr))
        {
            int plusIdx = attr.IndexOf('+');
            if (plusIdx >= 0 && plusIdx + 1 < attr.Length)
            {
                string raw = attr[(plusIdx + 1)..].Trim();
                return raw.Length > 7 ? raw[..7] : raw;
            }
        }

        return "dev";
    }
}
