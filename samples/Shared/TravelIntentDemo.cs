// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Redis.Iris.AgentFramework;
using Redis.Iris.IntentRouter;

namespace RedisIrisSamples;

// Shared sample definitions: the console authoring commands and DevUI dispatch
// registry must agree on target.ref. These are not part of a shipped SDK package.
internal static class TravelIntentDemo
{
    public const string AgentName = "redis-iris-travel-router";

    public static IReadOnlyList<IntentDefinition> Definitions(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length > 64 || !char.IsAsciiLetterOrDigit(prefix[0]) ||
            prefix.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-'))
            throw new ArgumentException("Use a prefix of 1–64 ASCII letters, digits, underscores, or hyphens, starting with a letter or digit.", nameof(prefix));

        return
        [
            new(prefix + "_flight_change",
                ["Change my flight", "Move my departure to Friday", "I need to rebook my flight"],
                "Requests about changing a flight reservation.", new("agent", "flights"), MinScore: 0.7),
            new(prefix + "_hotel_help",
                ["Find my hotel reservation", "Where am I staying", "Help with my hotel booking"],
                "Requests about hotel reservations.", new("agent", "hotels"), MinScore: 0.7),
        ];
    }

    public static RedisIntentRoutingAgent CreateRouter(IIntentMatcher matcher, Func<string, string, AIAgent> specialist) =>
        new(matcher, new()
        {
            Id = AgentName,
            Description = "Routes travel requests through Iris to flight, hotel, or general specialists.",
            Agents = new Dictionary<string, AIAgent>
            {
                ["flights"] = specialist("flights", "You are a flight specialist. Help with flight questions and ask which flight and departure date the traveler wants to change. You cannot change bookings."),
                ["hotels"] = specialist("hotels", "You are a hotel specialist. Help with hotel reservations and ask for the city or reservation details when needed. You cannot change bookings."),
                ["general"] = specialist("general", "You are a general travel assistant. Clarify unmatched or ambiguous requests. You cannot change bookings."),
            },
            FallbackTarget = "general",
            MinimumScoreMargin = 0.05,
        });
}
