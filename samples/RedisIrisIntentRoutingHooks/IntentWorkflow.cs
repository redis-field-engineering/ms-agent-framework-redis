// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Redis.Iris.AgentFramework;

namespace RedisIrisIntentRoutingHooks;

internal sealed record TravelRequest(string Query);
internal sealed record RoutedRequest(TravelRequest Request, RedisIntentRoutingDecision Decision);
internal sealed record TravelAnswer(string Handler, string Text, RedisIntentRoutingDecision Decision);

internal static class IntentWorkflow
{
    public static Workflow Build(RedisIntentSelector policy, AIAgent planner)
    {
        var classify = new ClassifyExecutor(policy);
        var lookup = new LookupExecutor();
        var plan = new PlanExecutor(planner);
        var clarify = new ClarifyExecutor();
        return new WorkflowBuilder(classify)
            .AddSwitch(classify, branches => branches
                .AddCase<RoutedRequest>(r => r!.Decision.Target == "reservation", lookup)
                .AddCase<RoutedRequest>(r => r!.Decision.Target == "planning", plan)
                .WithDefault(clarify))
            .WithOutputFrom(lookup, plan, clarify)
            .Build();
    }

    private sealed class ClassifyExecutor(RedisIntentSelector policy) : Executor<TravelRequest, RoutedRequest>("iris-classify")
    {
        public override async ValueTask<RoutedRequest> HandleAsync(TravelRequest message, IWorkflowContext context,
            CancellationToken cancellationToken = default) =>
            new(message, await policy.SelectAsync(new([new(ChatRole.User, message.Query)], null, null), cancellationToken));
    }

    private sealed class LookupExecutor() : Executor<RoutedRequest, TravelAnswer>("reservation-code")
    {
        public override ValueTask<TravelAnswer> HandleAsync(RoutedRequest message, IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new TravelAnswer(Id, DemoBooking.Lookup(), message.Decision));
        }
    }

    private sealed class PlanExecutor(AIAgent planner) : Executor<RoutedRequest, TravelAnswer>("planning-agent")
    {
        public override async ValueTask<TravelAnswer> HandleAsync(RoutedRequest message, IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            // This workflow handles independent requests. A multi-turn workflow would
            // persist the agent's session in workflow state/checkpoints instead.
            var session = await planner.CreateSessionAsync(cancellationToken);
            var response = await planner.RunAsync(message.Request.Query, session, cancellationToken: cancellationToken);
            return new(Id, response.Text, message.Decision);
        }
    }

    private sealed class ClarifyExecutor() : Executor<RoutedRequest, TravelAnswer>("clarification-code")
    {
        public override ValueTask<TravelAnswer> HandleAsync(RoutedRequest message, IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new TravelAnswer(Id, "Would you like to look up a reservation or plan a trip?", message.Decision));
        }
    }
}
