// Copyright (c) Redis, Inc.

using System.Text;
using System.Text.Json;

namespace Redis.Iris.IntentRouter;

internal static class IntentRouterValidation
{
    internal static void Identifier(string value, string prefix, string parameter)
    {
        if (value is null || value.Length != prefix.Length + 32 || !value.StartsWith(prefix, StringComparison.Ordinal) ||
            value.AsSpan(prefix.Length).ContainsAnyExcept("0123456789abcdef"))
            throw new ArgumentException($"Expected {prefix} followed by 32 lowercase hexadecimal characters.", parameter);
    }
    internal static void Name(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128 || !char.IsAsciiLetterOrDigit(name[0]) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '_' and not '-'))
            throw new ArgumentException("Intent names must contain 1-128 letters, digits, '.', '_' or '-', starting with a letter or digit.", nameof(name));
    }
    internal static void Text(string value, int max, string parameter, bool allowEmpty = false)
    {
        if (value is null || !allowEmpty && value.Length == 0 || value.EnumerateRunes().Count() > max)
            throw new ArgumentException($"Text must contain {(allowEmpty ? 0 : 1)}-{max} characters.", parameter);
    }
    internal static void Score(double? score)
    {
        if (score is { } value && (!double.IsFinite(value) || value < 0 || value > 1))
            throw new ArgumentOutOfRangeException(nameof(score), "Scores must be finite and between 0 and 1.");
    }
    internal static void Examples(IReadOnlyList<string>? examples, bool requireItems = false)
    {
        if (examples is null)
        {
            if (requireItems) throw new ArgumentNullException(nameof(examples));
            return;
        }
        if (examples.Count > 256 || requireItems && examples.Count == 0) throw new ArgumentOutOfRangeException(nameof(examples));
        foreach (var example in examples) Text(example, 2048, nameof(examples));
    }
    internal static void Configuration(string? description, IntentTarget? target, double? minScore, IReadOnlyDictionary<string, string>? metadata)
    {
        if (description is not null) Text(description, 1024, nameof(description), true);
        Score(minScore);
        if (target is not null)
        {
            Text(target.Type, 32, nameof(target));
            if (target.Type.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) throw new ArgumentException("Target type must not contain whitespace.", nameof(target));
            Text(target.Ref, 512, nameof(target));
            if (target.Args is { } args && (args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Count() > 32))
                throw new ArgumentException("Target args must be an object with at most 32 keys.", nameof(target));
        }
        if (metadata is not null)
        {
            if (metadata.Count > 32) throw new ArgumentOutOfRangeException(nameof(metadata));
            foreach (var (key, value) in metadata)
            {
                Text(key, 64, nameof(metadata));
                Text(value, 512, nameof(metadata), true);
                if (key is "type" or "ref" or "target" or "args") throw new ArgumentException("Dispatch keys belong in target, not metadata.", nameof(metadata));
            }
        }
    }
    internal static void Revision(string? revision)
    {
        if (revision is not null) Text(revision, 64, nameof(revision));
    }
}
