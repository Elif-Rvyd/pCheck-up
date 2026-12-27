using System.Reflection;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Directory.Build.props içinden derlemeye yazılan internet adresleri.</summary>
internal static class BuildSetting
{
    public static string? Read(string key) =>
        typeof(BuildSetting).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}
