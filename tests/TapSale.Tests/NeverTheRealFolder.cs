using System.Runtime.CompilerServices;
using TapSale.Core.Infrastructure;

namespace TapSale.Tests;

/// <summary>Before any test runs: a test without a world of its own (TestData) still never reads or writes the data folder of the person at this computer.</summary>
internal static class NeverTheRealFolder
{
    public static string Folder { get; } = Path.Combine(Path.GetTempPath(), "tapsale-tests", $"process-{Environment.ProcessId}");

    [ModuleInitializer]
    internal static void Use() => Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, Folder);
}
