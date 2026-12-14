using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Deducer.Core.Archives;
using Deducer.Core.Config;

namespace Deducer.Core.Security;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KeyProviderKind
{
    Environment,
    Settings,
    ConfigFile,
    SecureStore,
    KeyBundleFile,
    AuthorizedHttpApi,
    ExecutableStaticAnalysis,
    Custom,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KeyProviderRunStatus
{
    AVAILABLE,
    NOT_CONFIGURED,
    UNAVAILABLE,
    ERROR,
}

public sealed record KeyProviderReport(
    string ProviderId,
    string DisplayName,
    KeyProviderKind Kind,
    string AuthorizationScope,
    KeyProviderRunStatus Status,
    string SourceFingerprint,
    int CandidatesDiscovered,
    int IssuesCount,
    string? Message,
    DateTimeOffset CheckedAt,
    KeyOriginKind Origin = KeyOriginKind.CONFIG_IMPORTED);

public sealed record KeyProviderDiscoveryOutput(
    IReadOnlyList<KeyCandidate> Candidates,
    IReadOnlyList<KeyDiscoveryIssue> Issues,
    KeyProviderReport Report,
    IReadOnlyList<PeBinaryInspection>? ExecutableInspections = null);

public interface IKeyProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    KeyProviderKind Kind { get; }
    string AuthorizationScope { get; }
    string ComputeFingerprint();
    Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default);
}

public static class KeyProviderRegistry
{
    public static IReadOnlyList<IKeyProvider> BuildDefaultProviders(
        string root,
        DeducerSettings settings,
        SecureKeyStore store,
        Func<string, string?>? env = null,
        HttpMessageHandler? httpHandler = null)
    {
        var fullRoot = Path.GetFullPath(root);
        var readEnv = env ?? Environment.GetEnvironmentVariable;
        var list = new List<IKeyProvider>
        {
            new EnvironmentKeyProvider(readEnv),
            new SettingsPrimaryKeyProvider(fullRoot, settings),
            new KeyFromConfigProvider(settings),
            new SecureKeyStoreProvider(store),
            new LocalKeyBundlesProvider(fullRoot),
        };

        var providersConfig = Path.Combine(fullRoot, "config", "providers.json");
        list.AddRange(ConfiguredHttpKeyProvider.LoadFromConfig(providersConfig, readEnv, httpHandler));
        // The key page named in settings (key_endpoint). Nothing is sent but the request itself; what comes back is only
        // candidates, and the scan keeps those that open a container of the selected game.
        if (!string.IsNullOrWhiteSpace(settings.KeyEndpoint))
            list.Add(new ConfiguredHttpKeyProvider(new HttpKeyProviderSpec("settings-key-endpoint", "Key page (settings: key_endpoint)", settings.KeyEndpoint,
                AuthorizationScope: "A key page the user set in settings (key_endpoint); keys are used only when they open the selected game's containers",
                TimeoutSeconds: 20, MaxRetries: 1), readEnv, httpHandler));
        if (!string.IsNullOrWhiteSpace(settings.GameDir))
            list.Add(new ExecutableStaticKeyProvider(settings.GameDir));
        return list;
    }

    internal static string HashText(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    internal static string HashFileMetadataAndContent(string path)
    {
        if (!File.Exists(path)) return "missing";
        try
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(fs))[..16];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"unreadable:{e.GetType().Name}";
        }
    }
}

public sealed class EnvironmentKeyProvider(Func<string, string?> env) : IKeyProvider
{
    public string ProviderId => "env";
    public string DisplayName => "Environment (DEDUCER_AES_KEY / DEDUCER_KEYS_FILE)";
    public KeyProviderKind Kind => KeyProviderKind.Environment;
    public string AuthorizationScope => "Explicit user environment variables";

    public string ComputeFingerprint()
    {
        var k = env("DEDUCER_AES_KEY") ?? "";
        var f = env("DEDUCER_KEYS_FILE") ?? "";
        var fileHash = string.IsNullOrWhiteSpace(f) ? "none" : KeyProviderRegistry.HashFileMetadataAndContent(f);
        return KeyProviderRegistry.HashText($"k:{KeyProviderRegistry.HashText(k)}|f:{f}|{fileHash}");
    }

