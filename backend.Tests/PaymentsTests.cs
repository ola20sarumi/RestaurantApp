using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using backend.Dtos;
using backend.Models;
using backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace backend.Tests;

// An online order only becomes Paid when Paystack confirms a successful transaction for exactly its total
// and currency, through /verify or the signed webhook; never on the browser's word.
[Collection(ApiCollection.Name)]
public class PaymentsTests(ApiFactory api)
{
    [Fact]
    public async Task Initialize_sends_the_total_in_kobo_and_returns_the_checkout_url()
    {
        var dish = await api.AddProductAsync(1234.56m);
        var customer = api.CreateClient();
        var order = await customer.PlaceOrderAsync(OrdersTests.OnlineOrder(dish.Id, quantity: 2));

        var response = await customer.PostAsync($"/api/payments/{order.Reference}/initialize", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await response.Content.ReadFromJsonAsync<InitializePaymentResponse>();
        var transactionReference = (await api.FindOrderAsync(order.Id))!.PaystackReference!;
        Assert.StartsWith($"{order.Reference}-", transactionReference);
        Assert.Equal($"https://checkout.paystack.test/{transactionReference}", payment!.AuthorizationUrl);

        var sent = api.Paystack.Initialized[transactionReference];
        Assert.Equal(246912, sent["amount"]!.GetValue<long>()); // ₦2,469.12
        Assert.Equal("NGN", sent["currency"]!.GetValue<string>());
        Assert.Equal("ada@example.com", sent["email"]!.GetValue<string>());
        Assert.Equal($"http://localhost:4200/order/{order.Reference}", sent["callback_url"]!.GetValue<string>());
    }

    [Fact]
    public async Task Phone_only_payers_get_a_placeholder_email()
    {
        var dish = await api.AddProductAsync(1000m);
        var customer = api.CreateClient();
        var order = await customer.PlaceOrderAsync(OrdersTests.OnlineOrder(dish.Id, email: null, phone: "+234 801 234 5678"));

        await customer.PostAsync($"/api/payments/{order.Reference}/initialize", null);

        var transactionReference = (await api.FindOrderAsync(order.Id))!.PaystackReference!;
        Assert.Equal("2348012345678@example.com", api.Paystack.Initialized[transactionReference]["email"]!.GetValue<string>());
    }

    [Fact]
    public async Task Initialize_refuses_orders_that_cannot_be_paid_online()
    {
        var dish = await api.AddProductAsync(1000m);
        var customer = api.CreateClient();
        var counterOrder = await customer.PlaceOrderAsync(OrdersTests.CounterOrder(dish.Id));
        var cancelledOrder = await customer.PlaceOrderAsync(OrdersTests.OnlineOrder(dish.Id));
        await api.WithDbAsync(async db =>
        {
            (await db.Orders.FindAsync(cancelledOrder.Id))!.Status = "Cancelled";
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Conflict, (await customer.PostAsync($"/api/payments/{counterOrder.Reference}/initialize", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PostAsync($"/api/payments/{cancelledOrder.Reference}/initialize", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.PostAsync($"/api/payments/{new string('0', 32)}/initialize", null)).StatusCode);
    }

    [Fact]
    public async Task Verify_marks_the_order_paid_when_paystack_confirms_the_full_amount()
    {
        var (order, transactionReference) = await StartOnlinePaymentAsync(2000m);
        api.Paystack.SetTransaction(transactionReference, "success", 200000);

        var tracking = await VerifyAsync(order.Reference, transactionReference);

        Assert.Equal(PaymentStatuses.Paid, tracking.PaymentStatus);
        var stored = await api.FindOrderAsync(order.Id);
        Assert.Equal(PaymentStatuses.Paid, stored!.PaymentStatus);
        Assert.NotNull(stored.PaidAt);
        Assert.Equal(transactionReference, stored.PaystackReference);

        // Now that it's paid, the cashier sees it.
        var cashier = await api.CreateClientAsAsync(Roles.Cashier);
        Assert.Contains(await cashier.GetFromJsonAsync<List<Order>>("/api/orders") ?? [], o => o.Id == order.Id);
    }

    [Theory]
    [InlineData("failed", 200000, "NGN")]
    [InlineData("abandoned", 200000, "NGN")]
    [InlineData("success", 199999, "NGN")] // one kobo short
    [InlineData("success", 100, "NGN")]
    [InlineData("success", 200000, "USD")]
    public async Task Verify_leaves_the_order_unpaid_unless_the_payment_matches(string status, long amount, string currency)
    {
        var (order, transactionReference) = await StartOnlinePaymentAsync(2000m);
        api.Paystack.SetTransaction(transactionReference, status, amount, currency);

        var tracking = await VerifyAsync(order.Reference, transactionReference);

        Assert.Equal(PaymentStatuses.Unpaid, tracking.PaymentStatus);
        Assert.Equal(PaymentStatuses.Unpaid, (await api.FindOrderAsync(order.Id))!.PaymentStatus);
    }

    [Fact]
    public async Task Verify_ignores_a_transaction_that_belongs_to_another_order()
    {
        // A customer can't mark their order paid by pointing ?trxref at someone else's successful payment.
        var (cheapOrder, cheapReference) = await StartOnlinePaymentAsync(2000m);
        var (order, _) = await StartOnlinePaymentAsync(2000m);
        api.Paystack.SetTransaction(cheapReference, "success", 200000);

        var tracking = await VerifyAsync(order.Reference, cheapReference);

        Assert.Equal(PaymentStatuses.Unpaid, tracking.PaymentStatus);
        Assert.Equal(PaymentStatuses.Unpaid, (await api.FindOrderAsync(order.Id))!.PaymentStatus);
        Assert.Equal(PaymentStatuses.Unpaid, (await api.FindOrderAsync(cheapOrder.Id))!.PaymentStatus);
    }

    [Fact]
    public async Task Order_tracking_leaves_out_contact_details()
    {
        var (order, _) = await StartOnlinePaymentAsync(1000m);

        var response = await api.CreateClient().PostAsync($"/api/payments/{order.Reference}/verify", null);

        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("ada@example.com", json);
        Assert.DoesNotContain("customerEmail", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("customerPhone", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("deliveryAddress", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Webhook_with_a_valid_signature_marks_the_order_paid_once()
    {
        var (order, transactionReference) = await StartOnlinePaymentAsync(1500m);
        var body = ChargeSuccess(transactionReference, 150000);

        Assert.Equal(HttpStatusCode.OK, (await SendWebhookAsync(body, Sign(body))).StatusCode);
        var paid = await api.FindOrderAsync(order.Id);
        Assert.Equal(PaymentStatuses.Paid, paid!.PaymentStatus);

        // Paystack retries webhooks; a repeat changes nothing.
        Assert.Equal(HttpStatusCode.OK, (await SendWebhookAsync(body, Sign(body))).StatusCode);
        Assert.Equal(paid.PaidAt, (await api.FindOrderAsync(order.Id))!.PaidAt);
    }

    [Fact]
    public async Task Webhook_rejects_a_missing_or_wrong_signature()
    {
        var (order, transactionReference) = await StartOnlinePaymentAsync(1500m);
        var body = ChargeSuccess(transactionReference, 150000);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWebhookAsync(body, signature: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWebhookAsync(body, "not-hex")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWebhookAsync(body, Sign(body, "sk_test_someone_else"))).StatusCode);
        // Signed, but the body was changed afterwards.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWebhookAsync(body.Replace("150000", "1"), Sign(body))).StatusCode);

        Assert.Equal(PaymentStatuses.Unpaid, (await api.FindOrderAsync(order.Id))!.PaymentStatus);
    }

    [Fact]
    public async Task Webhook_for_the_wrong_amount_is_acknowledged_but_does_not_mark_the_order_paid()
    {
        var (order, transactionReference) = await StartOnlinePaymentAsync(1500m);
        var body = ChargeSuccess(transactionReference, 100);

        Assert.Equal(HttpStatusCode.OK, (await SendWebhookAsync(body, Sign(body))).StatusCode);
        Assert.Equal(PaymentStatuses.Unpaid, (await api.FindOrderAsync(order.Id))!.PaymentStatus);
    }

    [Fact]
    public async Task Online_payment_is_switched_off_without_a_secret_key()
    {
        using var withoutPaystack = api.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?> { ["Paystack:SecretKey"] = "" })));
        var dish = await api.AddProductAsync(1000m);
        var customer = withoutPaystack.CreateClient();
        var order = await customer.PlaceOrderAsync(OrdersTests.OnlineOrder(dish.Id));

        var response = await customer.PostAsync($"/api/payments/{order.Reference}/initialize", null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("pay at the counter", (await response.ReadProblemAsync()).Detail);
    }

    private async Task<(Order Order, string TransactionReference)> StartOnlinePaymentAsync(decimal price)
    {
        var dish = await api.AddProductAsync(price);
        var customer = api.CreateClient();
        var order = await customer.PlaceOrderAsync(OrdersTests.OnlineOrder(dish.Id));
        var response = await customer.PostAsync($"/api/payments/{order.Reference}/initialize", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (order, (await api.FindOrderAsync(order.Id))!.PaystackReference!);
    }

    private async Task<OrderTracking> VerifyAsync(string orderReference, string transactionReference)
    {
        var response = await api.CreateClient().PostAsync(
            $"/api/payments/{orderReference}/verify?trxref={Uri.EscapeDataString(transactionReference)}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderTracking>())!;
    }

    private Task<HttpResponseMessage> SendWebhookAsync(string body, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (signature != null) request.Headers.Add("x-paystack-signature", signature);
        return api.CreateClient().SendAsync(request);
    }

    private static string ChargeSuccess(string reference, long amount) => JsonSerializer.Serialize(new
    {
        @event = "charge.success",
        data = new { reference, status = "success", amount, currency = "NGN" },
    });

    // What Paystack does: HMAC-SHA512 of the raw body with the secret key, as lowercase hex.
    private static string Sign(string body, string secretKey = ApiFactory.PaystackSecretKey) =>
        Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(body)));
}
