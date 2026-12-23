using System.Runtime.CompilerServices;
using Windowly.Core;

namespace Windowly.Core.Tests;

internal static class TestSetup
{
    /// <summary>Keeps anything the tests log out of the user's real data folder.</summary>
    [ModuleInitializer]
    internal static void UseSeparateDataFolder() =>
        Environment.SetEnvironmentVariable(AppPaths.DataDirVariable, Path.Combine(Path.GetTempPath(), "windowly-tests-data"));
}
