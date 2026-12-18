// Copyright (c) Redis, Inc.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redis.Iris.IntentRouter;

/// <summary>A classification request. Omitting MinScore preserves intent-specific and router thresholds.</summary>
public sealed record IntentMatchRequest(string Query, int? Limit = null, double? MinScore = null);

/// <summary>Ranked matches. An empty Items collection is a successful no-match result.</summary>
public sealed record IntentMatchResult([property: JsonRequired] IReadOnlyList<IntentMatch> Items);

/// <summary>A matching intent. Score measures similarity, not a calibrated probability.</summary>
public sealed record IntentMatch([property: JsonRequired] string Name, [property: JsonRequired] double Score, IntentTarget? Target = null,
    string? Description = null, IReadOnlyDictionary<string, string>? Metadata = null,
    IntentMatchedExample? MatchedExample = null);

/// <summary>Stored dispatch information; Args are configuration, not extracted user parameters.</summary>
public sealed record IntentTarget([property: JsonRequired] string Type, [property: JsonRequired] string Ref, JsonElement? Args = null);

/// <summary>The example responsible for a match.</summary>
public sealed record IntentMatchedExample(string ExampleId, string Text);

/// <summary>A complete intent definition for bulk authoring.</summary>
public sealed record IntentDefinition(string Name, IReadOnlyList<string>? Examples = null,
    string? Description = null, IntentTarget? Target = null, double? MinScore = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>A full replacement of an intent, including its examples. Omitted fields are not preserved.</summary>
public sealed record IntentUpsertRequest(IReadOnlyList<string>? Examples = null,
    string? Description = null, IntentTarget? Target = null, double? MinScore = null,
    IReadOnlyDictionary<string, string>? Metadata = null, string? ExpectedRevision = null);

/// <summary>An intent's configuration. Read examples separately using ListExamplesAsync.</summary>
public sealed record IntentRecord([property: JsonRequired] string Name, [property: JsonRequired] string Revision, [property: JsonRequired] int ExampleCount,
    [property: JsonRequired] DateTimeOffset CreatedAt, [property: JsonRequired] DateTimeOffset UpdatedAt, string? Description = null,
    IntentTarget? Target = null, double? MinScore = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>An example belonging to one intent.</summary>
public sealed record IntentExample([property: JsonRequired] string ExampleId, [property: JsonRequired] string IntentName, [property: JsonRequired] string Text);

/// <summary>One page. Pass NextCursor to the next list call until it is null.</summary>
public sealed record IntentPage<T>([property: JsonRequired] IReadOnlyList<T> Items, string? NextCursor = null);

/// <summary>Router health, including dependency checks.</summary>
public sealed record IntentRouterHealth([property: JsonRequired] bool Ok, [property: JsonRequired] IReadOnlyList<IntentRouterHealthCheck> Checks);

/// <summary>One service dependency's health.</summary>
public sealed record IntentRouterHealthCheck(string Name, bool Ok, string? Message = null);

/// <summary>Distinguishes an omitted patch field from an explicitly supplied value, including null.</summary>
public readonly struct IntentPatchField<T>
{
    private IntentPatchField(T value) { Value = value; IsSpecified = true; }
    /// <summary>Whether to include this field in the patch.</summary>
    public bool IsSpecified { get; }
    /// <summary>The supplied value; a null value clears a nullable field.</summary>
    public T? Value { get; }
    /// <summary>Includes a value in the patch. Use Set(null) to clear a nullable field.</summary>
    public static IntentPatchField<T> Set(T value) => new(value);
}

/// <summary>A merge patch. Fields default to omitted; explicit null clears them. Metadata replaces the entire map.</summary>
public sealed class IntentUpdateRequest
{
    /// <summary>Description change.</summary>
    public IntentPatchField<string?> Description { get; init; }
    /// <summary>Dispatch target change.</summary>
    public IntentPatchField<IntentTarget?> Target { get; init; }
    /// <summary>Threshold change; null restores inheritance.</summary>
    public IntentPatchField<double?> MinScore { get; init; }
    /// <summary>Replacement metadata.</summary>
    public IntentPatchField<IReadOnlyDictionary<string, string>?> Metadata { get; init; }
    /// <summary>Revision read before editing. A stale revision fails with HTTP 412.</summary>
    public string? ExpectedRevision { get; init; }
}
