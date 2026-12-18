// Copyright (c) Redis, Inc.

using System.Net;

namespace Redis.Iris.IntentRouter;

/// <summary>A sanitized service or transport failure, distinct from a successful empty match.</summary>
public sealed class IntentRouterException : Exception
{
    /// <summary>Creates an exception without storing request text, credentials, or service response bodies.</summary>
    public IntentRouterException(string operation, HttpStatusCode? statusCode = null, string? problemType = null, TimeSpan? retryAfter = null)
        : base($"Intent Router operation '{operation}' failed" + (statusCode is null ? "." : $" (HTTP {(int)statusCode})."))
    {
        Operation = operation;
        StatusCode = statusCode;
        ProblemType = problemType;
        RetryAfter = retryAfter;
    }
    /// <summary>Operation that failed.</summary>
    public string Operation { get; }
    /// <summary>HTTP status, or null for a transport or invalid-response failure.</summary>
    public HttpStatusCode? StatusCode { get; }
    /// <summary>RFC 9457 problem type when it is a recognized /errors/ identifier.</summary>
    public string? ProblemType { get; }
    /// <summary>Server retry guidance, when supplied.</summary>
    public TimeSpan? RetryAfter { get; }
}
