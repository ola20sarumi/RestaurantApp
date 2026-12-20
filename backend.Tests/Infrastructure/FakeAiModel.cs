using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace backend.Tests.Infrastructure;

// Stands in for an OpenAI-compatible model server (such as Ollama) at the HTTP level, so the real client code
// (Microsoft.Extensions.AI + the OpenAI client: URL, bearer key, JSON, streaming, timeouts) is exercised.
// Tests choose the next answer with Reply/ToolCall/Fail/Delay and read what the API sent from Requests.
// The e2e tests use frontend/tests/fake-ai.mjs instead, which speaks the same protocol.
public class FakeAiModel
{
    public const string Endpoint = "https://ai.test/v1";
    public const string Model = "fake-model";
    public const string ModelDigest = "sha256:fake-digest";
    public const string ApiKey = "ai-test-key";

    private Func<JsonObject, Answer> _answer = _ => new Answer("Fake reply");

    // Every request body the fake received, oldest first.
    public ConcurrentQueue<JsonObject> Requests { get; } = new();

    public void Reply(string text) => _answer = _ => new Answer(text);

    public void ToolCall(string name, string argumentsJson) => _answer = _ => new Answer(null, (name, argumentsJson));

    public void Fail(HttpStatusCode status) => _answer = _ => new Answer(null, Status: status);

    public void Delay(TimeSpan delay, string text = "Late reply") => _answer = _ => new Answer(text, Delay: delay);

    // Call at the start of each test: forgets earlier requests and goes back to the default answer.
    public void Reset()
    {
        Requests.Clear();
        _answer = _ => new Answer("Fake reply");
    }

    public HttpMessageHandler CreateHandler() => new Handler(this);

    private record Answer(
        string? Text, (string Name, string Arguments)? Tool = null, HttpStatusCode? Status = null, TimeSpan? Delay = null);

    private class Handler(FakeAiModel fake) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != ApiKey)
            {
                return Json(HttpStatusCode.Unauthorized, new { error = new { message = "Invalid API key", type = "authentication_error" } });
            }
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsoluteUri != $"{Endpoint}/chat/completions")
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "Not found" } });
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            fake.Requests.Enqueue(body);
            var answer = fake._answer(body);

            if (answer.Delay is { } delay)
            {
                await Task.Delay(delay, cancellationToken);
            }
            if (answer.Status is { } status)
            {
                return Json(status, new { error = new { message = $"Fake AI error {(int)status}", type = "server_error" } });
            }

            var stream = body["stream"]?.GetValue<bool>() == true;
            return stream ? Streamed(answer) : Json(HttpStatusCode.OK, Completion(answer));
        }

        private static object Usage => new { prompt_tokens = 12, completion_tokens = 3, total_tokens = 15 };

        private static object Completion(Answer answer) => new
        {
            id = "chatcmpl-fake",
            @object = "chat.completion",
            created = 1_700_000_000,
            model = Model,
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new
                    {
                        role = "assistant",
                        content = answer.Text,
                        tool_calls = answer.Tool is { } tool
                            ? new[] { new { id = "call-1", type = "function", function = new { name = tool.Name, arguments = tool.Arguments } } }
                            : null,
                    },
                    finish_reason = answer.Tool is null ? "stop" : "tool_calls",
                },
            },
            usage = Usage,
        };

        private static HttpResponseMessage Streamed(Answer answer)
        {
            var events = new StringBuilder();
            void Send(object chunk) => events.Append("data: ").Append(JsonSerializer.Serialize(chunk)).Append("\n\n");
            object Chunk(object[] choices, object? usage = null) => new
            {
                id = "chatcmpl-fake", @object = "chat.completion.chunk", created = 1_700_000_000, model = Model, choices, usage,
            };

            Send(Chunk([new { index = 0, delta = new { role = "assistant", content = "" }, finish_reason = (string?)null }]));
            foreach (var word in (answer.Text ?? "").Split(' '))
            {
                Send(Chunk([new { index = 0, delta = new { content = word + " " }, finish_reason = (string?)null }]));
            }
            Send(Chunk([new { index = 0, delta = new { }, finish_reason = "stop" }]));
            Send(Chunk([], Usage));
            events.Append("data: [DONE]\n\n");

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(events.ToString(), Encoding.UTF8, "text/event-stream"),
            };
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }
}
