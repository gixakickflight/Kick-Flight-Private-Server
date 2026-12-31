using KickFlight.BootstrapApi.BalanceUpdates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>
/// The only way tests start the server: each host gets its own balance store. The default one is under the content
/// root, which most hosts share, and parallel startup diffs would then write the same files.
/// </summary>
internal static class TestHosts
{
    private static readonly string Stores = Directory.CreateTempSubdirectory("kf-test-balance-").FullName;

    static TestHosts() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        try
        {
            Directory.Delete(Stores, recursive: true);
        }
        catch (IOException)
        {
        }
    };

    public static WebApplicationFactory<Program> New() => new WebApplicationFactory<Program>().WithWebHostBuilder(
        builder => builder.UseSetting(BalanceUpdatesAdmin.StoreDirKey, Path.Combine(Stores, Guid.NewGuid().ToString("N"))));
}
