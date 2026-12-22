// Copyright (c) Redis, Inc.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework;

/// <summary>A native Agent Framework agent that classifies turns with Iris and delegates to registered specialist agents.</summary>
/// <remarks>
/// Does not own or dispose the matcher or specialists. Does not write RAM history itself.
/// Agent targets with nonempty args are rejected: argument extraction or application-specific dispatch belongs in host code.
/// </remarks>
public sealed class RedisIntentRoutingAgent : AIAgent
{
    /// <summary>Activity source for routing runs. Spans contain reasons, not prompts, intent names, or target references.</summary>
    public const string ActivitySourceName = "Redis.Iris.AgentFramework.IntentRouting";
    private static readonly ActivitySource ActivitySource = new(ActivitySourceName);
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);
    private readonly IIntentMatcher _matcher;
    private readonly RedisIntentRoutingOptions _options;
    private readonly Dictionary<string, AIAgent> _agents;

    /// <summary>Creates a routing agent. The target registry is copied so later dictionary mutations cannot change dispatch.</summary>
    public RedisIntentRoutingAgent(IIntentMatcher matcher, RedisIntentRoutingOptions options)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Id);
        ArgumentNullException.ThrowIfNull(options.Agents);
        if (options.Agents.Count == 0) throw new ArgumentException("Register at least one target agent.", nameof(options));
        RedisIntentMatchPolicy.ValidateScore(options.MinScore);
        RedisIntentMatchPolicy.ValidateScore(options.MinimumScoreMargin);
        _matcher = matcher;
        _options = options;
        _agents = new(StringComparer.Ordinal);
        foreach (var (target, agent) in options.Agents)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            ArgumentNullException.ThrowIfNull(agent);
            _agents.Add(target, agent);
        }
        if (options.FallbackTarget is not null && !_agents.ContainsKey(options.FallbackTarget))
            throw new ArgumentException("FallbackTarget must name a registered agent.", nameof(options));
    }

    /// <inheritdoc />
    protected override string? IdCore => _options.Id;
    /// <inheritdoc />
    public override string? Name => _options.Name ?? _options.Id;
    /// <inheritdoc />
    public override string? Description => _options.Description;

    /// <inheritdoc />
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<AgentSession>(new RedisIntentRoutingSession(Id));
    }

    /// <inheritdoc />
    protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null,
        AgentRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var routingSession = GetSession(session);
        routingSession.Enter();
        using var activity = ActivitySource.StartActivity("intent.route");
        try
        {
            var context = new RedisIntentRoutingContext(messages.ToArray(), routingSession, options);
            var dispatch = await PrepareAsync(context, cancellationToken).ConfigureAwait(false);
            activity?.SetTag("redis.iris.routing.reason", dispatch.Decision.Reason.ToString());
            var response = await dispatch.Agent.RunAsync(context.Messages, dispatch.Session, options, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Complete(routingSession, dispatch.Decision);
            return response;
        }
        catch { activity?.SetStatus(ActivityStatusCode.Error); throw; }
        finally { routingSession.Exit(); }
    }

    /// <inheritdoc />
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages,
        AgentSession? session = null, AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var routingSession = GetSession(session);
        routingSession.Enter();
        using var activity = ActivitySource.StartActivity("intent.route");
        var completed = false;
        try
        {
            var context = new RedisIntentRoutingContext(messages.ToArray(), routingSession, options);
            var dispatch = await PrepareAsync(context, cancellationToken).ConfigureAwait(false);
            activity?.SetTag("redis.iris.routing.reason", dispatch.Decision.Reason.ToString());
            await foreach (var update in dispatch.Agent.RunStreamingAsync(context.Messages, dispatch.Session, options, cancellationToken).ConfigureAwait(false))
                yield return update;
            cancellationToken.ThrowIfCancellationRequested();
            Complete(routingSession, dispatch.Decision);
            completed = true;
        }
        finally
        {
            if (!completed) activity?.SetStatus(ActivityStatusCode.Error);
            routingSession.Exit();
        }
    }

    private async Task<Dispatch> PrepareAsync(RedisIntentRoutingContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var selected = _options.SelectTargetAsync is null ? null : await _options.SelectTargetAsync(context, cancellationToken).ConfigureAwait(false);
        RedisIntentRoutingDecision decision;
        if (selected is not null) decision = new(selected, RedisIntentRoutingReason.HostPolicy);
        else
        {
            var query = _options.QuerySelector is { } selector ? selector(context) : context.Messages.LastOrDefault(message => message.Role == ChatRole.User)?.Text;
            if (string.IsNullOrWhiteSpace(query)) decision = Fallback(RedisIntentRoutingReason.NoInput);
            else
            {
                IntentMatchResult? result;
                var serviceFailure = false;
                try { result = await _matcher.MatchAsync(new(query, Limit: 2, MinScore: _options.MinScore), cancellationToken).ConfigureAwait(false); }
                catch (IntentRouterException exception) when (_options.FallbackOnTransientFailure && RedisIntentMatchPolicy.IsTransient(exception)) { result = null; serviceFailure = true; }
                cancellationToken.ThrowIfCancellationRequested();
                decision = serviceFailure ? Fallback(RedisIntentRoutingReason.ServiceFailure)
                    : SelectMatch(result ?? throw new RedisIntentRoutingException("The matcher returned no result."));
            }
        }

        if (!_agents.TryGetValue(decision.Target, out var agent)) throw new RedisIntentRoutingException("The routing decision names an unregistered target.");
        if (_options.AuthorizeTargetAsync is { } authorize && !await authorize(context, decision.Target, cancellationToken).ConfigureAwait(false))
            throw new RedisIntentRoutingException("The host denied access to the selected target.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!context.Session.Children.TryGetValue(decision.Target, out var child))
        {
            child = new(agent.Id, await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false));
            context.Session.Children.Add(decision.Target, child);
        }
        if (child.AgentId != agent.Id) throw new RedisIntentRoutingException("The registered specialist identity has changed; migrate the session explicitly.");
        return new(agent, child.Session, decision);
    }

    private RedisIntentRoutingDecision SelectMatch(IntentMatchResult result) =>
        RedisIntentMatchPolicy.Select(result, "agent", _options.MinimumScoreMargin, _options.FallbackTarget);

    private RedisIntentRoutingDecision Fallback(RedisIntentRoutingReason reason) =>
        RedisIntentMatchPolicy.Fallback(_options.FallbackTarget, reason);

    private RedisIntentRoutingSession GetSession(AgentSession? session) => session switch
    {
        null => new(Id),
        RedisIntentRoutingSession routing when routing.RouterAgentId == Id => routing,
        _ => throw new ArgumentException("Use a session created or restored by this routing agent.", nameof(session)),
    };

    private static void Complete(RedisIntentRoutingSession session, RedisIntentRoutingDecision decision)
    {
        session.ActiveTarget = decision.Target;
        session.LastDecision = decision;
    }

    /// <inheritdoc />
    protected override async ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var routing = GetSession(session);
        routing.Enter();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var children = new Dictionary<string, ChildSnapshot>(StringComparer.Ordinal);
            foreach (var (target, child) in routing.Children)
            {
                if (!_agents.TryGetValue(target, out var agent) || child.AgentId != agent.Id)
                    throw new RedisIntentRoutingException("A specialist required by the session is missing or has changed identity.");
                children.Add(target, new(agent.Id, await agent.SerializeSessionAsync(child.Session, jsonSerializerOptions, cancellationToken).ConfigureAwait(false)));
            }
            return JsonSerializer.SerializeToElement(new SessionSnapshot(1, Id, routing.ActiveTarget,
                JsonSerializer.SerializeToElement(routing.StateBag, jsonSerializerOptions), children), SnapshotOptions);
        }
        finally { routing.Exit(); }
    }

    /// <inheritdoc />
    protected override async ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = serializedState.Deserialize<SessionSnapshot>(SnapshotOptions)
            ?? throw new JsonException("Missing routing session snapshot.");
        if (snapshot.Version != 1 || snapshot.RouterAgentId != Id || snapshot.Children is null ||
            snapshot.StateBag.ValueKind != JsonValueKind.Object ||
            snapshot.ActiveTarget is not null && !snapshot.Children.ContainsKey(snapshot.ActiveTarget))
            throw new JsonException("Invalid or incompatible routing session snapshot.");
        // Validate the entire registry before asking any child to restore state.
        foreach (var (target, child) in snapshot.Children)
            if (child is null || !_agents.TryGetValue(target, out var agent) || agent.Id != child.AgentId)
                throw new RedisIntentRoutingException("A specialist required by the snapshot is missing or has changed identity.");
        var stateBag = snapshot.StateBag.Deserialize<AgentSessionStateBag>(jsonSerializerOptions)
            ?? throw new JsonException("Missing routing state bag.");
        var session = new RedisIntentRoutingSession(Id, stateBag) { ActiveTarget = snapshot.ActiveTarget };
        foreach (var (target, child) in snapshot.Children)
            session.Children.Add(target, new(child.AgentId, await _agents[target].DeserializeSessionAsync(child.State, jsonSerializerOptions, cancellationToken).ConfigureAwait(false)));
        return session;
    }

    private sealed record Dispatch(AIAgent Agent, AgentSession Session, RedisIntentRoutingDecision Decision);
    private sealed record ChildSnapshot([property: JsonRequired] string AgentId, [property: JsonRequired] JsonElement State);
    private sealed record SessionSnapshot([property: JsonRequired] int Version, [property: JsonRequired] string RouterAgentId,
        string? ActiveTarget, [property: JsonRequired] JsonElement StateBag, [property: JsonRequired] Dictionary<string, ChildSnapshot> Children);
}
