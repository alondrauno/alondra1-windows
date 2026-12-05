using HeyGenda.Core.Cloud.Discovery;

namespace HeyGenda.Core;

/// <summary>
/// The environment this build belongs to, fixed at compile time (spec v1.1 §8.2, §10.3). A dev build
/// (<c>-p:HeyGendaEnvironment=dev</c>, constant HEYGENDA_DEV) has its own installer identity, data folder, DPAPI entropy
/// and window badge, talks only to dev endpoints and trusts only dev discovery keys; a prod build never names a dev
/// host. Native clients contain public configuration only.
/// </summary>
public static class BuildEnvironment
{
#if HEYGENDA_DEV
    public const string Name = "dev";

    public const string DisplayName = "Hey Genda Dev";
    /// <summary>Folder below %LOCALAPPDATA%: dev data never mixes with an installed prod app.</summary>
    public const string DataFolder = "alondra1-dev";
    public const string ApiOrigin = "https://api.alondra1.dev";
    /// <summary>The public website (plans, help) of this environment.</summary>
    public const string WebsiteOrigin = "https://alondra1.dev";
    public static readonly Uri[] DiscoveryUrls =
        [new("https://config.alondra1.dev/manifest.json"), new("https://config2.alondra1.dev/manifest.json")];
    /// <summary>Public keys of the dev discovery signer (heygenda-infra discovery/trust/dev.json).</summary>
    private const string TrustJson = """{"keys":[{"key_id":"dev-2026-1","environment":"dev","public_key":"9866fABqc4F5q2wLZ2WgMZ0KF5AUZwXepQo5KYqGCSw="}]}""";
#else
    public const string Name = "prod";

    public const string DisplayName = "Hey Genda";
    public const string DataFolder = "heygenda";
    public const string ApiOrigin = "https://api.heygenda.com";
    /// <summary>The public website (plans, help) of this environment.</summary>
    public const string WebsiteOrigin = "https://heygenda.com";
    public static readonly Uri[] DiscoveryUrls =
        [new("https://config.heygenda.com/manifest.json"), new("https://config2.heygenda.com/manifest.json")];
    /// <summary>Public keys of the prod discovery signer (heygenda-infra discovery/trust/prod.json). Empty until created.</summary>
    private const string TrustJson = """{"keys": []}""";
#endif

    public static bool IsDev => Name == "dev";

    /// <summary>The bundled endpoint list used before any manifest was verified. It expires: an old build that never
    /// reached discovery stops authorising this route rather than trusting it forever.</summary>
    public static readonly DateTimeOffset BootstrapValidUntil = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<DiscoveryEndpoint> BootstrapEndpoints { get; } =
        [new DiscoveryEndpoint("bootstrap", new Uri(ApiOrigin + "/"), "eu1", 0)];

    public static IReadOnlyList<TrustedKey> TrustedKeys { get; } = DiscoveryManifest.ParseTrust(TrustJson);

    /// <summary>
    /// Whether a manually configured cloud address may be used by this build: loopback for local development, otherwise
    /// only hosts of this build's environment (a dev build cannot reach prod and the reverse).
    /// </summary>
    public static bool AllowsCloudAddress(Uri address)
    {
        if (address.IsLoopback)
            return true;
        if (address.Scheme != Uri.UriSchemeHttps)
            return false;
        var host = address.Host.ToLowerInvariant();
        var isDevHost = host is "heygenda.dev" or "alondra1.dev" || host.EndsWith(".heygenda.dev", StringComparison.Ordinal) || host.EndsWith(".alondra1.dev", StringComparison.Ordinal);
        var isProdHost = !isDevHost && (host == "heygenda.com" || host.EndsWith(".heygenda.com", StringComparison.Ordinal));
        return IsDev ? !isProdHost : !isDevHost;
    }
}
