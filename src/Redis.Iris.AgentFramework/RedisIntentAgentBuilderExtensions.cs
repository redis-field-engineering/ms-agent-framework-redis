// Copyright (c) Redis, Inc.

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework;

/// <summary>Registers Iris intent routing in the native agent middleware pipeline.</summary>
public static class RedisIntentAgentBuilderExtensions
{
    /// <summary>Classifies and authorizes each invocation before running a handler or the original agent.</summary>
    /// <remarks>Direct handlers bypass the inner agent's history and context hooks. The host owns the matcher and any resources used by callbacks.</remarks>
    public static AIAgentBuilder UseRedisIntentRouting(this AIAgentBuilder builder, IIntentMatcher matcher, RedisIntentMiddlewareOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var middleware = new IntentMiddleware(matcher, options);
        return builder.Use(runFunc: middleware.RunAsync, runStreamingFunc: middleware.RunStreamingAsync);
    }

    private sealed class IntentMiddleware
    {
        private readonly RedisIntentSelector _selector;
        private readonly Dictionary<string, RedisIntentMiddlewareRoute> _routes = new(StringComparer.Ordinal);

        internal IntentMiddleware(IIntentMatcher matcher, RedisIntentMiddlewareOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.Routes);
            foreach (var (target, route) in options.Routes)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(target);
                ArgumentNullException.ThrowIfNull(route);
                _routes.Add(target, route);
            }
            _selector = new(matcher, options.Selection, _routes.Keys);
        }

        internal async Task<AgentResponse> RunAsync(IEnumerable<ChatMessage> messages, AgentSession? session,
            AgentRunOptions? options, AIAgent next, CancellationToken cancellationToken)
        {
            var (context, route) = await PrepareAsync(messages, session, options, cancellationToken).ConfigureAwait(false);
            var response = route.RespondAsync is { } respond
                ? await respond(context, cancellationToken).ConfigureAwait(false)
                : route.RespondStreamingAsync is { } stream
                    ? await stream(context, cancellationToken).ToAgentResponseAsync(cancellationToken).ConfigureAwait(false)
                    : await next.RunAsync(context.Messages, session, context.Options, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return response ?? throw new InvalidOperationException("The intent handler returned no response.");
        }

        internal async IAsyncEnumerable<AgentResponseUpdate> RunStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session,
            AgentRunOptions? options, AIAgent next, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var (context, route) = await PrepareAsync(messages, session, options, cancellationToken).ConfigureAwait(false);
            if (route.RespondStreamingAsync is null && route.RespondAsync is { } respond)
            {
                var response = await respond(context, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The intent handler returned no response.");
                foreach (var update in response.ToAgentResponseUpdates())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return update;
                }
                yield break;
            }
            var updates = route.RespondStreamingAsync is { } stream ? stream(context, cancellationToken)
                : next.RunStreamingAsync(context.Messages, session, context.Options, cancellationToken);
            await foreach (var update in updates.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return update;
            }
            cancellationToken.ThrowIfCancellationRequested();
        }

        private async Task<(RedisIntentMiddlewareContext Context, RedisIntentMiddlewareRoute Route)> PrepareAsync(
            IEnumerable<ChatMessage> messages, AgentSession? session, AgentRunOptions? options, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(messages);
            var input = messages.ToArray();
            var decision = await _selector.SelectAsync(new(input, session, options), cancellationToken).ConfigureAwait(false);
            var context = new RedisIntentMiddlewareContext(input, session, CloneOptions(options, decision), decision);
            var route = _routes[decision.Target];
            if (route.ConfigureOptionsAsync is { } configure)
                context = context with { Options = CloneOptions(await configure(context, cancellationToken).ConfigureAwait(false), decision) };
            cancellationToken.ThrowIfCancellationRequested();
            return (context, route);
        }

        private static AgentRunOptions CloneOptions(AgentRunOptions? options, RedisIntentRoutingDecision decision)
        {
            var copy = options?.Clone() ?? new AgentRunOptions();
            if (copy is ChatClientAgentRunOptions chat) chat.ChatOptions = chat.ChatOptions?.Clone();
            copy.AdditionalProperties ??= new();
            copy.AdditionalProperties[RedisIntentMiddlewareOptions.DecisionPropertyName] = decision;
            return copy;
        }
    }
}
