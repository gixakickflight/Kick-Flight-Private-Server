using System.Runtime.CompilerServices;

namespace KickFlight.BootstrapApi.Tests;

internal static class TestHostDefaults
{
    // Every test host would watch its appsettings files, one inotify instance each; the suite builds more hosts than the
    // usual per-user limit (128) holds, and unrelated tests then fail at random. Nothing here edits configuration.
    [ModuleInitializer]
    internal static void Apply() => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
