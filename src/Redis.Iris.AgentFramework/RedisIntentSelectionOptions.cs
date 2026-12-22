// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Redis.Iris.AgentFramework;

/// <summary>Host policy for classifying invocations and selecting registered targets.</summary>
public sealed class RedisIntentSelectionOptions
{
    /// <summary>The exact Iris target type accepted by the host, such as handler, model, or topic.</summary>
    public required string TargetType { get; init; }
    /// <summary>Registered target for missing input, no match, or ambiguity. Null means throw.</summary>
    public string? FallbackTarget { get; init; }
    /// <summary>Optional request-level score override. Null preserves service thresholds.</summary>
    public double? MinScore { get; init; }
    /// <summary>A top-two gap at or below this value is ambiguous. Zero rejects ties.</summary>
    public double MinimumScoreMargin { get; init; }
    /// <summary>Opt-in fallback for recognized transient matching failures only.</summary>
    public bool FallbackOnTransientFailure { get; init; }
    /// <summary>Optional trusted query extractor. The default accepts text turns and selects the latest user text.</summary>
    /// <remarks>The default rejects tool/approval continuations and multimodal input. A custom selector or target policy must handle them explicitly.</remarks>
    public Func<RedisIntentInvocationContext, string?>? QuerySelector { get; init; }
    /// <summary>Optional trusted continuation policy. Return a registered target to bypass matching, or null to classify.</summary>
    public Func<RedisIntentInvocationContext, CancellationToken, ValueTask<string?>>? SelectTargetAsync { get; init; }
    /// <summary>Per-invocation authorization, including fallback and host-selected targets. False denies without falling back.</summary>
    public Func<RedisIntentInvocationContext, string, CancellationToken, ValueTask<bool>>? AuthorizeTargetAsync { get; init; }
    /// <summary>Optional observer called after validation and authorization, before execution. Exceptions stop execution.</summary>
    public Func<RedisIntentInvocationContext, RedisIntentRoutingDecision, CancellationToken, ValueTask>? OnSelectedAsync { get; init; }
}

/// <summary>Input for host routing policy. Caller identity and permissions must come from trusted host state.</summary>
public sealed record RedisIntentInvocationContext(IReadOnlyList<ChatMessage> Messages, AgentSession? Session, AgentRunOptions? Options);
