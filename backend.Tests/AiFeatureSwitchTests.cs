using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using backend.AI;
using backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace backend.Tests;

// AI is optional (docs/ai-threat-model.md, rule 7): each feature has a config switch, and when it's off, AI isn't
// configured, or the model fails, its endpoints answer 503 problem details and the rest of the API works as before.
// AiProbeController (test-only) stands in for an AI feature: "on" is switched on in ApiFactory, "off" is not.
[Collection(ApiCollection.Name)]
public class AiFeatureSwitchTests(ApiFactory factory)
{
    private HttpClient Client()
    {
        factory.Ai.Reset();
        return factory.CreateClient();
    }

    private static async Task AssertUnavailableAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(503, problem?.Status);
        Assert.Equal(AiUnavailableExceptionFilter.Detail, problem?.Detail);
    }

    [Fact]
    public async Task A_switched_on_feature_calls_the_model()
    {
        var client = Client();
        factory.Ai.Reply("Welcome!");

        var response = await client.PostAsync("/api/test/ai-probe/on", null);

        response.EnsureSuccessStatusCode();
        Assert.Equal("Welcome!", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_switched_off_feature_answers_503_without_calling_the_model()
    {
        var client = Client();

        await AssertUnavailableAsync(await client.PostAsync("/api/test/ai-probe/off", null));

        Assert.Empty(factory.Ai.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_model_error_answers_503_without_passing_on_the_providers_message(HttpStatusCode status)
    {
        var client = Client();
        factory.Ai.Fail(status);

        var response = await client.PostAsync("/api/test/ai-probe/on", null);

        await AssertUnavailableAsync(response);
        Assert.DoesNotContain("Fake AI error", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_model_that_takes_too_long_answers_503_after_the_timeout()
    {
        var client = Client();
        factory.Ai.Delay(TimeSpan.FromSeconds(10)); // the test API's timeout is 2 s

        var stopwatch = Stopwatch.StartNew();
        var response = await client.PostAsync("/api/test/ai-probe/on", null);

        await AssertUnavailableAsync(response);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(6));
    }

    [Fact]
    public async Task The_rest_of_the_API_works_while_the_model_is_down()
    {
        var client = Client();
        factory.Ai.Fail(HttpStatusCode.ServiceUnavailable);
        await AssertUnavailableAsync(await client.PostAsync("/api/test/ai-probe/on", null));

        (await client.GetAsync("/api/categories")).EnsureSuccessStatusCode();
        (await client.GetAsync("/api/products")).EnsureSuccessStatusCode();
        var dish = await factory.AddProductAsync(1500m);
        var order = await client.PlaceOrderAsync(new
        {
            fulfillmentType = "DineIn",
            customerName = "No AI needed",
            paymentMethod = "Counter",
            items = new[] { new { productId = dish.Id, quantity = 2 } },
        });
        Assert.Equal(3000m, order.TotalAmount);
    }

    [Fact]
    public async Task Lists_which_AI_features_are_on()
    {
        var features = await Client().GetFromJsonAsync<Dictionary<string, bool>>("/api/ai/features");

        Assert.Equal(new Dictionary<string, bool> { ["orderingAssistant"] = true }, features);
    }

    [Fact]
    public async Task A_feature_can_be_switched_off_without_a_restart()
    {
        var client = Client();
        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
        var key = $"AI:Features:{AiProbeController.OnFeature}";
        try
        {
            configuration[key] = "false";
            configuration.Reload();
            await AssertUnavailableAsync(await client.PostAsync("/api/test/ai-probe/on", null));
        }
        finally
        {
            configuration[key] = "true";
            configuration.Reload();
        }

        (await client.PostAsync("/api/test/ai-probe/on", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Without_AI_configured_every_feature_is_off_whatever_its_switch_says()
    {
        factory.Ai.Reset();
        // Same API with no model set; the switches from ApiFactory (OrderingAssistant, TestProbe) are still true.
        await using var unconfigured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?> { ["AI:Model"] = "" })));
        var client = unconfigured.CreateClient();

        await AssertUnavailableAsync(await client.PostAsync("/api/test/ai-probe/on", null));
        var features = await client.GetFromJsonAsync<Dictionary<string, bool>>("/api/ai/features");
        Assert.False(features!["orderingAssistant"]);
        Assert.Empty(factory.Ai.Requests);
    }
}