    public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var candidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();
        var envKey = env("DEDUCER_AES_KEY");
        var envFile = env("DEDUCER_KEYS_FILE");

        if (string.IsNullOrWhiteSpace(envKey) && string.IsNullOrWhiteSpace(envFile))
        {
            return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.NOT_CONFIGURED,
                ComputeFingerprint(), 0, 0, "Environment variables not set.", DateTimeOffset.UtcNow, KeyOriginKind.CONFIG_IMPORTED)));
        }

        if (!string.IsNullOrWhiteSpace(envKey))
        {
            if (KeyDiscoveryService.TryParseKeyMaterial(envKey, out var k) && k != null)
                candidates.Add(new KeyCandidate(KeyGuidHelper.ZeroGuidHex, "Environment (DEDUCER_AES_KEY)", k, origin: KeyOriginKind.CONFIG_IMPORTED));
            else
                issues.Add(new KeyDiscoveryIssue("Environment", KeyStatus.KEY_INVALID, "DEDUCER_AES_KEY is not a valid 64-hex or 32-byte Base64 AES key."));
        }

        if (!string.IsNullOrWhiteSpace(envFile))
        {
            if (File.Exists(envFile))
                KeyDiscoveryService.ReadKeyFile(envFile, $"Environment File ({Path.GetFileName(envFile)})", candidates, issues);
            else
                issues.Add(new KeyDiscoveryIssue("Environment", KeyStatus.KEY_SOURCE_UNAVAILABLE, $"DEDUCER_KEYS_FILE not found: {envFile}"));
        }

        var status = issues.Any(i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE) ? KeyProviderRunStatus.UNAVAILABLE
            : issues.Count > 0 && candidates.Count == 0 ? KeyProviderRunStatus.ERROR
            : KeyProviderRunStatus.AVAILABLE;

        return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
            ProviderId, DisplayName, Kind, AuthorizationScope, status,
            ComputeFingerprint(), candidates.Count, issues.Count,
            candidates.Count > 0 ? $"Discovered {candidates.Count} candidate(s)." : issues.FirstOrDefault()?.Message,
            DateTimeOffset.UtcNow, KeyOriginKind.CONFIG_IMPORTED)));
    }
}

public sealed class SettingsPrimaryKeyProvider(string root, DeducerSettings settings) : IKeyProvider
{
    public string ProviderId => "settings-primary";
    public string DisplayName => "Settings (config/settings.json)";
    public KeyProviderKind Kind => KeyProviderKind.Settings;
    public string AuthorizationScope => "User-configured config/settings.json aes_key";

    public string ComputeFingerprint()
    {
        var settingsPath = Path.Combine(root, "config", "settings.json");
        var keyFp = settings.KeyOrNull is { } k ? KeyProviderRegistry.HashText(k.Reveal()) : "none";
        return $"{KeyProviderRegistry.HashFileMetadataAndContent(settingsPath)}:{keyFp}";
    }

    public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var candidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();
        if (settings.KeyOrNull is { } cfgKey)
            candidates.Add(new KeyCandidate(KeyGuidHelper.ZeroGuidHex, "Settings (config/settings.json)", cfgKey, origin: KeyOriginKind.CONFIG_IMPORTED));

        var status = candidates.Count > 0 ? KeyProviderRunStatus.AVAILABLE : KeyProviderRunStatus.NOT_CONFIGURED;
        return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
            ProviderId, DisplayName, Kind, AuthorizationScope, status,
            ComputeFingerprint(), candidates.Count, 0,
            candidates.Count > 0 ? "Primary key candidate loaded from settings." : "No aes_key or key_from primary key active.",
            DateTimeOffset.UtcNow, KeyOriginKind.CONFIG_IMPORTED)));
    }
}

public sealed class KeyFromConfigProvider(DeducerSettings settings) : IKeyProvider
{
    public string ProviderId => "key-from";
    public string DisplayName => "KeyFrom JSON";
    public KeyProviderKind Kind => KeyProviderKind.ConfigFile;
    public string AuthorizationScope => "User-referenced key_from JSON configuration";

    public string ComputeFingerprint() =>
        string.IsNullOrWhiteSpace(settings.KeyFromPath)
            ? "not-configured"
            : KeyProviderRegistry.HashFileMetadataAndContent(settings.KeyFromPath);

