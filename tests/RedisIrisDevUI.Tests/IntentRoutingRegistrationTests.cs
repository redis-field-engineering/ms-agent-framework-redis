// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Redis.Iris.AgentFramework;
using RedisIrisSamples;
using Xunit;

namespace RedisIrisDevUI.Tests;

public sealed class IntentRoutingRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptionalRouterCoexistsWithOriginalAgentWithoutCallingServices(bool enabled)
    {
        var settings = SampleOptionsTests.CreateOptions(new()
        {
            ["DEVUI_INTENT_ROUTING_ENABLED"] = enabled.ToString(),
            ["IRIS_INTENT_ROUTER_URL"] = "https://router.example",
            ["IRIS_INTENT_ROUTER_ID"] = "rtr_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            ["IRIS_INTENT_ROUTER_API_KEY"] = "test-read-key",
        });
        var builder = WebApplication.CreateBuilder();
        builder.AddTravelAgent(settings);
        await using var app = builder.Build();
        var original = app.Services.GetRequiredKeyedService<AIAgent>(TravelAgentRegistration.AgentName);
        Assert.IsNotType<RedisIntentRoutingSession>(await original.CreateSessionAsync());
        var router = app.Services.GetKeyedService<AIAgent>(TravelIntentDemo.AgentName);
        if (enabled)
        {
            Assert.NotNull(router);
            Assert.IsType<RedisIntentRoutingSession>(await router.CreateSessionAsync());
        }
        else Assert.Null(router);
    }
}
