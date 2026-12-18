// Copyright (c) Redis, Inc.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Redis.Iris.IntentRouter.Tests;

public sealed class IntentRouterClientTests
{
    private const string RouterId = "rtr_0123456789abcdef0123456789abcdef";
    private const string ExampleId = "exm_0123456789abcdef0123456789abcdef";
    private const string IntentJson = """{"name":"flights","revision":"rev-1","exampleCount":1,"createdAt":"2026-12-17T00:00:00Z","updatedAt":"2026-12-17T00:00:00Z"}""";

    [Fact]
    public async Task MatchUsesBearerCredentialAndPreservesInheritedThresholds()
    {
        var credentials = new RotatingCredentials();
        using var handler = new Handler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"https://iris.example/gateway/iris/data/v1/intent/routers/{RouterId}/match", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal($"key-{credentials.Calls}", request.Headers.Authorization.Parameter);
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement;
            Assert.Equal("change my flight", body.GetProperty("query").GetString());
            Assert.False(body.TryGetProperty("minScore", out _));
            Assert.Equal(2, body.GetProperty("limit").GetInt32());
            return Response("""{"items":[{"name":"flights","score":0.9,"target":{"type":"agent","ref":"flights-agent"}}]}""");
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://ignored.example/") };
        var client = Client(http, credentials);
        var match = Assert.Single((await client.MatchAsync(new("change my flight", 2))).Items);
        Assert.Equal("flights-agent", match.Target!.Ref);
        await client.MatchAsync(new("change my flight", 2));
        Assert.Equal(2, credentials.Calls);
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Fact]
    public async Task UpsertAndPatchDistinguishCreateOnlyRevisionAndExplicitNull()
    {
        using var handler = new Handler(async (request, token) =>
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement;
            if (request.Method == HttpMethod.Put)
            {
                Assert.Equal("*", Assert.Single(request.Headers.IfNoneMatch).Tag);
                Assert.Equal("change my flight", body.GetProperty("examples")[0].GetString());
                Assert.Equal("agent", body.GetProperty("target").GetProperty("type").GetString());
                Assert.False(body.TryGetProperty("expectedRevision", out _));
            }
            else
            {
                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal(JsonValueKind.Null, body.GetProperty("minScore").ValueKind);
                Assert.Equal(JsonValueKind.Null, body.GetProperty("target").ValueKind);
                Assert.False(body.TryGetProperty("description", out _));
                Assert.False(body.TryGetProperty("examples", out _));
                Assert.Equal("rev-1", body.GetProperty("expectedRevision").GetString());
            }
            return Response(IntentJson);
        });
        using var http = new HttpClient(handler);
        var client = Client(http);
        await client.UpsertIntentAsync("flights", new(["change my flight"], Target: new("agent", "flights-agent")), createOnly: true);
        await client.UpdateIntentAsync("flights", new()
        {
            MinScore = IntentPatchField<double?>.Set(null),
            Target = IntentPatchField<IntentTarget?>.Set(null),
            ExpectedRevision = "rev-1",
        });
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ListsEscapeCursorAndExampleOperationsUseTheirOwnPaths()
    {
        using var handler = new Handler(async (request, token) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (request.Method == HttpMethod.Delete) return new(HttpStatusCode.NoContent);
            if (uri.EndsWith("/clear", StringComparison.Ordinal))
            {
                Assert.Equal("""{"scope":"INTENTS"}""", await request.Content!.ReadAsStringAsync(token));
                return new(HttpStatusCode.NoContent);
            }
            var example = $$"""{"exampleId":"{{ExampleId}}","intentName":"flights","text":"change flight"}""";
            if (uri.EndsWith(ExampleId, StringComparison.Ordinal)) return Response(example);
            if (uri.Contains("/examples", StringComparison.Ordinal)) return Response("{\"items\":[" + example + "]}");
            if (request.Method == HttpMethod.Get) Assert.EndsWith("?limit=7&cursor=a%2Bb%2F%3F%26", uri);
            return Response("{\"items\":[" + IntentJson + "],\"nextCursor\":\"next\"}");
        });
        using var http = new HttpClient(handler);
        var client = Client(http);
        Assert.Equal("next", (await client.ListIntentsAsync(7, "a+b/?&")).NextCursor);
        Assert.Single((await client.AddIntentsAsync([new("flights", ["change flight"])])).Items);
        Assert.Single((await client.AddExamplesAsync("flights", ["change flight"])).Items);
        Assert.Single((await client.ListExamplesAsync("flights")).Items);
        Assert.Equal(ExampleId, (await client.GetExampleAsync("flights", ExampleId)).ExampleId);
        await client.DeleteExampleAsync("flights", ExampleId);
        await client.DeleteIntentAsync("flights");
        await client.ClearIntentsAsync();
        Assert.Equal(8, handler.Calls);
    }

    [Theory]
    [InlineData(401, "/errors/authentication-failed")]
    [InlineData(403, "/errors/insufficient-permissions")]
    [InlineData(409, "/errors/router-not-serving")]
    [InlineData(412, "/errors/revision-conflict")]
    [InlineData(423, "/errors/router-suspended")]
    [InlineData(424, "/errors/dependency-unavailable")]
    [InlineData(503, "/errors/service-unavailable")]
    public async Task ErrorsPreserveStatusTypeAndRetryGuidanceWithoutLeakingBodiesOrRetrying(int status, string type)
    {
        using var handler = new Handler((_, _) =>
        {
            var response = Response(JsonSerializer.Serialize(new { type, detail = "private-token" }), (HttpStatusCode)status);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        var exception = await Assert.ThrowsAsync<IntentRouterException>(() => Client(http).MatchAsync(new("secret query")));
        Assert.Equal((HttpStatusCode)status, exception.StatusCode);
        Assert.Equal(type, exception.ProblemType);
        Assert.Equal(TimeSpan.FromSeconds(3), exception.RetryAfter);
        Assert.DoesNotContain("private-token", exception.ToString());
        Assert.DoesNotContain("secret query", exception.ToString());
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"items\":null}")]
    [InlineData("{\"items\":[null]}")]
    [InlineData("{\"items\":[{\"name\":\"flights\",\"score\":2}]}")]
    [InlineData("{\"items\":[{\"name\":\"flights\"}]}")]
    [InlineData("<html>private-token</html>")]
    public async Task InvalidMatchResponsesAreErrorsNotMisses(string json)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Response(json)));
        using var http = new HttpClient(handler);
        var exception = await Assert.ThrowsAsync<IntentRouterException>(() => Client(http).MatchAsync(new("flight")));
        Assert.DoesNotContain("private-token", exception.ToString());
    }

    [Fact]
    public async Task EmptyMatchIsSuccessAndExplicitZeroThresholdIsSent()
    {
        using var handler = new Handler(async (request, token) =>
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement;
            Assert.Equal(0, body.GetProperty("minScore").GetDouble());
            return Response("{\"items\":[]}");
        });
        using var http = new HttpClient(handler);
        Assert.Empty((await Client(http).MatchAsync(new("flight", MinScore: 0))).Items);
    }

    [Fact]
    public async Task ValidatesInputsBeforeTransportAndDoesNotClearOnAnEmptyPatch()
    {
        using var handler = new Handler((_, _) => throw new InvalidOperationException("Transport must not be used."));
        using var http = new HttpClient(handler);
        var client = Client(http);
        await Assert.ThrowsAsync<ArgumentException>(() => client.MatchAsync(new(new string('x', 2049))));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.MatchAsync(new("flight", MinScore: double.NaN)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetIntentAsync("../escape"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpdateIntentAsync("flights", new() { ExpectedRevision = "rev-1" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.UpsertIntentAsync("flights", new(ExpectedRevision: "rev-1"), true));
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("http://iris.example")]
    [InlineData("https://user:password@iris.example")]
    [InlineData("https://iris.example?key=secret")]
    [InlineData("https://iris.example#fragment")]
    public void RejectsUnsafeEndpoints(string endpoint)
    {
        using var http = new HttpClient();
        Assert.Throws<ArgumentException>(() => new RedisIntentRouterClient(http, new() { Endpoint = new(endpoint), RouterId = RouterId }, new FixedIntentRouterCredentialProvider("key")));
    }

    [Fact]
    public async Task CancellationAndTransportTimeoutRemainDistinct()
    {
        using var handler = new Handler((_, token) => Task.FromCanceled<HttpResponseMessage>(token));
        using var http = new HttpClient(handler);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(http).MatchAsync(new("flight"), cancelled.Token));
        Assert.Equal(0, handler.Calls);
        using var timeoutHandler = new Handler((_, _) => throw new TaskCanceledException());
        using var timeoutHttp = new HttpClient(timeoutHandler);
        var failure = await Assert.ThrowsAsync<IntentRouterException>(() => Client(timeoutHttp).MatchAsync(new("flight")));
        Assert.Equal(HttpStatusCode.RequestTimeout, failure.StatusCode);
    }

    [Fact]
    public void RegistrationExposesReadOnlyMatcherAndDisablesRedirectsAndCookies()
    {
        var services = new ServiceCollection();
        services.AddRedisIntentRouter(new() { Endpoint = new("https://iris.example/"), RouterId = RouterId }, new FixedIntentRouterCredentialProvider("key"));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<RedisIntentRouterClient>(provider.GetRequiredService<IIntentMatcher>());
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("Redis.Iris.IntentRouter");
        while (handler is DelegatingHandler delegating) handler = delegating.InnerHandler!;
        var primary = Assert.IsType<HttpClientHandler>(handler);
        Assert.False(primary.AllowAutoRedirect);
        Assert.False(primary.UseCookies);
    }

    private static RedisIntentRouterClient Client(HttpClient http, IIntentRouterCredentialProvider? credentials = null) =>
        new(http, new() { Endpoint = new("https://iris.example/gateway/"), RouterId = RouterId }, credentials ?? new FixedIntentRouterCredentialProvider("key"));
    private static HttpResponseMessage Response(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { Calls++; return send(request, cancellationToken); }
    }
    private sealed class RotatingCredentials : IIntentRouterCredentialProvider
    {
        public int Calls { get; private set; }
        public ValueTask<string> GetCredentialAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult($"key-{++Calls}");
    }
}
