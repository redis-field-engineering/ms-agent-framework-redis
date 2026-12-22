// Copyright (c) Redis, Inc.

using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.AgentFramework;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework.Tests;

public sealed class RedisIntentHooksTests
{
    [Theory]
    [InlineData(null, RedisIntentRoutingReason.NoInput)]
    [InlineData("miss", RedisIntentRoutingReason.NoMatch)]
    [InlineData("tie", RedisIntentRoutingReason.Ambiguous)]
    public async Task FallbackIsAuthorizedAndObserved(string? query, RedisIntentRoutingReason reason)
    {
        var authorized = false;
        var observed = false;
        var matcher = new Matcher(request => request.Query == "tie"
            ? new([new("a", .9, new("model", "chosen")), new("b", .9, new("model", "fallback"))]) : new([]));
        var selector = new RedisIntentSelector(matcher, new()
        {
            TargetType = "model",
            FallbackTarget = "fallback",
            AuthorizeTargetAsync = (_, target, _) => { authorized = target == "fallback"; return ValueTask.FromResult(true); },
            OnSelectedAsync = (_, decision, _) => { Assert.True(authorized); observed = true; return ValueTask.CompletedTask; },
        }, ["chosen", "fallback"]);
        var result = await selector.SelectAsync(Context(query));
        Assert.Equal(reason, result.Reason);
        Assert.True(observed);
        Assert.Equal(query is null ? 0 : 1, matcher.Calls);
    }