    public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var candidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();
        if (string.IsNullOrWhiteSpace(settings.KeyFromPath))
        {
            return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.NOT_CONFIGURED,
                ComputeFingerprint(), 0, 0, "key_from is not configured.", DateTimeOffset.UtcNow)));
        }

        KeyDiscoveryService.ReadKeyFromFile(settings.KeyFromPath, "KeyFrom JSON", candidates, issues);
        var status = issues.Any(i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE) ? KeyProviderRunStatus.UNAVAILABLE
            : issues.Count > 0 && candidates.Count == 0 ? KeyProviderRunStatus.ERROR
            : KeyProviderRunStatus.AVAILABLE;

        return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
            ProviderId, DisplayName, Kind, AuthorizationScope, status,
            ComputeFingerprint(), candidates.Count, issues.Count,
            candidates.Count > 0 ? $"Loaded {candidates.Count} candidate(s) from key_from." : issues.FirstOrDefault()?.Message,
            DateTimeOffset.UtcNow)));
    }
}

public sealed class SecureKeyStoreProvider(SecureKeyStore store) : IKeyProvider
{
    public string ProviderId => "dpapi-keystore";
    public string DisplayName => "Windows DPAPI Keystore";
    public KeyProviderKind Kind => KeyProviderKind.SecureStore;
    public string AuthorizationScope => "User-imported encrypted local keystore (%LOCALAPPDATA%\\Deducer\\keystore.dpapi)";

    public string ComputeFingerprint() => KeyProviderRegistry.HashFileMetadataAndContent(store.StorePath);

    public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var issues = new List<KeyDiscoveryIssue>();
        var candidates = store.Load(issues).ToList();
        var status = !File.Exists(store.StorePath) ? KeyProviderRunStatus.NOT_CONFIGURED
            : issues.Any(i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE) ? KeyProviderRunStatus.UNAVAILABLE
            : candidates.Count > 0 || issues.Count == 0 ? KeyProviderRunStatus.AVAILABLE
            : KeyProviderRunStatus.ERROR;

        return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
            ProviderId, DisplayName, Kind, AuthorizationScope, status,
            ComputeFingerprint(), candidates.Count, issues.Count,
            candidates.Count > 0 ? $"Loaded {candidates.Count} encrypted key mapping(s)." : (issues.FirstOrDefault()?.Message ?? "No entries stored."),
            DateTimeOffset.UtcNow, KeyOriginKind.MANUALLY_PROVIDED)));
    }
}

public sealed class LocalKeyBundlesProvider(string root) : IKeyProvider
{
    private static readonly string[] Extensions = [".json", ".txt", ".tsv", ".csv"];

    public string ProviderId => "local-key-bundles";
    public string DisplayName => "Local Key Bundles (config/keys.json & config/keys/)";
    public KeyProviderKind Kind => KeyProviderKind.KeyBundleFile;
    public string AuthorizationScope => "User-supplied authorized key bundle files in config/";

    private IReadOnlyList<(string Path, string Label)> LocateFiles()
    {
        var list = new List<(string, string)>();
        var mainFile = Path.Combine(root, "config", "keys.json");
        if (File.Exists(mainFile))
            list.Add((mainFile, "Authorized Key File (config/keys.json)"));

        var bundleDir = Path.Combine(root, "config", "keys");
        if (Directory.Exists(bundleDir))
        {
            foreach (var file in Directory.EnumerateFiles(bundleDir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                list.Add((file, $"Key Bundle (config/keys/{Path.GetFileName(file)})"));
            }
        }
        return list;
    }

    public string ComputeFingerprint()
    {
        var files = LocateFiles();
        if (files.Count == 0) return "none";
        var sb = new StringBuilder();
        foreach (var (path, _) in files)
            sb.Append(Path.GetFileName(path)).Append('=').Append(KeyProviderRegistry.HashFileMetadataAndContent(path)).Append(';');
        return KeyProviderRegistry.HashText(sb.ToString());
    }

    public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var files = LocateFiles();
        var candidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();

        if (files.Count == 0)
        {
            return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.NOT_CONFIGURED,
                ComputeFingerprint(), 0, 0, "No local key bundle files present.", DateTimeOffset.UtcNow)));
        }

        foreach (var (path, label) in files)
        {
            ct.ThrowIfCancellationRequested();
            KeyDiscoveryService.ReadKeyFile(path, label, candidates, issues);
        }

        var status = issues.Any(i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE) ? KeyProviderRunStatus.UNAVAILABLE
            : issues.Count > 0 && candidates.Count == 0 ? KeyProviderRunStatus.ERROR
            : KeyProviderRunStatus.AVAILABLE;

        return Task.FromResult(new KeyProviderDiscoveryOutput(candidates, issues, new KeyProviderReport(
            ProviderId, DisplayName, Kind, AuthorizationScope, status,
            ComputeFingerprint(), candidates.Count, issues.Count,
            candidates.Count > 0 ? $"Loaded {candidates.Count} candidate(s) from {files.Count} file(s)." : issues.FirstOrDefault()?.Message,
            DateTimeOffset.UtcNow)));
    }
}

