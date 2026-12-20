using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace backend.AI;

public static class AiServiceCollectionExtensions
{
    // Name of the HttpClient the model calls go through; tests replace its handler with a fake model.
    public const string HttpClientName = "AI";

    // Registers the one IChatClient every AI feature uses. Features depend on IChatClient only, never on a provider's
    // SDK, so the model or provider can change in configuration alone.
    public static IServiceCollection AddAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AiOptions>(configuration.GetSection(AiOptions.SectionName));

        // Per-feature switches ([AiFeature] on endpoints), and a 503 problem-details answer whenever the model fails.
        services.AddSingleton<AiFeatureSwitch>();
        services.Configure<MvcOptions>(mvc => mvc.Filters.Add<AiUnavailableExceptionFilter>());

        // The timeout is enforced by the OpenAI client (NetworkTimeout), so the HttpClient's own is turned off.
        services.AddHttpClient(HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);

        services.AddSingleton<IChatClient>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<AiOptions>>().Value;
            if (!options.IsConfigured)
            {
                return new UnconfiguredChatClient();
            }

            var httpClient = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName);
            var openAi = new OpenAIClient(
                // Ollama ignores the key, but the client requires one.
                new ApiKeyCredential(options.ApiKey is { Length: > 0 } key ? key : "unused"),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(options.Endpoint),
                    NetworkTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
                    // No retries: a customer is waiting, and retrying a slow or overloaded model makes both worse.
                    RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
                    Transport = new HttpClientPipelineTransport(httpClient),
                });

            // The first layer added is the outermost: personal data is masked before anything else sees the messages.
            return new ChatClientBuilder(openAi.GetChatClient(options.Model).AsIChatClient())
                .Use(inner => new PrivacyChatClient(inner))
                .Use(inner => new SafeLoggingChatClient(
                    inner, provider.GetRequiredService<ILogger<SafeLoggingChatClient>>(), options))
                .Build(provider);
        });

        return services;
    }

    // Logs once at startup which model the API will use (never the key), or that AI is switched off.
    public static void LogAiConfiguration(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<AiOptions>>().Value;
        if (options.IsConfigured)
        {
            app.Logger.LogInformation("AI: model {Model} (digest {ModelDigest}) at {Endpoint}, timeout {TimeoutSeconds} s",
                options.Model, options.ModelDigest is { Length: > 0 } digest ? digest : "not set",
                options.Endpoint, options.TimeoutSeconds);
        }
        else
        {
            app.Logger.LogInformation("AI is not configured (AI:Endpoint and AI:Model are empty); AI features are off.");
        }
    }
}
