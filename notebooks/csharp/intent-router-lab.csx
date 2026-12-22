// Copyright (c) Redis, Inc.
// Notebook-only fixtures: fixed classifications and synthetic model responses.
// These do not emulate Iris semantic matching and are not shipped in a package.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

public sealed class NotebookIntentMatcher : IIntentMatcher
{
    public int Calls { get; private set; }
    public Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        IntentMatchResult result = request.Query switch
        {
            "Change my flight" => new(new[] { new IntentMatch("flight_change", 0.95, new IntentTarget("agent", "flights")) }),
            "Find my hotel" => new(new[] { new IntentMatch("hotel_help", 0.94, new IntentTarget("agent", "hotels")) }),
            "Change my booking" => new(new[]
            {
                new IntentMatch("flight_change", 0.90, new IntentTarget("agent", "flights")),
                new IntentMatch("hotel_help", 0.89, new IntentTarget("agent", "hotels"))
            }),
            _ => new(Array.Empty<IntentMatch>())
        };
        return Task.FromResult(result);
    }
}

public sealed class NotebookSpecialistChatClient : IChatClient
{
    private readonly string _specialty;
    public NotebookSpecialistChatClient(string specialty) => _specialty = specialty;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Describe(messages))));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var word in Describe(messages).Split(' '))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, word + " ") { ResponseId = "fixture-response" };
            await Task.Yield();
        }
    }

    private string Describe(IEnumerable<ChatMessage> messages) =>
        $"{_specialty}: {messages.Count(message => message.Role == ChatRole.User)} user turns";
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
