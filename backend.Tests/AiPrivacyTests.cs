using System.Text.Json;
using backend.AI;
using backend.Models;
using backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace backend.Tests;

// The privacy rule (docs/ai-threat-model.md, rule 4): customer names, phone numbers, emails and addresses never reach
// a model or the AI logs.
[Collection(ApiCollection.Name)]
public class AiPrivacyTests(ApiFactory factory)
{
    // A real order with unique contact details, placed through the API, read back with its products.
    private async Task<(Order Order, string[] PersonalDetails)> PlaceDeliveryOrderAsync()
    {
        var unique = Random.Shared.Next(1_000_000, 9_999_999);
        var name = $"Chiamaka Privacy{unique}";
        var phone = $"0803{unique}";
        var email = $"chiamaka.{unique}@example.com";
        var address = $"{unique} Allen Avenue, Ikeja";

        var dish = await factory.AddProductAsync(2500m);
        var placed = await factory.CreateClient().PlaceOrderAsync(new
        {
            fulfillmentType = "Delivery",
            customerName = name,
            customerPhone = phone,
            customerEmail = email,
            deliveryAddress = address,
            paymentMethod = "Online",
            items = new[] { new { productId = dish.Id, quantity = 2 } },
        });
        var order = await factory.WithDbAsync(db =>
            db.Orders.Include(o => o.Items).ThenInclude(i => i.Product).SingleAsync(o => o.Id == placed.Id));
        return (order, [name, phone, email, address, order.Reference]);
    }

    [Fact]
    public async Task The_AI_order_view_holds_the_order_but_none_of_the_customers_details()
    {
        var (order, personalDetails) = await PlaceDeliveryOrderAsync();

        var view = AiOrderView.From(order);
        var json = JsonSerializer.Serialize(view);

        Assert.Equal(5000m, view.TotalAmount);
        Assert.Equal(2, Assert.Single(view.Items).Quantity);
        Assert.Equal("Delivery", view.FulfillmentType);
        foreach (var detail in personalDetails)
        {
            Assert.DoesNotContain(detail, json);
        }
    }

    [Fact]
    public void The_AI_order_view_has_no_property_for_personal_details()
    {
        // A guard for later changes: adding one of these properties to AiOrderView must be a deliberate decision.
        string[] personal = [nameof(Order.CustomerName), nameof(Order.CustomerPhone), nameof(Order.CustomerEmail),
            nameof(Order.DeliveryAddress), nameof(Order.Reference), nameof(Order.Id), nameof(Order.PaystackReference)];

        var properties = typeof(AiOrderView).GetProperties().Select(p => p.Name)
            .Concat(typeof(AiOrderViewItem).GetProperties().Select(p => p.Name));

        Assert.Empty(properties.Intersect(personal));
    }

    [Fact]
    public async Task Phone_numbers_and_emails_a_customer_types_never_reach_the_model_or_the_logs()
    {
        var (_, personalDetails) = await PlaceDeliveryOrderAsync();
        var (name, phone, email) = (personalDetails[0], personalDetails[1], personalDetails[2]);
        factory.Ai.Reset();
        var chat = factory.Services.GetRequiredService<IChatClient>();

        var conversation = new List<ChatMessage>
        {
            new(ChatRole.System, "You are a waiter."),
            new(ChatRole.User, $"Hi, call me on {phone} or +234 {phone[1..4]} {phone[4..7]} {phone[7..]}, or email {email}.")
            {
                AuthorName = "Chiamaka",
            },
        };
        await chat.GetResponseAsync(conversation);
        await foreach (var _ in chat.GetStreamingResponseAsync(conversation))
        {
        }

        var sent = string.Join("\n", factory.Ai.Requests.Select(r => r.ToJsonString()));
        Assert.Equal(2, factory.Ai.Requests.Count);
        Assert.DoesNotContain(phone, sent);
        Assert.DoesNotContain(phone[4..7] + " " + phone[7..], sent);
        Assert.DoesNotContain(email, sent);
        Assert.DoesNotContain("Chiamaka", sent); // the AuthorName is dropped
        Assert.Contains(PersonalDataMasker.PhonePlaceholder, sent);
        Assert.Contains(PersonalDataMasker.EmailPlaceholder, sent);
        Assert.Contains("You are a waiter.", sent); // our own messages are untouched

        // The caller's conversation itself is left as it was.
        Assert.Contains(phone, conversation[1].Text);
        Assert.Equal("Chiamaka", conversation[1].AuthorName);

        foreach (var detail in new[] { name, phone, email })
        {
            Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains(detail));
        }
    }
}

// What the masker must replace, and what it must leave alone (prices, quantities, order references).
public class PersonalDataMaskerTests
{
    private const string Phone = PersonalDataMasker.PhonePlaceholder;
    private const string Email = PersonalDataMasker.EmailPlaceholder;

    [Theory]
    [InlineData("08031234567")]
    [InlineData("0803 123 4567")]
    [InlineData("0803-123-4567")]
    [InlineData("+2348031234567")]
    [InlineData("+234 803 123 4567")]
    [InlineData("(0803) 123 4567")]
    [InlineData("0803.123.4567")]
    public void Masks_phone_numbers(string phone) =>
        Assert.Equal($"Call me on {Phone} please", PersonalDataMasker.Mask($"Call me on {phone} please"));

    [Theory]
    [InlineData("ada@example.com")]
    [InlineData("ada.okafor+food@mail.example.co.uk")]
    [InlineData("ADA_99@Example.NG")]
    [InlineData("08031234567@example.com")] // how Paystack payers who gave only a phone number are emailed
    public void Masks_email_addresses(string email) =>
        Assert.Equal($"Email {Email} for the receipt", PersonalDataMasker.Mask($"Email {email} for the receipt"));

    [Theory]
    [InlineData("I'd like 2 jollof rice and 3 chapman")]
    [InlineData("Is the ₦3,500 platter enough for 4 people?")]
    [InlineData("Our budget is 1,500,000 for the party")]
    [InlineData("2 x 3500 and 1 x 1200")]
    [InlineData("My order is 3f2a9c81d7e64b0a9c1234567890abcd")] // a 32-character order reference
    [InlineData("Deliver at 18:30 on 24/12/2026")]
    [InlineData("Table 12, 7 guests")]
    public void Leaves_ordinary_restaurant_text_alone(string text) =>
        Assert.Equal(text, PersonalDataMasker.Mask(text));
}
