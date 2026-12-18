// Copyright (c) Redis, Inc.

using Xunit;

namespace Redis.Iris.IntentRouter.Tests;

public sealed class IntentRouterLiveTests
{
    [IntentRouterLiveFact]
    public async Task CreateMatchReviseAndDeleteOneUniqueIntent()
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        var client = new RedisIntentRouterClient(http, new()
        {
            Endpoint = new(Environment.GetEnvironmentVariable("IRIS_INTENT_ROUTER_TEST_ENDPOINT")!),
            RouterId = Environment.GetEnvironmentVariable("IRIS_INTENT_ROUTER_TEST_ROUTER_ID")!,
        }, new FixedIntentRouterCredentialProvider(Environment.GetEnvironmentVariable("IRIS_INTENT_ROUTER_TEST_WRITE_KEY")!));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var name = "integration_" + Guid.NewGuid().ToString("N");
        var phrase = "Rebook the synthetic flight for traveler " + Guid.NewGuid().ToString("N");
        try
        {
            Assert.True((await client.GetHealthAsync(cancellation.Token)).Ok);
            var created = await client.UpsertIntentAsync(name, new([phrase], Target: new("agent", "test-specialist")), true, cancellation.Token);
            var matched = await client.MatchAsync(new(phrase, 50, 0), cancellation.Token);
            Assert.Contains(matched.Items, match => match.Name == name && match.Target?.Ref == "test-specialist");
            var edited = await client.UpdateIntentAsync(name, new()
            {
                Description = IntentPatchField<string?>.Set("Synthetic contract test"),
                ExpectedRevision = created.Revision,
            }, cancellation.Token);
            Assert.NotEqual(created.Revision, edited.Revision);
            var conflict = await Assert.ThrowsAsync<IntentRouterException>(() => client.UpdateIntentAsync(name, new()
            {
                Description = IntentPatchField<string?>.Set("Stale revision"),
                ExpectedRevision = created.Revision,
            }, cancellation.Token));
            Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, conflict.StatusCode);
        }
        finally
        {
            // Cleanup has its own budget, including after a timed-out create with uncertain outcome.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await client.DeleteIntentAsync(name, cleanup.Token);
        }
    }

    private sealed class IntentRouterLiveFactAttribute : FactAttribute
    {
        public IntentRouterLiveFactAttribute()
        {
            if (new[] { "IRIS_INTENT_ROUTER_TEST_ENDPOINT", "IRIS_INTENT_ROUTER_TEST_ROUTER_ID", "IRIS_INTENT_ROUTER_TEST_WRITE_KEY" }
                .Any(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))))
                Skip = "Set IRIS_INTENT_ROUTER_TEST_ENDPOINT, IRIS_INTENT_ROUTER_TEST_ROUTER_ID and IRIS_INTENT_ROUTER_TEST_WRITE_KEY for a dedicated test router.";
        }
    }
}
