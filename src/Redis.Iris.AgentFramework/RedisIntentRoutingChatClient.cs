// Copyright (c) Redis, Inc.

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework;

/// <summary>Selects a registered chat client once per native agent invocation, including its complete tool loop.</summary>
/// <remarks>
/// Use inside a ChatClientAgent with local message history. Classification uses the invocation's request messages,
/// not accumulated history or intermediate tool results. Provider conversation and continuation tokens are unsupported.
/// The host owns the matcher and model clients; disposing this wrapper does not dispose them.
/// </remarks>
public sealed class RedisIntentRoutingChatClient : IChatClient
{
    private readonly RedisIntentSelector _selector;
    private readonly Dictionary<string, RedisIntentModelProfile> _models = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<AgentRunContext, Lazy<Task<RedisIntentModelProfile>>> _selections = new();
    private bool _disposed;

    /// <summary>Creates a model router with a fixed, host-owned registry.</summary>
    public RedisIntentRoutingChatClient(IIntentMatcher matcher, RedisIntentModelRoutingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Models);
        foreach (var (target, profile) in options.Models)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentException.ThrowIfNullOrWhiteSpace(profile.ModelId);
            ArgumentNullException.ThrowIfNull(profile.Client);
            _models.Add(target, profile);
        }
        _selector = new(matcher, options.Selection, _models.Keys);
    }

    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var selected = await SelectAsync(options, cancellationToken).ConfigureAwait(false);
        var response = await selected.Client.GetResponseAsync(messages, OptionsFor(options, selected), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return response;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var selected = await SelectAsync(options, cancellationToken).ConfigureAwait(false);
        await foreach (var update in selected.Client.GetStreamingResponseAsync(messages, OptionsFor(options, selected), cancellationToken)
            .WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return update;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private Task<RedisIntentModelProfile> SelectAsync(ChatOptions? options, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (options?.ConversationId is not null || options?.ContinuationToken is not null)
            throw new NotSupportedException("Use local message history; server-side conversation and continuation tokens cannot be routed across model clients.");
        var run = AIAgent.CurrentRunContext
            ?? throw new InvalidOperationException("Use this client inside an Agent Framework agent run.");
        return _selections.GetValue(run, context => new Lazy<Task<RedisIntentModelProfile>>(async () =>
        {
            var decision = await _selector.SelectAsync(new(context.RequestMessages.ToArray(), context.Session, context.RunOptions), cancellationToken)
                .ConfigureAwait(false);
            return _models[decision.Target];
        })).Value.WaitAsync(cancellationToken);
    }

    private static ChatOptions OptionsFor(ChatOptions? options, RedisIntentModelProfile profile)
    {
        var copy = options?.Clone() ?? new();
        copy.ModelId = profile.ModelId;
        return copy;
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is not null ? null
            : serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("iris-intent-routing")
            : serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <summary>Disables this wrapper without disposing host-owned clients or the matcher.</summary>
    public void Dispose() => _disposed = true;
}
