using System.Net;
using System.Net.Http.Json;
using backend.Models;
using backend.Tests.Infrastructure;

namespace backend.Tests;

[Collection(ApiCollection.Name)]
public class OrdersTests(ApiFactory api)
{
    [Fact]
    public async Task Server_prices_the_order_and_ignores_prices_sent_by_the_client()
    {
        var burger = await api.AddProductAsync(2500m);
        var drink = await api.AddProductAsync(800.50m);

        var order = await api.CreateClient().PlaceOrderAsync(new
        {
            fulfillmentType = "DineIn",
            customerName = "  Ada  ",
            paymentMethod = "Counter",
            totalAmount = 1m, // not part of the request: must be ignored
            items = new[]
            {
                new { productId = burger.Id, quantity = 2, unitPrice = 1m },
                new { productId = drink.Id, quantity = 3, unitPrice = 1m },
            },
        });

        Assert.Equal(2 * 2500m + 3 * 800.50m, order.TotalAmount);
        Assert.Contains(order.Items, i => i.ProductId == burger.Id && i.Quantity == 2 && i.UnitPrice == 2500m);
        Assert.Contains(order.Items, i => i.ProductId == drink.Id && i.Quantity == 3 && i.UnitPrice == 800.50m);
        Assert.Equal("Ada", order.CustomerName);
        Assert.Equal(string.Empty, order.CustomerPhone); // eat-in paid at the counter stores no phone
        Assert.Equal("Pending", order.Status);
        Assert.Equal(PaymentStatuses.Unpaid, order.PaymentStatus);
        Assert.Matches("^[0-9a-f]{32}$", order.Reference);
    }

    [Fact]
    public async Task Order_keeps_the_price_it_was_placed_at_when_the_menu_price_changes()
    {
        var dish = await api.AddProductAsync(3000m);
        var placed = await api.CreateClient().PlaceOrderAsync(CounterOrder(dish.Id));

        await api.WithDbAsync(async db =>
        {
            (await db.Products.FindAsync(dish.Id))!.Price = 9999m;
            await db.SaveChangesAsync();
        });

        var cashier = await api.CreateClientAsAsync(Roles.Cashier);
        var order = await cashier.GetFromJsonAsync<Order>($"/api/orders/{placed.Id}");
        Assert.Equal(3000m, order!.TotalAmount);
        Assert.Equal(3000m, Assert.Single(order.Items).UnitPrice);
    }

