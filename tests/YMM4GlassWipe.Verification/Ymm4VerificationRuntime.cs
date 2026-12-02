// SPDX-License-Identifier: MPL-2.0

using System.Reflection;
using System.Runtime.Loader;

namespace YMM4GlassWipe.Verification;

internal static class Ymm4VerificationRuntime
{
    public static void Initialize(string? standaloneYmm4Directory = null)
    {
        var buildDirectory = typeof(Ymm4VerificationRuntime).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "YMM4DirPath")?.Value;
        var buildPath = buildDirectory is null ? null : NormalizeDirectory(buildDirectory);
        var argumentPath = standaloneYmm4Directory is null ? null : NormalizeDirectory(standaloneYmm4Directory);

        if (buildPath is not null && argumentPath is not null &&
            !string.Equals(buildPath, argumentPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"ビルド時のYMM4参照先「{buildPath}」と第2引数の参照先「{argumentPath}」が一致しません。");
        }

        var directory = buildPath ?? argumentPath
            ?? throw new InvalidOperationException("検証用YMM4参照先がありません。単独実行では第2引数にYMM4フォルダーを指定してください。");
        if (!File.Exists(Path.Combine(directory, "YukkuriMovieMaker.Plugin.dll")))
        {
            throw new FileNotFoundException("指定したYMM4参照先にYukkuriMovieMaker.Plugin.dllがありません。");
        }

        AssemblyLoadContext.Default.Resolving += (_, name) => Resolve(directory, name);
    }

    private static string NormalizeDirectory(string directory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    private static Assembly? Resolve(string directory, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name) || name.Name != Path.GetFileName(name.Name))
        {
            return null;
        }

        var path = Path.Combine(directory, name.Name + ".dll");
        return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
    }
}