public sealed record HttpKeyProviderSpec(
    string Id,
    string Name,
    string Endpoint,
    bool Enabled = true,
    string AuthType = "none",
    string? HeaderName = null,
    string? TokenEnvVar = null,
    string? TokenEndpoint = null,
    string? ClientId = null,
    string? ClientSecretEnvVar = null,
    string? Scope = null,
    string? AuthorizationScope = null,
    int TimeoutSeconds = 15,
    int MaxRetries = 2,
    int MaxPages = 20,
    string PageParam = "page",
    string CursorParam = "cursor");

/// <summary>
/// Configurable adapter for an explicitly owner-authorized, documented HTTP key service.
/// Never active unless configured by the user in <c>config/providers.json</c>; never guesses endpoints.
/// </summary>
public sealed class ConfiguredHttpKeyProvider : IKeyProvider
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private readonly HttpKeyProviderSpec _spec;
    private readonly Func<string, string?> _env;
    private readonly HttpMessageHandler? _handler;

    public ConfiguredHttpKeyProvider(HttpKeyProviderSpec spec, Func<string, string?>? env = null, HttpMessageHandler? handler = null)
    {
        _spec = spec;
        _env = env ?? Environment.GetEnvironmentVariable;
        _handler = handler;
    }

    public string ProviderId => $"http:{_spec.Id}";
    public string DisplayName => _spec.Name;
    public KeyProviderKind Kind => KeyProviderKind.AuthorizedHttpApi;
    public string AuthorizationScope => _spec.AuthorizationScope ?? "Explicitly user-configured authorized key endpoint";

    public string ComputeFingerprint() =>
        KeyProviderRegistry.HashText($"{_spec.Id}|{_spec.Endpoint}|{_spec.Enabled}|{_spec.AuthType}|{_spec.TokenEnvVar}");

    public static IReadOnlyList<IKeyProvider> LoadFromConfig(string path, Func<string, string?> env, HttpMessageHandler? handler = null)
    {
        if (!File.Exists(path)) return [];
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), null, Lenient);
            JsonArray? arr = node as JsonArray ?? (node as JsonObject)?["providers"] as JsonArray;
            if (arr == null) return [];
            var list = new List<IKeyProvider>();
            var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
            foreach (var item in arr)
            {
                if (item == null) continue;
                var spec = item.Deserialize<HttpKeyProviderSpec>(opts);
                if (spec == null || string.IsNullOrWhiteSpace(spec.Id) || string.IsNullOrWhiteSpace(spec.Endpoint)) continue;
                list.Add(new ConfiguredHttpKeyProvider(spec, env, handler));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [new InvalidProviderConfigPlaceholder("providers.json", $"Cannot parse config/providers.json: {SecretRedactor.Redact(e.Message)}")];
        }
    }

    public async Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        if (!_spec.Enabled)
        {
            return new KeyProviderDiscoveryOutput([], [], new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.NOT_CONFIGURED,
                ComputeFingerprint(), 0, 0, "Provider is disabled in config/providers.json.", DateTimeOffset.UtcNow, KeyOriginKind.AUTHORIZED_PROVIDER));
        }

        if (!Uri.TryCreate(_spec.Endpoint, UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("https" or "http"))
        {
            var err = $"Invalid authorized provider URL configured for '{DisplayName}'.";
            return new KeyProviderDiscoveryOutput([], [new KeyDiscoveryIssue(DisplayName, KeyStatus.KEY_SOURCE_UNAVAILABLE, err)],
                new KeyProviderReport(ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.ERROR,
                    ComputeFingerprint(), 0, 1, err, DateTimeOffset.UtcNow, KeyOriginKind.AUTHORIZED_PROVIDER));
        }

        using var client = _handler != null ? new HttpClient(_handler, disposeHandler: false) : new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_spec.TimeoutSeconds, 1, 120));

        var candidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();
        string? bearerToken = null;
        string? apiKey = null;

        try
        {
            if (_spec.AuthType.Equals("oauth2_client_credentials", StringComparison.OrdinalIgnoreCase))
            {
                bearerToken = await FetchOAuthTokenAsync(client, ct);
            }
            else if (_spec.AuthType.Equals("bearer", StringComparison.OrdinalIgnoreCase))
            {
                bearerToken = !string.IsNullOrWhiteSpace(_spec.TokenEnvVar) ? _env(_spec.TokenEnvVar) : null;
                if (string.IsNullOrWhiteSpace(bearerToken))
                    throw new InvalidOperationException($"Missing required bearer token environment variable '{_spec.TokenEnvVar}'.");
            }
            else if (_spec.AuthType.Equals("api_key", StringComparison.OrdinalIgnoreCase))
            {
                apiKey = !string.IsNullOrWhiteSpace(_spec.TokenEnvVar) ? _env(_spec.TokenEnvVar) : null;
                if (string.IsNullOrWhiteSpace(apiKey))
                    throw new InvalidOperationException($"Missing required API key environment variable '{_spec.TokenEnvVar}'.");
            }

            string? cursor = null;
            var page = 1;
            var seenPages = 0;
            while (seenPages < Math.Clamp(_spec.MaxPages, 1, 200))
            {
                ct.ThrowIfCancellationRequested();
                seenPages++;
                var url = BuildPageUri(baseUri, page, cursor);
                var jsonText = await SendWithRetryAsync(client, url, bearerToken, apiKey, ct);
                var parsedObj = JsonNode.Parse(jsonText, null, Lenient);
                var parseErrors = new List<string>();
                if (parsedObj is JsonObject obj)
                {
                    KeyDiscoveryService.ExtractJsonKeys(obj, DisplayName, candidates, parseErrors);
                    cursor = obj["nextCursor"]?.GetValue<string>() ?? obj["next_cursor"]?.GetValue<string>();
                    var hasMore = obj["hasMore"]?.GetValue<bool>() ?? obj["has_more"]?.GetValue<bool>() ?? false;
                    foreach (var err in parseErrors)
                        issues.Add(new KeyDiscoveryIssue(DisplayName, KeyStatus.KEY_INVALID, SecretRedactor.Redact(err)));
                    if (!string.IsNullOrWhiteSpace(cursor)) { page++; continue; }
                    if (hasMore) { page++; continue; }
                    break;
                }
                if (parsedObj is JsonArray arr)
                {
                    candidates.AddRange(KeyDiscoveryService.ParseContent(null, arr.ToJsonString(), DisplayName, parseErrors));
                    foreach (var err in parseErrors)
                        issues.Add(new KeyDiscoveryIssue(DisplayName, KeyStatus.KEY_INVALID, SecretRedactor.Redact(err)));
                    break;
                }
                issues.Add(new KeyDiscoveryIssue(DisplayName, KeyStatus.KEY_SOURCE_UNAVAILABLE, "Provider response was not a JSON object or array."));
                break;
            }

            var persistable = candidates.Select(c => new KeyCandidate(c.GuidHex, c.SourceName, c.Key, c.AddedAt, c.FromSecureStore, c.ProvenanceSources, persistToStoreIfValidated: true, origin: KeyOriginKind.AUTHORIZED_PROVIDER, provenanceDetail: $"HTTP Provider: {DisplayName}")).ToArray();
            var status = issues.Any(i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE) ? KeyProviderRunStatus.UNAVAILABLE : KeyProviderRunStatus.AVAILABLE;
            return new KeyProviderDiscoveryOutput(persistable, issues, new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, status,
                ComputeFingerprint(), persistable.Length, issues.Count,
                $"Retrieved {persistable.Length} candidate(s) across {seenPages} page(s).", DateTimeOffset.UtcNow, KeyOriginKind.AUTHORIZED_PROVIDER));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            var secrets = candidates.Select(c => c.Key).ToArray();
            var safe = SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", secrets);
            issues.Add(new KeyDiscoveryIssue(DisplayName, KeyStatus.KEY_SOURCE_UNAVAILABLE, safe));
            return new KeyProviderDiscoveryOutput([], issues, new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.UNAVAILABLE,
                ComputeFingerprint(), 0, issues.Count, safe, DateTimeOffset.UtcNow, KeyOriginKind.AUTHORIZED_PROVIDER));
        }
    }

    private async Task<string> FetchOAuthTokenAsync(HttpClient client, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_spec.TokenEndpoint) || !Uri.TryCreate(_spec.TokenEndpoint, UriKind.Absolute, out var tokenUri))
            throw new InvalidOperationException("OAuth2 tokenEndpoint is missing or invalid.");
        var secret = !string.IsNullOrWhiteSpace(_spec.ClientSecretEnvVar) ? _env(_spec.ClientSecretEnvVar) : null;
        if (string.IsNullOrWhiteSpace(_spec.ClientId) || string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("OAuth2 clientId or clientSecret environment variable is not set.");

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _spec.ClientId,
            ["client_secret"] = secret,
        };
        if (!string.IsNullOrWhiteSpace(_spec.Scope))
            form["scope"] = _spec.Scope;

        using var resp = await client.PostAsync(tokenUri, new FormUrlEncodedContent(form), ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        var obj = JsonNode.Parse(body, null, Lenient) as JsonObject;
        var token = obj?["access_token"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("OAuth2 token response omitted access_token.");
        return token;
    }

    private async Task<string> SendWithRetryAsync(HttpClient client, Uri uri, string? bearer, string? apiKey, CancellationToken ct)
    {
        var maxRetries = Math.Clamp(_spec.MaxRetries, 0, 5);
        Exception? lastErr = null;
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrWhiteSpace(bearer))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            else if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.TryAddWithoutValidation(string.IsNullOrWhiteSpace(_spec.HeaderName) ? "X-API-Key" : _spec.HeaderName, apiKey);

            try
            {
                using var resp = await client.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                    return await resp.Content.ReadAsStringAsync(ct);

                var transient = resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout;
                if (!transient || attempt == maxRetries)
                    throw new HttpRequestException($"Provider returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

                var delay = resp.Headers.RetryAfter?.Delta is { } ra && ra > TimeSpan.Zero && ra <= TimeSpan.FromSeconds(10)
                    ? ra
                    : TimeSpan.FromMilliseconds(200 * (attempt + 1));
                await Task.Delay(delay, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested && attempt < maxRetries)
            {
                lastErr = e;
                await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), ct);
            }
        }
        throw lastErr ?? new HttpRequestException("Provider request failed.");
    }

    private Uri BuildPageUri(Uri baseUri, int page, string? cursor)
    {
        if (page == 1 && string.IsNullOrWhiteSpace(cursor)) return baseUri;
        var sep = string.IsNullOrEmpty(baseUri.Query) ? "?" : "&";
        var q = !string.IsNullOrWhiteSpace(cursor)
            ? $"{Uri.EscapeDataString(_spec.CursorParam)}={Uri.EscapeDataString(cursor)}"
            : $"{Uri.EscapeDataString(_spec.PageParam)}={page}";
        return new Uri(baseUri.AbsoluteUri + sep + q);
    }

    private sealed class InvalidProviderConfigPlaceholder(string name, string message) : IKeyProvider
    {
        public string ProviderId => "http-config-error";
        public string DisplayName => name;
        public KeyProviderKind Kind => KeyProviderKind.AuthorizedHttpApi;
        public string AuthorizationScope => "config/providers.json";
        public string ComputeFingerprint() => "invalid-config";
        public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default) =>
            Task.FromResult(new KeyProviderDiscoveryOutput(
                [],
                [new KeyDiscoveryIssue(name, KeyStatus.KEY_SOURCE_UNAVAILABLE, message)],
                new KeyProviderReport(ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.ERROR, "invalid-config", 0, 1, message, DateTimeOffset.UtcNow)));
    }
}
