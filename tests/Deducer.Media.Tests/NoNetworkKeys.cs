using System.Runtime.CompilerServices;

namespace Deducer.Media.Tests;

/// <summary>Tests never ask the default online key page for keys: it would add candidates and make results depend on the network.</summary>
internal static class NoNetworkKeys
{
    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("DEDUCER_NO_DEFAULT_KEY_ENDPOINT", "1");
}
