// Copyright (c) Redis, Inc.

using System.Net;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;
using Redis.Iris.AgentFramework;
using RedisIrisIntentRoutingHooks;
using Xunit;

namespace RedisIrisIntentRoutingHooks.Tests;

public sealed class HookTests
{
    [Theory]
    [InlineData("Find my hotel reservation", "reservation-code", 0)]
    [InlineData("Plan a multi-city trip", "planning-agent", 1)]
    [InlineData("Hello", "clarification-code", 0)]
    public async Task WorkflowRunsExactlyOneBranchAndOnlyPlanningUsesAModel(string query, string handler, int modelCalls)
    {
        var matcher = new FixtureMatcher();
        using var client = new FixtureModelClient("planner");
        var workflow = IntentWorkflow.Build(HookConfiguration.Selector(matcher), Agent(client));
        await using var run = await InProcessExecution.RunAsync(workflow, new TravelRequest(query));
        var output = Assert.Single(run.OutgoingEvents.OfType<WorkflowOutputEvent>());
        Assert.Equal(handler, Assert.IsType<TravelAnswer>(output.Data).Handler);
        Assert.Equal(modelCalls, client.Invocations.Count);
        Assert.Equal(query, Assert.Single(matcher.Queries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MiddlewareShortCircuitSkipsModelAndInnerHistory(bool streaming)
    {
        var matcher = new FixtureMatcher();
        using var client = new FixtureModelClient("single");
        var agent = Agent(client).AsBuilder().UseRedisIntentRouting(matcher, HookConfiguration.Middleware()).Build();
        var session = await agent.CreateSessionAsync();
        Assert.Contains("HTL-6379", await RunAsync(agent, "Find my reservation", session, streaming));
        Assert.Empty(client.Invocations);
        await RunAsync(agent, "Plan a trip", session, streaming);
        var call = Assert.Single(client.Invocations);
        Assert.DoesNotContain(call.Messages, m => m.Text.Contains("HTL-6379") || m.Text.Contains("Find my reservation"));
        Assert.Equal(2, matcher.Queries.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MiddlewarePreservesCallerOptionsAndAddsPerRunMetadata(bool streaming)
    {
        using var client = new FixtureModelClient("single");
        var agent = Agent(client).AsBuilder().UseRedisIntentRouting(new FixtureMatcher(), HookConfiguration.Middleware()).Build();
        var options = new ChatClientAgentRunOptions
        {
            ChatOptions = new() { Instructions = "Caller instruction.", Temperature = 0.25f },
            AdditionalProperties = new() { ["caller-marker"] = "preserve" },
        };
        await RunAsync(agent, "Plan a trip", await agent.CreateSessionAsync(), streaming, options);
        var call = Assert.Single(client.Invocations);
        Assert.Equal("Caller instruction.", options.ChatOptions.Instructions);
        Assert.False(options.AdditionalProperties.ContainsKey(RedisIntentMiddlewareOptions.DecisionPropertyName));
        Assert.Contains("Caller instruction.", call.Options!.Instructions);
        Assert.Contains("dates and budget", call.Options.Instructions);
        Assert.Equal(0.25f, call.Options.Temperature);
        Assert.NotSame(options, call.RunOptions);
        Assert.Equal("preserve", call.RunOptions!.AdditionalProperties!["caller-marker"]);
        Assert.Equal("planning", Assert.IsType<RedisIntentRoutingDecision>(call.RunOptions.AdditionalProperties[RedisIntentMiddlewareOptions.DecisionPropertyName]).Target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModelRoutingClassifiesOnceAcrossToolLoopAndReselectsNextTurn(bool streaming)
    {
        var matcher = new FixtureMatcher();
        using var fast = new FixtureModelClient("fast");
        using var planner = new FixtureModelClient("planner");
        using var routing = new RedisIntentRoutingChatClient(matcher, HookConfiguration.Models(new("fast-model", fast), new("planner-model", planner)));
        var agent = Agent(routing, withTool: true);
        var session = await agent.CreateSessionAsync();
        var options = new ChatClientAgentRunOptions { ChatOptions = new() { ModelId = "caller-default" } };
        Assert.Contains("[fast fixture]", await RunAsync(agent, "Find my reservation", session, streaming, options));
        Assert.Equal(2, fast.Invocations.Count); // model → function → same model
        Assert.Single(matcher.Queries);
        Assert.Empty(planner.Invocations);
        Assert.All(fast.Invocations, call => Assert.Equal("fast-model", call.Options!.ModelId));
        Assert.Equal("caller-default", options.ChatOptions.ModelId);

        Assert.Contains("[planner fixture]", await RunAsync(agent, "Plan a trip", session, streaming, options));
        Assert.Equal(2, matcher.Queries.Count);
        Assert.Equal("Plan a trip", matcher.Queries.Last());
        var next = Assert.Single(planner.Invocations);
        Assert.Equal("planner-model", next.Options!.ModelId);
        Assert.Contains(next.Messages, m => m.Role == ChatRole.User && m.Text == "Find my reservation");
        Assert.Contains(next.Messages, m => m.Role == ChatRole.Tool);
    }

    [Fact]
    public async Task ConcurrentModelRunsDoNotShareSelections()
    {
        var matcher = new FixtureMatcher();
        using var fast = new FixtureModelClient("fast");
        using var planner = new FixtureModelClient("planner");
        using var routing = new RedisIntentRoutingChatClient(matcher, HookConfiguration.Models(new("fast-model", fast), new("planner-model", planner)));
        var agent = Agent(routing);
        var sessions = await Task.WhenAll(agent.CreateSessionAsync().AsTask(), agent.CreateSessionAsync().AsTask());
        var responses = await Task.WhenAll(agent.RunAsync("Find my reservation", sessions[0]), agent.RunAsync("Plan a trip", sessions[1]));
        Assert.Contains("[fast fixture]", responses[0].Text);
        Assert.Contains("[planner fixture]", responses[1].Text);
        Assert.Single(fast.Invocations);
        Assert.Single(planner.Invocations);
        Assert.Equal(2, matcher.Queries.Count);
    }

    [Fact]
    public async Task ProviderConversationIdsAreRejectedBeforeRoutingOrCallingAModel()
    {
        var matcher = new FixtureMatcher();
        using var model = new FixtureModelClient("model");
        using var routing = new RedisIntentRoutingChatClient(matcher, HookConfiguration.Models(new("fast", model), new("planner", model)));
        var agent = Agent(routing);
        await Assert.ThrowsAsync<NotSupportedException>(() => agent.RunAsync("Plan a trip", options:
            new ChatClientAgentRunOptions { ChatOptions = new() { ConversationId = "foreign-provider-session" } }));
        Assert.Empty(matcher.Queries);
        Assert.Empty(model.Invocations);
    }

    [Fact]
    public async Task RoutingErrorsAndCancellationDoNotCallModels()
    {
        using var model = new FixtureModelClient("model");
        var failure = new IntentRouterException("match", HttpStatusCode.Forbidden);
        var matcher = new FixedMatcher(_ => throw failure);
        var middleware = Agent(model).AsBuilder().UseRedisIntentRouting(matcher, HookConfiguration.Middleware()).Build();
        Assert.Same(failure, await Assert.ThrowsAsync<IntentRouterException>(() => middleware.RunAsync("Plan a trip")));
        using var routing = new RedisIntentRoutingChatClient(matcher, HookConfiguration.Models(new("fast", model), new("planner", model)));
        Assert.Same(failure, await Assert.ThrowsAsync<IntentRouterException>(() => Agent(routing).RunAsync("Plan a trip")));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => middleware.RunAsync("Plan a trip", cancellationToken: cancellation.Token));
        Assert.Empty(model.Invocations);
    }

    private static AIAgent Agent(IChatClient client, bool withTool = false) => client.AsAIAgent(new ChatClientAgentOptions
    {
        Id = "test-agent",
        ChatOptions = new() { Tools = withTool ? [AIFunctionFactory.Create(DemoBooking.Lookup, "get_demo_booking")] : null },
    });

    private static async Task<string> RunAsync(AIAgent agent, string input, AgentSession session, bool streaming, AgentRunOptions? options = null)
    {
        if (!streaming) return (await agent.RunAsync(input, session, options)).Text;
        var text = "";
        await foreach (var update in agent.RunStreamingAsync(input, session, options)) text += update.Text;
        return text;
    }

    private sealed class FixedMatcher(Func<IntentMatchRequest, IntentMatchResult> match) : IIntentMatcher
    {
        public Task<IntentMatchResult> MatchAsync(IntentMatchRequest request, CancellationToken cancellationToken = default) => Task.FromResult(match(request));
    }
}
