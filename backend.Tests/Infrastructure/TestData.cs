using System.Net.Http.Json;
using backend.Models;
using Microsoft.AspNetCore.Http;

namespace backend.Tests.Infrastructure;

// Helpers that put data straight into the test database, each with unique names so tests never depend on each other.
public static class TestData
{
    public static Task<Product> AddProductAsync(this ApiFactory api, decimal price, bool isAvailable = true) =>
        api.WithDbAsync(async db =>
        {
            var product = new Product
            {
                Name = $"Dish {Guid.NewGuid():N}",
                Price = price,
                IsAvailable = isAvailable,
                Category = new Category { Name = $"Category {Guid.NewGuid():N}" },
            };
            db.Products.Add(product);
            await db.SaveChangesAsync();
            return product;
        });

    // An order with a chosen date and status, for the reports (the API always stamps new orders with the current time).
    public static Task<Order> AddOrderAsync(
        this ApiFactory api, DateTime orderDateUtc, string status, string fulfillmentType,
        params (Product Product, int Quantity)[] items) =>
        api.WithDbAsync(async db =>
        {
            var order = new Order
            {
                OrderDate = orderDateUtc,
                Status = status,
                Reference = Guid.NewGuid().ToString("N"),
                FulfillmentType = fulfillmentType,
                CustomerName = "Report test",
                PaymentMethod = PaymentMethods.Counter,
                Items = items.Select(i => new OrderItem
                {
                    ProductId = i.Product.Id,
                    Quantity = i.Quantity,
                    UnitPrice = i.Product.Price,
                }).ToList(),
            };
            order.TotalAmount = order.Items.Sum(i => i.UnitPrice * i.Quantity);
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            return order;
        });

    public static Task<Order?> FindOrderAsync(this ApiFactory api, int id) =>
        api.WithDbAsync(db => db.Orders.FindAsync(id).AsTask());

    // Places an order through the API the way the checkout page does.
    public static async Task<Order> PlaceOrderAsync(this HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/orders", request);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Order>())!;
    }

    public static async Task<HttpValidationProblemDetails> ReadProblemAsync(this HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!;
    }
}
