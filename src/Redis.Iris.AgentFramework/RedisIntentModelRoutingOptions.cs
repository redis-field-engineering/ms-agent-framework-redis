// Copyright (c) Redis, Inc.

using Microsoft.Extensions.AI;

namespace Redis.Iris.AgentFramework;

/// <summary>A host-owned client and explicit model identifier for one registered target.</summary>
public sealed record RedisIntentModelProfile(string ModelId, IChatClient Client);

/// <summary>Configures model selection within a single native agent and session.</summary>
public sealed class RedisIntentModelRoutingOptions
{
    /// <summary>Classification, fallback, and authorization policy.</summary>
    public required RedisIntentSelectionOptions Selection { get; init; }
    /// <summary>Fixed mapping of target references to model profiles. Copied at construction.</summary>
    public required IReadOnlyDictionary<string, RedisIntentModelProfile> Models { get; init; }
}
