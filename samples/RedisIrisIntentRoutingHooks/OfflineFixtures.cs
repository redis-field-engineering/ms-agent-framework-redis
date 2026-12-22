// Copyright (c) Redis, Inc.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace RedisIrisIntentRoutingHooks;

// Fixed fixtures to exercise native framework control flow. They are not semantic
// matching or language-model implementations and make no network calls.
internal sealed class FixtureMatcher : IIntentMatcher
{
    public ConcurrentQueue<string> Queries { get; } = new();
    public Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Queries.Enqueue(request.Query);
        var topic = request.Query.Contains("reservation", StringComparison.OrdinalIgnoreCase) ? "reservation"
            : request.Query.Contains("plan", StringComparison.OrdinalIgnoreCase) ? "planning" : null;
        return Task.FromResult(new IntentMatchResult(topic is null ? [] : [new("fixture_" + topic, 0.95, new("topic", topic))]));
    }
}

internal sealed record ModelInvocation(ChatMessage[] Messages, ChatOptions? Options, AgentRunOptions? RunOptions);

internal sealed class FixtureModelClient(string name) : IChatClient
{
    public ConcurrentQueue<ModelInvocation> Invocations { get; } = new();

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = messages.ToArray();
        Invocations.Enqueue(new(input, options, AIAgent.CurrentRunContext?.RunOptions));
        var needsTool = input.LastOrDefault()?.Role == ChatRole.User &&
            input.LastOrDefault(m => m.Role == ChatRole.User)?.Text.Contains("reservation", StringComparison.OrdinalIgnoreCase) == true &&
            options?.Tools?.Any(t => t.Name == "get_demo_booking") == true;
        ChatMessage output = needsTool
            ? new(ChatRole.Assistant, [new FunctionCallContent("fixture-call-" + Guid.NewGuid().ToString("N"), "get_demo_booking")])
            : new(ChatRole.Assistant, $"[{name} fixture] " + (input.LastOrDefault()?.Role == ChatRole.Tool
                ? "Received the synthetic booking tool result."
                : "Ask for dates and budget; then prepare a travel plan."));
        return Task.FromResult(new ChatResponse(output)
        {
            ResponseId = Guid.NewGuid().ToString("N"),
            ModelId = options?.ModelId ?? name,
            FinishReason = needsTool ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType == typeof(ChatClientMetadata)
        ? new ChatClientMetadata("offline-fixture", defaultModelId: name) : null;
    public void Dispose() { }
}
