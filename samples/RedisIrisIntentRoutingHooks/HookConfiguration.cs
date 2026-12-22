// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.AgentFramework;
using Redis.Iris.IntentRouter;

namespace RedisIrisIntentRoutingHooks;

// Travel-specific policy; matching, validation, middleware and model dispatch live in the library.
internal static class HookConfiguration
{
    public static RedisIntentSelectionOptions Selection(Action<RedisIntentRoutingDecision>? observe = null) => new()
    {
        TargetType = "topic",
        FallbackTarget = "general",
        MinimumScoreMargin = 0.05,
        OnSelectedAsync = (_, decision, _) => { observe?.Invoke(decision); return ValueTask.CompletedTask; },
    };

    public static RedisIntentSelector Selector(IIntentMatcher matcher) =>
        new(matcher, Selection(), ["reservation", "planning", "general"]);

    public static RedisIntentMiddlewareOptions Middleware(Action<RedisIntentRoutingDecision>? observe = null) => new()
    {
        Selection = Selection(observe),
        Routes = new Dictionary<string, RedisIntentMiddlewareRoute>
        {
            ["reservation"] = new() { RespondAsync = (_, _) => Task.FromResult(new AgentResponse(new ChatMessage(ChatRole.Assistant, DemoBooking.Lookup()))) },
            ["planning"] = new() { ConfigureOptionsAsync = ConfigureAsync },
            ["general"] = new() { ConfigureOptionsAsync = ConfigureAsync },
        },
    };

    public static RedisIntentModelRoutingOptions Models(RedisIntentModelProfile fast, RedisIntentModelProfile planner,
        Action<RedisIntentRoutingDecision>? observe = null) => new()
        {
            Selection = Selection(observe),
            Models = new Dictionary<string, RedisIntentModelProfile>
            {
                ["reservation"] = fast,
                ["planning"] = planner,
                ["general"] = fast,
            },
        };

    private static ValueTask<AgentRunOptions?> ConfigureAsync(RedisIntentMiddlewareContext context, CancellationToken cancellationToken)
    {
        var options = context.Options as ChatClientAgentRunOptions ?? new ChatClientAgentRunOptions
        {
            AdditionalProperties = context.Options.AdditionalProperties,
        };
        options.ChatOptions ??= new();
        options.ChatOptions.Instructions = (options.ChatOptions.Instructions ?? "") + (context.Decision.Target == "planning"
            ? " Ask for dates and budget before suggesting a concise itinerary."
            : " Clarify whether the user needs reservation information or trip planning.");
        return ValueTask.FromResult<AgentRunOptions?>(options);
    }
}
