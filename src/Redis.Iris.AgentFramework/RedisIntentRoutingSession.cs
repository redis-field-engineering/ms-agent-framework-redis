// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;

namespace Redis.Iris.AgentFramework;

/// <summary>One routing conversation, containing independently owned specialist sessions.</summary>
/// <remarks>Persist through the routing agent's SerializeSessionAsync. Caller isolation remains the host's responsibility.</remarks>
public sealed class RedisIntentRoutingSession : AgentSession
{
    private int _inUse;
    internal string RouterAgentId { get; }
    internal Dictionary<string, ChildSession> Children { get; } = new(StringComparer.Ordinal);

    internal RedisIntentRoutingSession(string routerAgentId, AgentSessionStateBag? stateBag = null)
    {
        RouterAgentId = routerAgentId;
        if (stateBag is not null) StateBag = stateBag;
    }

    /// <summary>Target of the last completed turn. Does not automatically pin future turns.</summary>
    public string? ActiveTarget { get; internal set; }
    /// <summary>Decision for the last completed turn in this process. Not persisted.</summary>
    public RedisIntentRoutingDecision? LastDecision { get; internal set; }
    /// <summary>References with initialized specialist sessions.</summary>
    public IReadOnlyList<string> InitializedTargets => Children.Keys.ToArray();

    internal void Enter()
    {
        if (Interlocked.CompareExchange(ref _inUse, 1, 0) != 0)
            throw new InvalidOperationException("A routing session cannot run or serialize concurrently. Finish or dispose its active stream first.");
    }
    internal void Exit() => Volatile.Write(ref _inUse, 0);
    internal sealed record ChildSession(string AgentId, AgentSession Session);
}