    [Fact]
    public async Task Unavailable_or_unknown_products_are_rejected()
    {
        var hidden = await api.AddProductAsync(1000m, isAvailable: false);
        const int unknownId = int.MaxValue;

        var response = await api.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            fulfillmentType = "DineIn",
            customerName = "Ada",
            paymentMethod = "Counter",
            items = new[] { new { productId = hidden.Id, quantity = 1 }, new { productId = unknownId, quantity = 1 } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.ReadProblemAsync();
        Assert.Contains(hidden.Id.ToString(), problem.Detail);
        Assert.Contains(unknownId.ToString(), problem.Detail);
    }

    // Each case breaks one rule of CreateOrderRequest; the field is where the error must be reported.
    private static readonly Dictionary<string, (Func<int, object> Body, string Field)> InvalidOrders = new()
    {
        ["no name"] = (id => new { fulfillmentType = "DineIn", customerName = "", paymentMethod = "Counter", items = Item(id) }, "CustomerName"),
        ["unknown fulfillment type"] = (id => new { fulfillmentType = "Drone", customerName = "Ada", paymentMethod = "Counter", items = Item(id) }, "FulfillmentType"),
        ["unknown payment method"] = (id => new { fulfillmentType = "DineIn", customerName = "Ada", paymentMethod = "Crypto", items = Item(id) }, "PaymentMethod"),
        ["takeout without phone"] = (id => new { fulfillmentType = "Takeout", customerName = "Ada", paymentMethod = "Counter", items = Item(id) }, "CustomerPhone"),
        ["delivery without address"] = (id => new { fulfillmentType = "Delivery", customerName = "Ada", customerPhone = "08012345678", paymentMethod = "Online", items = Item(id) }, "DeliveryAddress"),
        ["delivery paid at the counter"] = (id => new { fulfillmentType = "Delivery", customerName = "Ada", customerPhone = "08012345678", deliveryAddress = "1 Marina, Lagos", paymentMethod = "Counter", items = Item(id) }, "PaymentMethod"),
        ["online without email or phone"] = (id => new { fulfillmentType = "DineIn", customerName = "Ada", paymentMethod = "Online", items = Item(id) }, "CustomerEmail"),
        ["invalid email"] = (id => new { fulfillmentType = "DineIn", customerName = "Ada", paymentMethod = "Online", customerEmail = "not-an-email", items = Item(id) }, "CustomerEmail"),
        ["invalid phone"] = (id => new { fulfillmentType = "Takeout", customerName = "Ada", customerPhone = "call me", paymentMethod = "Counter", items = Item(id) }, "CustomerPhone"),
        ["no items"] = (_ => new { fulfillmentType = "DineIn", customerName = "Ada", paymentMethod = "Counter", items = Array.Empty<object>() }, "Items"),
        ["zero quantity"] = (id => new { fulfillmentType = "DineIn", customerName = "Ada", paymentMethod = "Counter", items = new[] { new { productId = id, quantity = 0 } } }, "Items[0].Quantity"),
        ["more than 100 of one item"] = (id => new { fulfillmentType = "DineIn", customerName = "Ada", paymentMethod = "Counter", items = new[] { new { productId = id, quantity = 101 } } }, "Items[0].Quantity"),
    };

    public static TheoryData<string> InvalidOrderCases => new(InvalidOrders.Keys);

    [Theory]
    [MemberData(nameof(InvalidOrderCases))]
    public async Task Invalid_orders_are_rejected_with_a_field_error(string invalidCase)
    {
        var dish = await api.AddProductAsync(1000m);
        var (body, field) = InvalidOrders[invalidCase];

        var response = await api.CreateClient().PostAsJsonAsync("/api/orders", body(dish.Id));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.ReadProblemAsync();
        Assert.Contains(problem.Errors.Keys, key => string.Equals(key, field, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Staff_order_endpoints_need_a_staff_login()
    {
        var anonymous = api.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/orders/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync("/api/orders/1/status", "Ready")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/orders/1/mark-paid", null)).StatusCode);
    }

    [Fact]
    public async Task Order_list_hides_online_orders_until_they_are_paid()
    {
        var dish = await api.AddProductAsync(1500m);
        var customer = api.CreateClient();
        var counterOrder = await customer.PlaceOrderAsync(CounterOrder(dish.Id));
        var onlineOrder = await customer.PlaceOrderAsync(OnlineOrder(dish.Id));

        var cashier = await api.CreateClientAsAsync(Roles.Cashier);
        var orders = await cashier.GetFromJsonAsync<List<Order>>("/api/orders");

        Assert.Contains(orders!, o => o.Id == counterOrder.Id);
        Assert.DoesNotContain(orders!, o => o.Id == onlineOrder.Id);
    }

    [Fact]
    public async Task Cashier_moves_an_order_through_the_allowed_statuses()
    {
        var dish = await api.AddProductAsync(1500m);
        var order = await api.CreateClient().PlaceOrderAsync(CounterOrder(dish.Id));
        var cashier = await api.CreateClientAsAsync(Roles.Cashier);

        foreach (var status in new[] { "Preparing", "Ready", "Completed" })
        {
            var response = await cashier.PutAsJsonAsync($"/api/orders/{order.Id}/status", status);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(status, (await api.FindOrderAsync(order.Id))!.Status);
        }

        var invalid = await cashier.PutAsJsonAsync($"/api/orders/{order.Id}/status", "Eaten");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("Completed", (await api.FindOrderAsync(order.Id))!.Status);

        var missing = await cashier.PutAsJsonAsync("/api/orders/0/status", "Ready");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Cashier_marks_counter_orders_paid_but_not_online_orders()
    {
        var dish = await api.AddProductAsync(1500m);
        var customer = api.CreateClient();
        var counterOrder = await customer.PlaceOrderAsync(CounterOrder(dish.Id));
        var onlineOrder = await customer.PlaceOrderAsync(OnlineOrder(dish.Id));
        var cashier = await api.CreateClientAsAsync(Roles.Cashier);

        var paid = await cashier.PostAsync($"/api/orders/{counterOrder.Id}/mark-paid", null);
        Assert.Equal(HttpStatusCode.NoContent, paid.StatusCode);
        var stored = await api.FindOrderAsync(counterOrder.Id);
        Assert.Equal(PaymentStatuses.Paid, stored!.PaymentStatus);
        Assert.NotNull(stored.PaidAt);

        // Marking it again changes nothing.
        Assert.Equal(HttpStatusCode.NoContent, (await cashier.PostAsync($"/api/orders/{counterOrder.Id}/mark-paid", null)).StatusCode);
        Assert.Equal(stored.PaidAt, (await api.FindOrderAsync(counterOrder.Id))!.PaidAt);

        var online = await cashier.PostAsync($"/api/orders/{onlineOrder.Id}/mark-paid", null);
        Assert.Equal(HttpStatusCode.Conflict, online.StatusCode);
        Assert.Equal(PaymentStatuses.Unpaid, (await api.FindOrderAsync(onlineOrder.Id))!.PaymentStatus);
    }

    internal static object CounterOrder(int productId, int quantity = 1) => new
    {
        fulfillmentType = "DineIn",
        customerName = "Ada",
        paymentMethod = "Counter",
        items = new[] { new { productId, quantity } },
    };

    internal static object OnlineOrder(int productId, int quantity = 1, string? email = "ada@example.com", string? phone = null) => new
    {
        fulfillmentType = "DineIn",
        customerName = "Ada",
        paymentMethod = "Online",
        customerEmail = email,
        customerPhone = phone,
        items = new[] { new { productId, quantity } },
    };

    private static object[] Item(int productId) => [new { productId, quantity = 1 }];
}
