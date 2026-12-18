// Copyright (c) Redis, Inc.

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redis.Iris.IntentRouter;

/// <summary>A router-scoped HTTP client for matching and intent authoring.</summary>
/// <remarks>The caller owns HttpClient and must disable redirects and cookies. No automatic retries are performed.</remarks>
public sealed class RedisIntentRouterClient : IRedisIntentRouterClient
{
    /// <summary>Activity source name. Spans omit query text, targets, examples, credentials, and response bodies.</summary>
    public const string ActivitySourceName = "Redis.Iris.IntentRouter";
    private static readonly ActivitySource ActivitySource = new(ActivitySourceName);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly string _path;
    private readonly IIntentRouterCredentialProvider _credentials;

    /// <summary>Creates a client over a caller-owned HTTP transport.</summary>
    public RedisIntentRouterClient(HttpClient httpClient, IntentRouterClientOptions options, IIntentRouterCredentialProvider credentials)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentials);
        _http = httpClient;
        _baseUri = options.GetBaseUri();
        _path = $"iris/data/v1/intent/routers/{options.RouterId}";
        _credentials = credentials;
    }

    /// <inheritdoc />
    public Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IntentRouterValidation.Text(request.Query, 2048, nameof(request.Query));
        IntentRouterValidation.Score(request.MinScore);
        if (request.Limit is < 1) throw new ArgumentOutOfRangeException(nameof(request.Limit));
        return SendAsync<IntentMatchResult>(HttpMethod.Post, "/match", "match", request, cancellationToken,
            validate: result =>
            {
                ArgumentNullException.ThrowIfNull(result.Items);
                foreach (var item in result.Items)
                {
                    ArgumentNullException.ThrowIfNull(item);
                    IntentRouterValidation.Name(item.Name);
                    IntentRouterValidation.Score(item.Score);
                    IntentRouterValidation.Configuration(item.Description, item.Target, null, item.Metadata);
                }
            });
    }

    /// <inheritdoc />
    public Task<IntentRouterHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IntentRouterHealth>(HttpMethod.Get, "/health", "health", null, cancellationToken,
            validate: result => ArgumentNullException.ThrowIfNull(result.Checks));

    /// <inheritdoc />
    public Task<IntentRecord> GetIntentAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync<IntentRecord>(HttpMethod.Get, IntentPath(name), "intent.get", null, cancellationToken,
            validate: result => ValidateIntent(result, name));

    /// <inheritdoc />
    public Task<IntentPage<IntentRecord>> ListIntentsAsync(int limit = 50, string? cursor = null, CancellationToken cancellationToken = default) =>
        SendAsync<IntentPage<IntentRecord>>(HttpMethod.Get, "/intents" + PageQuery(limit, cursor), "intent.list", null, cancellationToken,
            validate: ValidateIntents);

    /// <inheritdoc />
    public Task<IntentRecord> UpsertIntentAsync(string name, IntentUpsertRequest request, bool createOnly = false, CancellationToken cancellationToken = default)
    {
        var path = IntentPath(name);
        ArgumentNullException.ThrowIfNull(request);
        IntentRouterValidation.Configuration(request.Description, request.Target, request.MinScore, request.Metadata);
        IntentRouterValidation.Examples(request.Examples);
        IntentRouterValidation.Revision(request.ExpectedRevision);
        if (createOnly && request.ExpectedRevision is not null) throw new ArgumentException("Create-only cannot be combined with ExpectedRevision.", nameof(createOnly));
        return SendAsync<IntentRecord>(HttpMethod.Put, path, "intent.upsert", request, cancellationToken,
            createOnly, result => ValidateIntent(result, name));
    }

    /// <inheritdoc />
    public Task<IntentRecord> UpdateIntentAsync(string name, IntentUpdateRequest request, CancellationToken cancellationToken = default)
    {
        var path = IntentPath(name);
        ArgumentNullException.ThrowIfNull(request);
        IntentRouterValidation.Configuration(request.Description.Value, request.Target.Value, request.MinScore.Value, request.Metadata.Value);
        IntentRouterValidation.Revision(request.ExpectedRevision);
        // Dictionary null values are preserved even though null POCO properties are omitted.
        var body = new Dictionary<string, object?>();
        if (request.Description.IsSpecified) body["description"] = request.Description.Value;
        if (request.Target.IsSpecified) body["target"] = request.Target.Value;
        if (request.MinScore.IsSpecified) body["minScore"] = request.MinScore.Value;
        if (request.Metadata.IsSpecified) body["metadata"] = request.Metadata.Value;
        if (body.Count == 0) throw new ArgumentException("Specify at least one configuration field.", nameof(request));
        if (request.ExpectedRevision is not null) body["expectedRevision"] = request.ExpectedRevision;
        return SendAsync<IntentRecord>(HttpMethod.Patch, path, "intent.update", body, cancellationToken,
            validate: result => ValidateIntent(result, name));
    }

    /// <inheritdoc />
    public Task<IntentPage<IntentRecord>> AddIntentsAsync(IReadOnlyList<IntentDefinition> intents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intents);
        if (intents.Count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(intents));
        var names = new HashSet<string>(StringComparer.Ordinal);
        var exampleCount = 0;
        foreach (var intent in intents)
        {
            ArgumentNullException.ThrowIfNull(intent);
            IntentRouterValidation.Name(intent.Name);
            if (!names.Add(intent.Name)) throw new ArgumentException("Bulk intent names must be unique.", nameof(intents));
            IntentRouterValidation.Configuration(intent.Description, intent.Target, intent.MinScore, intent.Metadata);
            IntentRouterValidation.Examples(intent.Examples);
            exampleCount += intent.Examples?.Count ?? 0;
        }
        if (exampleCount > 5000) throw new ArgumentException("A bulk request may contain at most 5000 examples.", nameof(intents));
        return SendAsync<IntentPage<IntentRecord>>(HttpMethod.Post, "/intents", "intent.add", new { Intents = intents }, cancellationToken,
            validate: ValidateIntents);
    }

    /// <inheritdoc />
    public Task DeleteIntentAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync<object>(HttpMethod.Delete, IntentPath(name), "intent.delete", null, cancellationToken, noContent: true);

    /// <inheritdoc />
    public Task<IntentPage<IntentExample>> AddExamplesAsync(string name, IReadOnlyList<string> examples, CancellationToken cancellationToken = default)
    {
        var path = IntentPath(name) + "/examples";
        IntentRouterValidation.Examples(examples, requireItems: true);
        return SendAsync<IntentPage<IntentExample>>(HttpMethod.Post, path, "example.add", new { Examples = examples }, cancellationToken,
            validate: result => ValidateExamples(result, name));
    }

    /// <inheritdoc />
    public Task<IntentPage<IntentExample>> ListExamplesAsync(string name, int limit = 50, string? cursor = null, CancellationToken cancellationToken = default) =>
        SendAsync<IntentPage<IntentExample>>(HttpMethod.Get, IntentPath(name) + "/examples" + PageQuery(limit, cursor), "example.list", null, cancellationToken,
            validate: result => ValidateExamples(result, name));

    /// <inheritdoc />
    public Task<IntentExample> GetExampleAsync(string name, string exampleId, CancellationToken cancellationToken = default) =>
        SendAsync<IntentExample>(HttpMethod.Get, ExamplePath(name, exampleId), "example.get", null, cancellationToken,
            validate: result =>
            {
                ValidateExample(result, name);
                if (result.ExampleId != exampleId) throw new ArgumentException("Unexpected example identifier.");
            });

    /// <inheritdoc />
    public Task DeleteExampleAsync(string name, string exampleId, CancellationToken cancellationToken = default) =>
        SendAsync<object>(HttpMethod.Delete, ExamplePath(name, exampleId), "example.delete", null, cancellationToken, noContent: true);

    /// <inheritdoc />
    public Task ClearIntentsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<object>(HttpMethod.Post, "/clear", "intent.clear", new { Scope = "INTENTS" }, cancellationToken, noContent: true);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, string operation, object? body,
        CancellationToken cancellationToken, bool createOnly = false, Action<T>? validate = null, bool noContent = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payload = body is null ? null : JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
        var credential = await _credentials.GetCredentialAsync(cancellationToken).ConfigureAwait(false);
        FixedIntentRouterCredentialProvider.Validate(credential);
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, _path + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        request.Headers.Accept.ParseAdd("application/json");
        if (createOnly) request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        if (payload is not null)
        {
            request.Content = new ByteArrayContent(payload);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        using var activity = ActivitySource.StartActivity(operation, ActivityKind.Client);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            activity?.SetTag("http.response.status_code", (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
            {
                string? problemType = null;
                try
                {
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions, cancellationToken).ConfigureAwait(false);
                    if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                        type.GetString() is { Length: < 128 } value && value.StartsWith("/errors/", StringComparison.Ordinal) &&
                        value.AsSpan(8).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyz-") == false)
                        problemType = value;
                }
                catch (JsonException) { }
                var retryAfter = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow);
                throw new IntentRouterException(operation, response.StatusCode, problemType, retryAfter < TimeSpan.Zero ? TimeSpan.Zero : retryAfter);
            }
            if (noContent) return default!;
            var result = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new IntentRouterException(operation);
            try { validate?.Invoke(result); }
            catch (ArgumentException) { throw new IntentRouterException(operation); }
            return result;
        }
        catch (IntentRouterException) { activity?.SetStatus(ActivityStatusCode.Error); throw; }
        catch (HttpRequestException) { activity?.SetStatus(ActivityStatusCode.Error); throw new IntentRouterException(operation); }
        catch (JsonException) { activity?.SetStatus(ActivityStatusCode.Error); throw new IntentRouterException(operation); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            throw new IntentRouterException(operation, System.Net.HttpStatusCode.RequestTimeout, "/errors/timeout");
        }
    }

    private static string IntentPath(string name)
    {
        IntentRouterValidation.Name(name);
        return "/intents/" + Uri.EscapeDataString(name);
    }
    private static string ExamplePath(string name, string exampleId)
    {
        IntentRouterValidation.Identifier(exampleId, "exm_", nameof(exampleId));
        return IntentPath(name) + "/examples/" + exampleId;
    }
    private static string PageQuery(int limit, string? cursor)
    {
        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        if (cursor is not null) IntentRouterValidation.Text(cursor, 1024, nameof(cursor));
        return $"?limit={limit}" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
    }
    private static void ValidateIntent(IntentRecord result, string? expectedName = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        IntentRouterValidation.Name(result.Name);
        IntentRouterValidation.Text(result.Revision, 64, nameof(result.Revision));
        IntentRouterValidation.Configuration(result.Description, result.Target, result.MinScore, result.Metadata);
        if (result.ExampleCount < 0 || expectedName is not null && result.Name != expectedName) throw new ArgumentException("Invalid intent response.");
    }
    private static void ValidateIntents(IntentPage<IntentRecord> result)
    {
        ArgumentNullException.ThrowIfNull(result.Items);
        foreach (var item in result.Items) ValidateIntent(item);
    }
    private static void ValidateExample(IntentExample example, string name)
    {
        ArgumentNullException.ThrowIfNull(example);
        IntentRouterValidation.Identifier(example.ExampleId, "exm_", nameof(example));
        IntentRouterValidation.Text(example.Text, 2048, nameof(example));
        if (example.IntentName != name) throw new ArgumentException("Unexpected example intent.");
    }
    private static void ValidateExamples(IntentPage<IntentExample> result, string name)
    {
        ArgumentNullException.ThrowIfNull(result.Items);
        foreach (var example in result.Items) ValidateExample(example, name);
    }
}