    [Theory]
    [InlineData("agent", "chosen", "{}")]
    [InlineData("model", "unknown", "{}")]
    [InlineData("model", "chosen", "{\"instructions\":\"untrusted\"}")]
    [InlineData("model", "chosen", "null")]
    public async Task InvalidTargetsNeverExecute(string type, string target, string args)
    {
        var matcher = new Matcher(_ => new([new("intent", .9, new(type, target, JsonSerializer.Deserialize<JsonElement>(args)))]));
        var selector = new RedisIntentSelector(matcher, new() { TargetType = "model", FallbackTarget = "fallback" }, ["chosen", "fallback"]);
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => selector.SelectAsync(Context("hello")));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-.1)]
    [InlineData(1.1)]
    public async Task InvalidScoresFailClosed(double score)
    {
        var selector = new RedisIntentSelector(new Matcher(_ => new([new("intent", score, new("model", "chosen"))])),
            new() { TargetType = "model" }, ["chosen"]);
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => selector.SelectAsync(Context("hello")));
    }

    [Fact]
    public async Task HostPolicyBypassesMatchingButCannotBypassAuthorization()
    {
        var matcher = new Matcher(_ => throw new InvalidOperationException("Must not match"));
        var observed = false;
        var selector = new RedisIntentSelector(matcher, new()
        {
            TargetType = "model",
            SelectTargetAsync = (_, _) => ValueTask.FromResult<string?>("chosen"),
            AuthorizeTargetAsync = (_, _, _) => ValueTask.FromResult(false),
            OnSelectedAsync = (_, _, _) => { observed = true; return ValueTask.CompletedTask; },
        }, ["chosen"]);
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => selector.SelectAsync(new([new(ChatRole.Tool, "result")], null, null)));
        Assert.False(observed);
        Assert.Equal(0, matcher.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, false)]
    [InlineData(HttpStatusCode.Forbidden, true, false)]
    [InlineData(HttpStatusCode.Conflict, true, false)]
    public async Task OnlyOptedInRecognizedServiceFailuresFallBack(HttpStatusCode status, bool optIn, bool fallback)
    {
        var failure = new IntentRouterException("match", status);
        var selector = new RedisIntentSelector(new Matcher(_ => throw failure), new()
        {
            TargetType = "model",
            FallbackTarget = "chosen",
            FallbackOnTransientFailure = optIn,
        }, ["chosen"]);
        if (fallback) Assert.Equal(RedisIntentRoutingReason.ServiceFailure, (await selector.SelectAsync(Context("hello"))).Reason);
        else Assert.Same(failure, await Assert.ThrowsAsync<IntentRouterException>(() => selector.SelectAsync(Context("hello"))));
    }

    [Fact]
    public async Task SelectionCopiesRegistryAndRejectsManualContinuations()
    {
        var targets = new List<string> { "chosen" };
        var selector = new RedisIntentSelector(Match(), new() { TargetType = "model" }, targets);
        targets.Clear();
        Assert.Equal("chosen", (await selector.SelectAsync(Context("hello"))).Target);
        await Assert.ThrowsAsync<NotSupportedException>(() => selector.SelectAsync(new([new(ChatRole.Tool, "result")], null, null)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selector.SelectAsync(Context("hello"), cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingOnlyHandlerWorksOnBothRunSurfaces(bool streaming)
    {
        using var model = new Client();
        var routes = new Dictionary<string, RedisIntentMiddlewareRoute>
        {
            ["chosen"] = new() { RespondStreamingAsync = (_, ct) => Stream(ct) },
        };
        var agent = model.AsAIAgent().AsBuilder().UseRedisIntentRouting(Match(), new()
        {
            Selection = new() { TargetType = "model" },
            Routes = routes,
        }).Build();
        routes.Clear();
        var result = streaming ? await agent.RunStreamingAsync("hello").ToAgentResponseAsync() : await agent.RunAsync("hello");
        Assert.Equal("firstsecond", result.Text);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task ModelRegistryIsCopiedOptionsAreClonedAndClientsRemainHostOwned()
    {
        using var model = new Client();
        var models = new Dictionary<string, RedisIntentModelProfile> { ["chosen"] = new("host-model", model) };
        using var router = new RedisIntentRoutingChatClient(Match(), new() { Selection = new() { TargetType = "model" }, Models = models });
        models.Clear();
        var options = new ChatClientAgentRunOptions { ChatOptions = new() { ModelId = "caller-model", Temperature = .25f } };
        await router.AsAIAgent().RunAsync("hello", options: options);
        Assert.Equal("host-model", model.Options!.ModelId);
        Assert.Equal(.25f, model.Options.Temperature);
        Assert.Equal("caller-model", options.ChatOptions.ModelId);
        Assert.Null(((ChatClientMetadata)router.GetService(typeof(ChatClientMetadata))!).DefaultModelId);
        router.Dispose();
        Assert.False(model.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => router.GetResponseAsync([new(ChatRole.User, "hello")]));
    }

    [Fact]
    public async Task ModelFailureDoesNotExecuteFallbackOrReclassify()
    {
        using var failed = new Client { Failure = new InvalidOperationException("model failed") };
        using var fallback = new Client();
        var matcher = Match();
        using var router = new RedisIntentRoutingChatClient(matcher, new()
        {
            Selection = new() { TargetType = "model", FallbackTarget = "fallback", FallbackOnTransientFailure = true },
            Models = new Dictionary<string, RedisIntentModelProfile> { ["chosen"] = new("a", failed), ["fallback"] = new("b", fallback) },
        });
        Assert.Same(failed.Failure, await Assert.ThrowsAsync<InvalidOperationException>(() => router.AsAIAgent().RunAsync("hello")));
        Assert.Equal(1, matcher.Calls);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task ModelRouterRequiresNativeRunContext()
    {
        using var client = new Client();
        using var router = new RedisIntentRoutingChatClient(Match(), new()
        {
            Selection = new() { TargetType = "model" },
            Models = new Dictionary<string, RedisIntentModelProfile> { ["chosen"] = new("model", client) },
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetResponseAsync([new(ChatRole.User, "hello")]));
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task MiddlewareYieldsBeforeDirectHandlerCompletes()
    {
        using var model = new Client();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = model.AsAIAgent().AsBuilder().UseRedisIntentRouting(Match(), new()
        {
            Selection = new() { TargetType = "model" },
            Routes = new Dictionary<string, RedisIntentMiddlewareRoute>
            {
                ["chosen"] = new() { RespondStreamingAsync = (_, ct) => GatedStream(ct) },
            },
        }).Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var updates = agent.RunStreamingAsync("hello", cancellationToken: timeout.Token).GetAsyncEnumerator();
        Assert.True(await updates.MoveNextAsync());
        Assert.Equal("first", updates.Current.Text);
        release.SetResult();
        Assert.True(await updates.MoveNextAsync());
        Assert.Equal("second", updates.Current.Text);
        Assert.False(await updates.MoveNextAsync());

        async IAsyncEnumerable<AgentResponseUpdate> GatedStream([EnumeratorCancellation] CancellationToken ct)
        {
            yield return new(ChatRole.Assistant, "first");
            await release.Task.WaitAsync(ct);
            yield return new(ChatRole.Assistant, "second");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeniedModelDoesNotExecuteOrNotify(bool streaming)
    {
        using var client = new Client();
        var notified = false;
        using var router = new RedisIntentRoutingChatClient(Match(), new()
        {
            Selection = new()
            {
                TargetType = "model",
                AuthorizeTargetAsync = (_, _, _) => ValueTask.FromResult(false),
                OnSelectedAsync = (_, _, _) => { notified = true; return ValueTask.CompletedTask; },
            },
            Models = new Dictionary<string, RedisIntentModelProfile> { ["chosen"] = new("model", client) },
        });
        var agent = router.AsAIAgent();
        await Assert.ThrowsAsync<RedisIntentRoutingException>(async () =>
        {
            if (streaming) await agent.RunStreamingAsync("hello").ToAgentResponseAsync();
            else await agent.RunAsync("hello");
        });
        Assert.Equal(0, client.Calls);
        Assert.False(notified);
    }

    private static RedisIntentInvocationContext Context(string? text) => new(text is null ? [] : [new(ChatRole.User, text)], null, null);
    private static Matcher Match() => new(_ => new([new("intent", .95, new("model", "chosen"))]));
    private static async IAsyncEnumerable<AgentResponseUpdate> Stream([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        yield return new(ChatRole.Assistant, "first");
        await Task.Yield();
        yield return new(ChatRole.Assistant, "second");
    }
    private sealed class Matcher(Func<IntentMatchRequest, IntentMatchResult> match) : IIntentMatcher
    {
        public int Calls { get; private set; }
        public Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.Equal(2, request.Limit);
            return Task.FromResult(match(request));
        }
    }
    private sealed class Client : IChatClient
    {
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public ChatOptions? Options { get; private set; }
        public Exception? Failure { get; init; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Options = options;
            if (Failure is not null) throw Failure;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "model")));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() => Disposed = true;
    }
}
