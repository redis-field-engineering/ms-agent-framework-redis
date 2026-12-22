// Copyright (c) Redis, Inc.

using Microsoft.Extensions.AI;
using Redis.Iris.IntentRouter;

namespace Redis.Iris.AgentFramework;

/// <summary>Classifies an invocation and authorizes a target without executing it.</summary>
/// <remarks>The allowed target registry is copied. This selector does not own its matcher or persist decisions.</remarks>
public sealed class RedisIntentSelector
{
    private readonly IIntentMatcher _matcher;
    private readonly RedisIntentSelectionOptions _options;
    private readonly HashSet<string> _targets;

    /// <summary>Creates a selector with an explicit host-owned target registry.</summary>
    public RedisIntentSelector(IIntentMatcher matcher, RedisIntentSelectionOptions options, IEnumerable<string> targets)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetType);
        if (options.TargetType.Any(char.IsWhiteSpace) || options.TargetType.Any(char.IsControl))
            throw new ArgumentException("TargetType must not contain whitespace or control characters.", nameof(options));
        RedisIntentMatchPolicy.ValidateScore(options.MinScore);
        RedisIntentMatchPolicy.ValidateScore(options.MinimumScoreMargin);
        _targets = new(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            _targets.Add(target);
        }
        if (_targets.Count == 0) throw new ArgumentException("Register at least one target.", nameof(targets));
        if (options.FallbackTarget is not null && !_targets.Contains(options.FallbackTarget))
            throw new ArgumentException("FallbackTarget must name a registered target.", nameof(options));
        _matcher = matcher;
        _options = options;
    }

    /// <summary>Matches once, validates the selected target, and applies host authorization.</summary>
    public async Task<RedisIntentRoutingDecision> SelectAsync(RedisIntentInvocationContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Messages);
        cancellationToken.ThrowIfCancellationRequested();
        var selected = _options.SelectTargetAsync is null ? null
            : await _options.SelectTargetAsync(context, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        RedisIntentRoutingDecision decision;
        if (selected is not null) decision = new(selected, RedisIntentRoutingReason.HostPolicy);
        else
        {
            var query = _options.QuerySelector is { } querySelector ? querySelector(context) : DefaultQuery(context);
            if (string.IsNullOrWhiteSpace(query)) decision = RedisIntentMatchPolicy.Fallback(_options.FallbackTarget, RedisIntentRoutingReason.NoInput);
            else
            {
                IntentMatchResult? result;
                var transientFailure = false;
                try { result = await _matcher.MatchAsync(new(query, Limit: 2, MinScore: _options.MinScore), cancellationToken).ConfigureAwait(false); }
                catch (IntentRouterException error) when (_options.FallbackOnTransientFailure && RedisIntentMatchPolicy.IsTransient(error))
                {
                    result = null;
                    transientFailure = true;
                }
                cancellationToken.ThrowIfCancellationRequested();
                decision = transientFailure
                    ? RedisIntentMatchPolicy.Fallback(_options.FallbackTarget, RedisIntentRoutingReason.ServiceFailure)
                    : RedisIntentMatchPolicy.Select(result ?? throw new RedisIntentRoutingException("The matcher returned no result."),
                        _options.TargetType, _options.MinimumScoreMargin, _options.FallbackTarget);
            }
        }
        if (!_targets.Contains(decision.Target)) throw new RedisIntentRoutingException("The routing decision names an unregistered target.");
        if (_options.AuthorizeTargetAsync is { } authorize && !await authorize(context, decision.Target, cancellationToken).ConfigureAwait(false))
            throw new RedisIntentRoutingException("The host denied access to the selected target.");
        cancellationToken.ThrowIfCancellationRequested();
        if (_options.OnSelectedAsync is { } observe) await observe(context, decision, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return decision;
    }

    private static string? DefaultQuery(RedisIntentInvocationContext context)
    {
        if (context.Messages.Any(m => m.Role == ChatRole.Tool || m.Contents.Any(c => c is not TextContent)))
            throw new NotSupportedException("Configure a trusted query or target policy for tool/approval continuations and multimodal input.");
        return context.Messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text;
    }
}
