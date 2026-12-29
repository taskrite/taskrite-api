using System.Runtime.CompilerServices;

namespace TaskRite.TestIsolation;

internal static class IntegrationStartupGuard
{
    // Catches new SqlConnection/HttpClient paths that bypass shared fixtures.
    [ModuleInitializer]
    internal static void Initialize() => TestIsolationContract.RequireNativeSandbox();
}
