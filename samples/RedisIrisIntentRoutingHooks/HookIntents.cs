// Copyright (c) Redis, Inc.

using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace RedisIrisIntentRoutingHooks;

internal static class HookIntents
{
    public static IReadOnlyList<IntentDefinition> Definitions(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length > 64 || !char.IsAsciiLetterOrDigit(prefix[0]) ||
            prefix.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-'))
            throw new ArgumentException("Use a 1–64 character ASCII prefix starting with a letter or digit; '_' and '-' are also allowed.");
        return
        [
            new(prefix + "_reservation", ["Find my hotel reservation", "Show my booking", "What hotel am I staying at?"],
                "Look up a reservation.", new("topic", "reservation"), MinScore: 0.7),
            new(prefix + "_planning", ["Plan a multi-city trip", "Help me plan a holiday", "Build a travel itinerary"],
                "Plan a travel itinerary.", new("topic", "planning"), MinScore: 0.7),
        ];
    }
}

internal static class DemoBooking
{
    // Fixed teaching data, no lookup or booking side effect, and no extracted arguments.
    public static string Lookup() => "Synthetic reservation HTL-6379: Harbor Hotel, Boston, June 12–14. No real booking was accessed.";
}
