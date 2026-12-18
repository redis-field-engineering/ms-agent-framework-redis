// Copyright (c) Redis, Inc.

using Microsoft.Extensions.DependencyInjection;

namespace Redis.Iris.IntentRouter;

/// <summary>Registers the router data-plane client with a credential-safe HTTP transport.</summary>
public static class IntentRouterServiceCollectionExtensions
{
    /// <summary>Registers IRedisIntentRouterClient and IIntentMatcher. Configure Timeout through the returned HTTP builder.</summary>
    public static IHttpClientBuilder AddRedisIntentRouter(this IServiceCollection services,
        IntentRouterClientOptions options, IIntentRouterCredentialProvider credentials)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentials);
        options.GetBaseUri();
        services.AddTransient<IIntentMatcher>(provider => provider.GetRequiredService<IRedisIntentRouterClient>());
        return services.AddHttpClient("Redis.Iris.IntentRouter")
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RedactLoggedHeaders(["Authorization"])
            .AddTypedClient<IRedisIntentRouterClient>((http, _) => new RedisIntentRouterClient(http, options, credentials));
    }
}
