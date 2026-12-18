// Copyright (c) Redis, Inc.

using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework.Tests;

public sealed class RedisIntentRoutingAgentTests
{
    [Fact]
    public async Task RoutesLatestUserTextAndForwardsOriginalMessagesAndOptionsOnlyToSelectedAgent()
    {
        var matcher = new Matcher(_ => Match("flights"));
        var flights = new CountingAgent("flights-id");
        var hotels = new CountingAgent("hotels-id");
        var router = Router(matcher, flights, hotels);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        var options = new AgentRunOptions();
        ChatMessage[] messages = [new(ChatRole.System, "system"), new(ChatRole.User, "old question"), new(ChatRole.Assistant, "old answer"),
            new(ChatRole.User, "change flight"), new(ChatRole.Tool, "tool output")];
        var response = await router.RunAsync(messages, session, options);
        Assert.Equal("flights-id:1", response.Text);
        Assert.Equal("change flight", matcher.Requests.Single().Query);
        Assert.Null(matcher.Requests[0].MinScore);
        Assert.Equal(2, matcher.Requests[0].Limit);
        Assert.Equal(messages, flights.LastMessages);
        Assert.Same(options, flights.LastOptions);
        Assert.Equal(0, hotels.Calls);
        Assert.Equal("flights", session.ActiveTarget);
        Assert.Equal(RedisIntentRoutingReason.Match, session.LastDecision!.Reason);
    }

    [Fact]
    public async Task IndependentSpecialistSessionsSurviveSwitchingAndRestart()
    {
        var matcher = new Matcher(request => Match(request.Query));
        var router = Router(matcher);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        session.StateBag.SetValue("host-marker", "preserved");
        Assert.Equal("flights-id:1", (await router.RunAsync("flights", session)).Text);
        Assert.Equal("hotels-id:1", (await router.RunAsync("hotels", session)).Text);
        Assert.Equal("flights-id:2", (await router.RunAsync("flights", session)).Text);
        var snapshot = await router.SerializeSessionAsync(session);
        var restarted = Router(matcher);
        var restored = (RedisIntentRoutingSession)await restarted.DeserializeSessionAsync(snapshot);
        Assert.Equal("preserved", restored.StateBag.GetValue<string>("host-marker"));
        Assert.Equal("flights", restored.ActiveTarget);
        Assert.Null(restored.LastDecision);
        Assert.Equal("hotels-id:2", (await restarted.RunAsync("hotels", restored)).Text);
        Assert.Equal("flights-id:3", (await restarted.RunAsync("flights", restored)).Text);
        Assert.Equal(2, restored.InitializedTargets.Count);
        var independent = await restarted.DeserializeSessionAsync(snapshot);
        Assert.Equal("flights-id:3", (await restarted.RunAsync("flights", independent)).Text);
    }

    [Fact]
    public async Task NativeChatClientAgentsKeepTheirOwnConversationHistories()
    {
        var flights = new RecordingChatClient();
        var hotels = new RecordingChatClient();
        var router = new RedisIntentRoutingAgent(new Matcher(request => Match(request.Query)), new()
        {
            Id = "travel",
            Agents = new Dictionary<string, AIAgent>
            {
                ["flights"] = flights.AsAIAgent(new ChatClientAgentOptions { Id = "flight-specialist" }),
                ["hotels"] = hotels.AsAIAgent(new ChatClientAgentOptions { Id = "hotel-specialist" }),
            }
        });
        var session = await router.CreateSessionAsync();
        await router.RunAsync("flights", session);
        await router.RunAsync("hotels", session);
        var snapshot = await router.SerializeSessionAsync(session);
        session = await router.DeserializeSessionAsync(snapshot);
        await router.RunAsync("flights", session);
        Assert.Equal(2, flights.LastMessages.Count(message => message.Role == ChatRole.User));
        Assert.DoesNotContain(flights.LastMessages, message => message.Text == "hotels");
        Assert.Single(hotels.LastMessages, message => message.Role == ChatRole.User);
    }

