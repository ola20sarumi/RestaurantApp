using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace backend.Tests.Infrastructure;

// Stands in for the two Paystack endpoints PaystackClient calls, at the HTTP level, so the real client code
// (JSON shapes, the bearer key, error handling) is exercised. Tests set what /transaction/verify reports with
// SetTransaction and read what /transaction/initialize received from Initialized.
public class FakePaystack
{
    public const string BaseUrl = "https://paystack.test/";

    private readonly ConcurrentDictionary<string, JsonObject> _transactions = new();

    // Bodies sent to /transaction/initialize, keyed by transaction reference.
    public ConcurrentDictionary<string, JsonObject> Initialized { get; } = new();

    public void SetTransaction(string reference, string status, long amount, string currency = "NGN") =>
        _transactions[reference] = new JsonObject
        {
            ["reference"] = reference,
            ["status"] = status,
            ["amount"] = amount,
            ["currency"] = currency,
        };

    public HttpMessageHandler CreateHandler() => new Handler(this);

    private class Handler(FakePaystack paystack) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != ApiFactory.PaystackSecretKey)
            {
                return Reply(HttpStatusCode.Unauthorized, new { status = false, message = "Invalid key" });
            }

            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/transaction/initialize")
            {
                var body = (await request.Content!.ReadFromJsonAsync<JsonObject>(cancellationToken))!;
                var reference = body["reference"]!.GetValue<string>();
                paystack.Initialized[reference] = body;
                return Reply(HttpStatusCode.OK, new
                {
                    status = true,
                    message = "Authorization URL created",
                    data = new { authorization_url = $"https://checkout.paystack.test/{reference}" },
                });
            }

            const string verifyPrefix = "/transaction/verify/";
            if (request.Method == HttpMethod.Get && path.StartsWith(verifyPrefix))
            {
                var reference = Uri.UnescapeDataString(path[verifyPrefix.Length..]);
                return paystack._transactions.TryGetValue(reference, out var transaction)
                    ? Reply(HttpStatusCode.OK, new { status = true, message = "Verification successful", data = transaction })
                    : Reply(HttpStatusCode.NotFound, new { status = false, message = "Transaction reference not found" });
            }

            return Reply(HttpStatusCode.NotFound, new { status = false, message = $"No fake for {request.Method} {path}" });
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, object body) =>
            new(status) { Content = JsonContent.Create(body, options: JsonSerializerOptions.Web) };
    }
}
