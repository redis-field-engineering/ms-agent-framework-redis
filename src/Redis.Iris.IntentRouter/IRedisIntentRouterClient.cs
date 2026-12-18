// Copyright (c) Redis, Inc.

namespace Redis.Iris.IntentRouter;

/// <summary>The read-only classification surface used by agent integrations.</summary>
public interface IIntentMatcher
{
    /// <summary>Classifies text without executing a target. Requires a read grant.</summary>
    Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Router-scoped data-plane operations. Authoring requires a write grant; provisioning uses the separate control plane.</summary>
public interface IRedisIntentRouterClient : IIntentMatcher
{
    /// <summary>Checks router health.</summary>
    Task<IntentRouterHealth> GetHealthAsync(CancellationToken cancellationToken = default);
    /// <summary>Reads one intent's configuration.</summary>
    Task<IntentRecord> GetIntentAsync(string name, CancellationToken cancellationToken = default);
    /// <summary>Lists one page of intent configurations.</summary>
    Task<IntentPage<IntentRecord>> ListIntentsAsync(int limit = 50, string? cursor = null, CancellationToken cancellationToken = default);
    /// <summary>Creates or fully replaces an intent. CreateOnly sends If-None-Match: * and cannot be combined with ExpectedRevision.</summary>
    Task<IntentRecord> UpsertIntentAsync(string name, IntentUpsertRequest request, bool createOnly = false, CancellationToken cancellationToken = default);
    /// <summary>Patches configuration without re-embedding examples.</summary>
    Task<IntentRecord> UpdateIntentAsync(string name, IntentUpdateRequest request, CancellationToken cancellationToken = default);
    /// <summary>Adds or replaces up to 100 named intents, leaving other intents untouched.</summary>
    Task<IntentPage<IntentRecord>> AddIntentsAsync(IReadOnlyList<IntentDefinition> intents, CancellationToken cancellationToken = default);
    /// <summary>Deletes an intent and its examples. The server treats a missing intent as success.</summary>
    Task DeleteIntentAsync(string name, CancellationToken cancellationToken = default);
    /// <summary>Adds example phrases to an existing intent.</summary>
    Task<IntentPage<IntentExample>> AddExamplesAsync(string name, IReadOnlyList<string> examples, CancellationToken cancellationToken = default);
    /// <summary>Lists one page of example phrases.</summary>
    Task<IntentPage<IntentExample>> ListExamplesAsync(string name, int limit = 50, string? cursor = null, CancellationToken cancellationToken = default);
    /// <summary>Reads one example.</summary>
    Task<IntentExample> GetExampleAsync(string name, string exampleId, CancellationToken cancellationToken = default);
    /// <summary>Deletes one example.</summary>
    Task DeleteExampleAsync(string name, string exampleId, CancellationToken cancellationToken = default);
    /// <summary>Deletes all intents and examples, retaining the router. Sends the explicit INTENTS scope.</summary>
    Task ClearIntentsAsync(CancellationToken cancellationToken = default);
}