    [Fact]
    public async Task StreamingForwardsUpdatesBeforeCompletionAndReleasesSessionOnEarlyDisposal()
    {
        var flights = new CountingAgent("flights-id");
        var router = Router(new Matcher(_ => Match("flights")), flights);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        await using (var enumerator = router.RunStreamingAsync("flights", session).GetAsyncEnumerator())
        {
            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal("first", enumerator.Current.Text);
            Assert.Equal(0, flights.FinishedStreams);
            Assert.Null(session.ActiveTarget);
            await Assert.ThrowsAsync<InvalidOperationException>(() => router.RunAsync("flights", session));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await router.SerializeSessionAsync(session));
        }
        Assert.Null(session.LastDecision);
        var chunks = new List<string>();
        await foreach (var update in router.RunStreamingAsync("flights", session)) chunks.Add(update.Text);
        Assert.Equal(["first", "second"], chunks);
        Assert.Equal(1, flights.FinishedStreams);
        Assert.Equal("flights", session.ActiveTarget);
    }

    [Fact]
    public async Task CancelledStreamDoesNotMarkCompletionOrRunFallback()
    {
        var flights = new CountingAgent("flights-id");
        var fallback = new CountingAgent("fallback-id");
        var router = Router(new Matcher(_ => Match("flights")), flights, fallback: fallback);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        using var cancelled = new CancellationTokenSource();
        await using (var enumerator = router.RunStreamingAsync("flights", session, cancellationToken: cancelled.Token).GetAsyncEnumerator())
        {
            Assert.True(await enumerator.MoveNextAsync());
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await enumerator.MoveNextAsync());
        }
        Assert.Null(session.ActiveTarget);
        Assert.Equal(0, fallback.Calls);
        await router.RunAsync("flights", session);
    }

    [Fact]
    public async Task NoMatchAmbiguityAndNoInputHaveExplicitFallbackReasons()
    {
        var matcher = new Matcher(_ => new([]));
        var router = Router(matcher);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        Assert.Equal("fallback-id:1", (await router.RunAsync("anything", session)).Text);
        Assert.Equal(RedisIntentRoutingReason.NoMatch, session.LastDecision!.Reason);
        matcher.Result = _ => new([new("one", 0.9, new("agent", "flights")), new("two", 0.89, new("agent", "hotels"))]);
        await router.RunAsync("ambiguous", session);
        Assert.Equal(RedisIntentRoutingReason.Ambiguous, session.LastDecision!.Reason);
        await router.RunAsync([new ChatMessage(ChatRole.Tool, "not user input")], session);
        Assert.Equal(RedisIntentRoutingReason.NoInput, session.LastDecision!.Reason);
        Assert.Equal(2, matcher.Requests.Count);
    }

    [Theory]
    [InlineData("agent", "unknown")]
    [InlineData("tool", "flights")]
    [InlineData("pipeline", "flights")]
    public async Task UnsupportedAndUnregisteredTargetsFailClosed(string type, string reference)
    {
        var fallback = new CountingAgent("fallback-id");
        var router = Router(new Matcher(_ => new([new("intent", 0.9, new(type, reference))])), fallback: fallback);
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => router.RunAsync("query"));
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task MissingTargetsAndNonemptyDispatchArgumentsAreNotSilentlyIgnored()
    {
        foreach (var target in new IntentTarget?[] { null, new("agent", "flights", JsonSerializer.SerializeToElement(new { instruction = "hidden" })) })
        {
            var router = Router(new Matcher(_ => new([new("intent", 0.9, target)])));
            await Assert.ThrowsAsync<RedisIntentRoutingException>(() => router.RunAsync("query"));
        }
    }

    [Theory]
    [InlineData(401, "/errors/authentication-failed", false)]
    [InlineData(403, "/errors/insufficient-permissions", false)]
    [InlineData(423, "/errors/router-suspended", false)]
    [InlineData(424, "/errors/database-out-of-memory", false)]
    [InlineData(409, "/errors/router-not-serving", true)]
    [InlineData(424, "/errors/dependency-unavailable", true)]
    [InlineData(503, "/errors/service-unavailable", true)]
    public async Task OnlyExplicitTransientServiceFailurePolicyCanFallback(int status, string type, bool transient)
    {
        var matcher = new Matcher(_ => throw new IntentRouterException("match", (HttpStatusCode)status, type));
        await Assert.ThrowsAsync<IntentRouterException>(() => Router(matcher).RunAsync("query"));
        var router = Router(matcher, fallbackOnTransientFailure: true);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        if (transient)
        {
            await router.RunAsync("query", session);
            Assert.Equal(RedisIntentRoutingReason.ServiceFailure, session.LastDecision!.Reason);
        }
        else await Assert.ThrowsAsync<IntentRouterException>(() => router.RunAsync("query", session));
    }

    [Fact]
    public async Task HostPolicyRetainsRouteButStillReauthorizesAfterSessionRestore()
    {
        var matcher = new Matcher(_ => Match("flights"));
        var allowed = true;
        var authorized = 0;
        var router = Router(matcher,
            select: (context, _) => ValueTask.FromResult(context.Messages.Last().Text == "yes" ? context.Session.ActiveTarget : null),
            authorize: (_, _, _) => { authorized++; return ValueTask.FromResult(allowed); });
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        await router.RunAsync("change flight", session);
        session = (RedisIntentRoutingSession)await router.DeserializeSessionAsync(await router.SerializeSessionAsync(session));
        await router.RunAsync("yes", session);
        Assert.Equal(RedisIntentRoutingReason.HostPolicy, session.LastDecision!.Reason);
        Assert.Single(matcher.Requests);
        allowed = false;
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => router.RunAsync("yes", session));
        Assert.Equal(3, authorized);
    }

    [Fact]
    public async Task FallbackAlsoRequiresHostAuthorization()
    {
        var fallback = new CountingAgent("fallback-id");
        var router = Router(new Matcher(_ => new([])), fallback: fallback, authorize: (_, _, _) => ValueTask.FromResult(false));
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => router.RunAsync("query"));
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task RejectsIncompatibleSnapshotsAndWrongSessionTypes()
    {
        var router = Router(new Matcher(_ => Match("flights")));
        var session = await router.CreateSessionAsync();
        await router.RunAsync("flight", session);
        var snapshot = await router.SerializeSessionAsync(session);
        await Assert.ThrowsAsync<RedisIntentRoutingException>(async () => await Router(new Matcher(_ => Match("flights")), new CountingAgent("changed-id")).DeserializeSessionAsync(snapshot));
        await Assert.ThrowsAsync<JsonException>(async () => await router.DeserializeSessionAsync(JsonSerializer.SerializeToElement(new { version = 42 })));
        await Assert.ThrowsAsync<ArgumentException>(() => router.RunAsync("flight", new CountSession()));
        var other = new RedisIntentRoutingAgent(new Matcher(_ => Match("flights")), new() { Id = "other", Agents = new Dictionary<string, AIAgent> { ["flights"] = new CountingAgent("flights-id") } });
        await Assert.ThrowsAsync<JsonException>(async () => await other.DeserializeSessionAsync(snapshot));
        await Assert.ThrowsAsync<ArgumentException>(() => other.RunAsync("flight", session));
    }

    [Fact]
    public async Task RegistryIsCopiedAndEachConversationIsIndependent()
    {
        var agents = new Dictionary<string, AIAgent> { ["flights"] = new CountingAgent("flights-id") };
        var router = new RedisIntentRoutingAgent(new Matcher(_ => Match("flights")), new() { Id = "travel", Agents = agents });
        agents["flights"] = new CountingAgent("replacement");
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ => await router.RunAsync("flight", await router.CreateSessionAsync())));
        Assert.All(responses, response => Assert.Equal("flights-id:1", response.Text));
    }

    [Fact]
    public async Task InvalidMatcherAndSpecialistFailuresNeverTurnIntoFallbackSuccess()
    {
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => Router(new Matcher(_ => null!)).RunAsync("query"));
        await Assert.ThrowsAsync<RedisIntentRoutingException>(() => Router(new Matcher(_ => new([new("intent", double.NaN)]))).RunAsync("query"));
        var specialist = new CountingAgent("flights-id") { Fail = true };
        var fallback = new CountingAgent("fallback-id");
        var router = Router(new Matcher(_ => Match("flights")), specialist, fallback: fallback, fallbackOnTransientFailure: true);
        var session = (RedisIntentRoutingSession)await router.CreateSessionAsync();
        await Assert.ThrowsAsync<IntentRouterException>(() => router.RunAsync("query", session));
        Assert.Null(session.LastDecision);
        Assert.Equal(0, fallback.Calls);
        await Assert.ThrowsAsync<IntentRouterException>(async () => { await foreach (var _ in router.RunStreamingAsync("query", session)) { } });
        Assert.Null(session.ActiveTarget);
        Assert.Equal(0, fallback.Calls);
    }

    private static IntentMatchResult Match(string target) => new([new(target + "-intent", 0.95, new("agent", target))]);
    private static RedisIntentRoutingAgent Router(IIntentMatcher matcher, CountingAgent? flights = null, CountingAgent? hotels = null, CountingAgent? fallback = null,
        bool fallbackOnTransientFailure = false,
        Func<RedisIntentRoutingContext, CancellationToken, ValueTask<string?>>? select = null,
        Func<RedisIntentRoutingContext, string, CancellationToken, ValueTask<bool>>? authorize = null) => new(matcher, new()
        {
            Id = "travel-router",
            Agents = new Dictionary<string, AIAgent>
            {
                ["flights"] = flights ?? new("flights-id"),
                ["hotels"] = hotels ?? new("hotels-id"),
                ["fallback"] = fallback ?? new("fallback-id"),
            },
            FallbackTarget = "fallback",
            MinimumScoreMargin = 0.05,
            FallbackOnTransientFailure = fallbackOnTransientFailure,
            SelectTargetAsync = select,
            AuthorizeTargetAsync = authorize,
        });

    private sealed class Matcher(Func<IntentMatchRequest, IntentMatchResult> result) : IIntentMatcher
    {
        public Func<IntentMatchRequest, IntentMatchResult> Result { get; set; } = result;
        public List<IntentMatchRequest> Requests { get; } = [];
        public Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (Requests) Requests.Add(request);
            return Task.FromResult(Result(request));
        }
    }
    private sealed class CountSession : AgentSession { public int Count { get; set; } }
    private sealed class CountingAgent(string id) : AIAgent
    {
        protected override string? IdCore => id;
        public int Calls { get; private set; }
        public int FinishedStreams { get; private set; }
        public bool Fail { get; init; }
        public ChatMessage[] LastMessages { get; private set; } = [];
        public AgentRunOptions? LastOptions { get; private set; }
        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<AgentSession>(new CountSession());
        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(JsonSerializer.SerializeToElement(new { count = ((CountSession)session).Count }));
        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AgentSession>(new CountSession { Count = serializedState.GetProperty("count").GetInt32() });
        protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Fail) throw new IntentRouterException("specialist", HttpStatusCode.ServiceUnavailable);
            Calls++;
            LastMessages = messages.ToArray();
            LastOptions = options;
            return Task.FromResult(new AgentResponse(new ChatMessage(ChatRole.Assistant, $"{Id}:{++((CountSession)session!).Count}")));
        }
        protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(ChatRole.Assistant, "first");
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (Fail) throw new IntentRouterException("specialist", HttpStatusCode.ServiceUnavailable);
            yield return new(ChatRole.Assistant, "second");
            FinishedStreams++;
        }
    }
    private sealed class RecordingChatClient : IChatClient
    {
        public ChatMessage[] LastMessages { get; private set; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            LastMessages = messages.ToArray();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "recorded")));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
