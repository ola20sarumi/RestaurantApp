using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using backend.AI;
using backend.Tests.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace backend.Tests;

// The IChatClient every AI feature will use (backend/AI), against FakeAiModel at the HTTP level. These tests cover the
// controls docs/ai-threat-model.md asks of this step: a timeout, no retries, one exception type for every failure,
// the model and digest in config and logs, and logs that never contain prompt or reply text.
[Collection(ApiCollection.Name)]
public class AiChatClientTests(ApiFactory factory)
{
    private IChatClient Chat()
    {
        factory.Ai.Reset();
        return factory.Services.GetRequiredService<IChatClient>();
    }

    [Fact]
    public async Task Sends_the_conversation_to_the_configured_model_and_returns_its_reply()
    {
        var chat = Chat();
        factory.Ai.Reply("Jollof rice is our favourite.");

        var response = await chat.GetResponseAsync(
        [
            new ChatMessage(ChatRole.System, "You are a waiter."),
            new ChatMessage(ChatRole.User, "What do you recommend?"),
        ]);

        Assert.Equal("Jollof rice is our favourite.", response.Text);
        Assert.Equal(12, response.Usage?.InputTokenCount);
        var request = Assert.Single(factory.Ai.Requests);
        Assert.Equal(FakeAiModel.Model, request["model"]!.GetValue<string>());
        var messages = request["messages"]!.AsArray();
        Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
        Assert.Equal("What do you recommend?", TextOf(messages[1]!["content"]!));
    }

    // Message content is sent either as a string or as a list of parts ({ "type": "text", "text": ... }).
    private static string TextOf(JsonNode content) => content is JsonArray parts
        ? string.Concat(parts.Select(part => part!["text"]?.GetValue<string>()))
        : content.GetValue<string>();

    [Fact]
    public async Task Returns_the_tools_the_model_asks_to_call_without_running_them()
    {
        var chat = Chat();
        factory.Ai.ToolCall("search_menu", """{"query":"rice"}""");
        var ran = false;
        var searchMenu = AIFunctionFactory.Create((string query) => { ran = true; return "[]"; }, "search_menu");

        var response = await chat.GetResponseAsync("Anything with rice?", new ChatOptions { Tools = [searchMenu] });

        var call = Assert.Single(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        Assert.Equal("search_menu", call.Name);
        Assert.Equal("rice", call.Arguments?["query"]?.ToString());
        // Tools only run where a feature decides to run them (after validating the arguments), never automatically.
        Assert.False(ran);
        var tools = Assert.Single(factory.Ai.Requests)["tools"]!.AsArray();
        Assert.Equal("search_menu", tools[0]!["function"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Streams_a_reply()
    {
        var chat = Chat();
        factory.Ai.Reply("Your order is on its way");

        var text = "";
        await foreach (var update in chat.GetStreamingResponseAsync("Where is my food?"))
        {
            text += update.Text;
        }

        Assert.Equal("Your order is on its way", text.Trim());
        Assert.True(Assert.Single(factory.Ai.Requests)["stream"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Logs_the_model_digest_tokens_and_tool_names_but_never_the_text()
    {
        var chat = Chat();
        var secret = $"Ada Okafor 0803{Random.Shared.Next(1_000_000, 9_999_999)}";

        factory.Ai.Reply($"Hello {secret}, here is your order.");
        await chat.GetResponseAsync($"My name is {secret}");
        factory.Ai.ToolCall("get_order_status", JsonSerializer.Serialize(new { note = secret }));
        await chat.GetResponseAsync($"Order for {secret}", new ChatOptions
        {
            Tools = [AIFunctionFactory.Create((string note) => "", "get_order_status")],
        });
        factory.Ai.Reply($"Streaming to {secret}");
        await foreach (var _ in chat.GetStreamingResponseAsync($"Stream for {secret}"))
        {
        }

        var aiLogs = factory.Logs.Entries.Where(e => e.Category == typeof(SafeLoggingChatClient).FullName).ToList();
        Assert.Contains(aiLogs, e => e.Message.Contains($"model {FakeAiModel.Model} (digest {FakeAiModel.ModelDigest})")
            && e.Message.Contains("tokens in 12 out 3") && e.Message.Contains("streamed False"));
        Assert.Contains(aiLogs, e => e.Message.Contains("tool calls [get_order_status]"));
        Assert.Contains(aiLogs, e => e.Message.Contains("streamed True") && e.Message.Contains("tokens in 12 out 3"));
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains(secret) || (e.Exception?.ToString().Contains(secret) ?? false));
    }

    [Fact]
    public async Task A_model_that_takes_too_long_fails_with_AiUnavailableException_after_the_timeout()
    {
        var chat = Chat();
        factory.Ai.Delay(TimeSpan.FromSeconds(10)); // the test API's timeout is 2 s

        var stopwatch = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<AiUnavailableException>(() => chat.GetResponseAsync("Hello"));

        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(6));
        Assert.Contains("no answer within 2 s", error.Message);
        Assert.Single(factory.Ai.Requests); // not retried
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_provider_error_fails_with_AiUnavailableException_and_is_not_retried(HttpStatusCode status)
    {
        var chat = Chat();
        factory.Ai.Fail(status);

        await Assert.ThrowsAsync<AiUnavailableException>(() => chat.GetResponseAsync("Hello"));
        await Assert.ThrowsAsync<AiUnavailableException>(async () =>
        {
            await foreach (var _ in chat.GetStreamingResponseAsync("Hello"))
            {
            }
        });

        Assert.Equal(2, factory.Ai.Requests.Count); // one each, no retries
    }

    [Fact]
    public async Task A_call_the_caller_cancels_is_reported_as_cancelled_not_as_unavailable()
    {
        var chat = Chat();
        factory.Ai.Delay(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var error = await Record.ExceptionAsync(() => chat.GetResponseAsync("Hello", cancellationToken: cancellation.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(error);
    }

    [Fact]
    public void The_startup_log_names_the_model_but_not_the_key()
    {
        _ = factory.Services; // makes sure the API has started

        Assert.Contains(factory.Logs.Entries, e =>
            e.Message.Contains($"AI: model {FakeAiModel.Model} (digest {FakeAiModel.ModelDigest}) at {FakeAiModel.Endpoint}"));
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains(FakeAiModel.ApiKey));
    }
}

// Without AI:Endpoint and AI:Model, AI is off: the IChatClient fails every call the way an unreachable model does.
public class AiNotConfiguredTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("http://localhost:11434/v1", "")]
    [InlineData("", "llama3.2")]
    [InlineData("not a url", "llama3.2")]
    public async Task Every_call_fails_with_AiUnavailableException(string? endpoint, string? model)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AI:Endpoint"] = endpoint, ["AI:Model"] = model })
            .Build();
        using var services = new ServiceCollection().AddLogging().AddAi(configuration).BuildServiceProvider();
        var chat = services.GetRequiredService<IChatClient>();

        Assert.IsType<UnconfiguredChatClient>(chat);
        var error = await Assert.ThrowsAsync<AiUnavailableException>(() => chat.GetResponseAsync("Hello"));
        Assert.Contains("not configured", error.Message);
        Assert.Throws<AiUnavailableException>(() => chat.GetStreamingResponseAsync("Hello"));
    }
}
