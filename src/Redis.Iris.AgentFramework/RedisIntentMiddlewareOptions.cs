// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Redis.Iris.AgentFramework;

/// <summary>Configures intent-aware middleware around an existing agent.</summary>
public sealed class RedisIntentMiddlewareOptions
{
    /// <summary>Key holding the validated decision in the forwarded run options' AdditionalProperties.</summary>
    public const string DecisionPropertyName = "Redis.Iris.IntentDecision";
    /// <summary>Classification, fallback, and authorization policy.</summary>
    public required RedisIntentSelectionOptions Selection { get; init; }
    /// <summary>Fixed mapping of target references to middleware behavior. Copied when registered.</summary>
    public required IReadOnlyDictionary<string, RedisIntentMiddlewareRoute> Routes { get; init; }
}

/// <summary>Behavior for one registered target. An empty route forwards to the inner agent unchanged apart from decision metadata.</summary>
public sealed class RedisIntentMiddlewareRoute
{
    /// <summary>Optional per-run option transformation. Receives cloned options; returned options are cloned again before forwarding.</summary>
    /// <remarks>ChatClientAgentRunOptions.ChatOptions are cloned as well. Other custom nested objects remain governed by their Clone implementation.</remarks>
    public Func<RedisIntentMiddlewareContext, CancellationToken, ValueTask<AgentRunOptions?>>? ConfigureOptionsAsync { get; init; }
    /// <summary>Optional direct response. Skips the inner agent and all of its history/context hooks.</summary>
    public Func<RedisIntentMiddlewareContext, CancellationToken, Task<AgentResponse>>? RespondAsync { get; init; }
    /// <summary>Optional direct stream. If only this callback is supplied, non-streaming calls aggregate its updates.</summary>
    /// <remarks>If only RespondAsync is supplied, streaming calls convert its complete response to updates. Forwarded streams are never buffered by this middleware.</remarks>
    public Func<RedisIntentMiddlewareContext, CancellationToken, IAsyncEnumerable<AgentResponseUpdate>>? RespondStreamingAsync { get; init; }
}

/// <summary>Validated decision and invocation passed to host middleware callbacks. Options are isolated from the caller.</summary>
public sealed record RedisIntentMiddlewareContext(IReadOnlyList<ChatMessage> Messages, AgentSession? Session,
    AgentRunOptions Options, RedisIntentRoutingDecision Decision);
