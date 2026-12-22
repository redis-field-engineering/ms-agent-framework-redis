// Copyright (c) Redis, Inc.

using System.Net;
using System.Text.Json;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework;

internal static class RedisIntentMatchPolicy
{
    internal static RedisIntentRoutingDecision Select(IntentMatchResult result, string targetType, double margin, string? fallback)
    {
        if (result.Items is null || result.Items.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name) ||
            !double.IsFinite(item.Score) || item.Score is < 0 or > 1))
            throw new RedisIntentRoutingException("The matcher returned an invalid result.");
        var matches = result.Items.OrderByDescending(item => item.Score).ToArray();
        if (matches.Length == 0) return Fallback(fallback, RedisIntentRoutingReason.NoMatch);
        if (matches.Length > 1 && matches[0].Score - matches[1].Score <= margin)
            return Fallback(fallback, RedisIntentRoutingReason.Ambiguous);
        var best = matches[0];
        if (best.Target is not { } target || target.Type != targetType || string.IsNullOrWhiteSpace(target.Ref) ||
            target.Args is { } args && (args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Any()))
            throw new RedisIntentRoutingException("A matched intent must have the configured target type and no dispatch arguments.");
        return new(target.Ref, RedisIntentRoutingReason.Match, best.Name, best.Score);
    }

    internal static RedisIntentRoutingDecision Fallback(string? target, RedisIntentRoutingReason reason) => target is not null
        ? new(target, reason)
        : throw new RedisIntentRoutingException($"Routing requires a fallback for {reason}, but none is configured.");

    internal static bool IsTransient(IntentRouterException exception) => exception.StatusCode switch
    {
        HttpStatusCode.RequestTimeout => true,
        HttpStatusCode.Conflict => exception.ProblemType == "/errors/router-not-serving",
        HttpStatusCode.FailedDependency => exception.ProblemType == "/errors/dependency-unavailable",
        HttpStatusCode.ServiceUnavailable => true,
        _ => false,
    };

    internal static void ValidateScore(double? value)
    {
        if (value is { } score && (!double.IsFinite(score) || score is < 0 or > 1))
            throw new ArgumentOutOfRangeException(nameof(value));
    }
}
