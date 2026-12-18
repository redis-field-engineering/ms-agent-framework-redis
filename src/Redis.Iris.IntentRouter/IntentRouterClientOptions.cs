// Copyright (c) Redis, Inc.

namespace Redis.Iris.IntentRouter;

/// <summary>Connection settings for one router. Credentials are supplied separately.</summary>
public sealed class IntentRouterClientOptions
{
    /// <summary>Data-plane base URL, optionally with a gateway prefix, without the /iris/data/v1 route.</summary>
    public required Uri Endpoint { get; init; }
    /// <summary>Router identifier, rtr_ followed by 32 lowercase hexadecimal characters.</summary>
    public required string RouterId { get; init; }

    internal Uri GetBaseUri()
    {
        ArgumentNullException.ThrowIfNull(Endpoint);
        if (!Endpoint.IsAbsoluteUri || Endpoint.Scheme != Uri.UriSchemeHttps && Endpoint.Scheme != Uri.UriSchemeHttp ||
            Endpoint.Scheme == Uri.UriSchemeHttp && !Endpoint.IsLoopback ||
            Endpoint.UserInfo.Length != 0 || Endpoint.Query.Length != 0 || Endpoint.Fragment.Length != 0)
            throw new ArgumentException("Use an absolute HTTPS endpoint without credentials, query, or fragment. HTTP is allowed only on loopback.");
        IntentRouterValidation.Identifier(RouterId, "rtr_", nameof(RouterId));
        return new Uri(Endpoint.AbsoluteUri.TrimEnd('/') + "/");
    }
}

/// <summary>Supplies the current router-scoped bearer credential for each request.</summary>
public interface IIntentRouterCredentialProvider
{
    /// <summary>Gets an agent key from trusted host configuration.</summary>
    ValueTask<string> GetCredentialAsync(CancellationToken cancellationToken = default);
}

/// <summary>A fixed router-scoped agent key. Use read access for runtime matching.</summary>
public sealed class FixedIntentRouterCredentialProvider : IIntentRouterCredentialProvider
{
    private readonly string _credential;
    /// <summary>Creates a provider without reading environment variables.</summary>
    public FixedIntentRouterCredentialProvider(string credential)
    {
        Validate(credential);
        _credential = credential;
    }
    /// <inheritdoc />
    public ValueTask<string> GetCredentialAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_credential);
    }
    internal static void Validate(string credential)
    {
        if (string.IsNullOrWhiteSpace(credential) || credential.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("A nonempty agent key without whitespace or control characters is required.");
    }
}
