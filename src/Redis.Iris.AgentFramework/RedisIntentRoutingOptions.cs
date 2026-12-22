// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Redis.Iris.AgentFramework;

/// <summary>Host-controlled routing configuration. No target is resolved outside the supplied registry.</summary>
public sealed class RedisIntentRoutingOptions
{
    /// <summary>Stable routing-agent identity, required for persisted sessions.</summary>
    public required string Id { get; init; }
    /// <summary>Optional display name; defaults to Id.</summary>
    public string? Name { get; init; }
    /// <summary>Optional display description.</summary>
    public string? Description { get; init; }
    /// <summary>Maps Iris target references to executable agents. Specialist IDs must also remain stable across restarts.</summary>
    public required IReadOnlyDictionary<string, AIAgent> Agents { get; init; }
    /// <summary>Registered target for no match, ambiguous match, or input without classifiable text. Null means throw.</summary>
    public string? FallbackTarget { get; init; }
    /// <summary>Override of all service thresholds. Null retains per-intent and router thresholds.</summary>
    public double? MinScore { get; init; }
    /// <summary>Minimum gap between the top two candidates. A gap at or below this value is ambiguous; zero rejects ties only.</summary>
    public double MinimumScoreMargin { get; init; }
    /// <summary>Opt-in fallback for transient match failures only. Authentication, authorization, suspension, and malformed responses still throw.</summary>
    public bool FallbackOnTransientFailure { get; init; }
    /// <summary>Extracts text for matching. By default only the latest user message's text is classified, never history or tool results.</summary>
    public Func<RedisIntentRoutingContext, string?>? QuerySelector { get; init; }
    /// <summary>Optional trusted policy evaluated before matching. Return a registered target to continue an interaction, or null to classify.</summary>
    public Func<RedisIntentRoutingContext, CancellationToken, ValueTask<string?>>? SelectTargetAsync { get; init; }
    /// <summary>Optional per-turn authorization, also evaluated for fallback and retained targets. False denies execution without falling back.</summary>
    public Func<RedisIntentRoutingContext, string, CancellationToken, ValueTask<bool>>? AuthorizeTargetAsync { get; init; }
}

/// <summary>Invocation input supplied to host routing policy. Credentials and identity must come from trusted host state.</summary>
public sealed record RedisIntentRoutingContext(IReadOnlyList<ChatMessage> Messages, RedisIntentRoutingSession Session, AgentRunOptions? Options);

/// <summary>Reason for selecting a registered target.</summary>
public enum RedisIntentRoutingReason
{
    /// <summary>An Iris intent selected the target.</summary>
    Match,
    /// <summary>A host policy selected the target without calling Iris.</summary>
    HostPolicy,
    /// <summary>No classifiable user text was provided.</summary>
    NoInput,
    /// <summary>Iris returned a successful empty match list.</summary>
    NoMatch,
    /// <summary>The two best candidates were too close.</summary>
    Ambiguous,
    /// <summary>Explicitly enabled fallback after a transient matching failure.</summary>
    ServiceFailure,
}

/// <summary>Validated target selection metadata. Selection does not imply that execution completed.</summary>
public sealed record RedisIntentRoutingDecision(string Target, RedisIntentRoutingReason Reason, string? IntentName = null, double? Score = null);

/// <summary>A routing or authorization failure that does not execute a fallback target.</summary>
public sealed class RedisIntentRoutingException(string message) : InvalidOperationException(message);
