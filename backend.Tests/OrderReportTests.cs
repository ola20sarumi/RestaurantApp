using System.Net;
using System.Net.Http.Json;
using backend.Dtos;
using backend.Models;
using backend.Tests.Infrastructure;

namespace backend.Tests;

// Every test uses its own dates in 2001, so its orders are the only ones in the report's range.
[Collection(ApiCollection.Name)]
public class OrderReportTests(ApiFactory api)
{
    [Fact]
    public async Task Report_is_for_admins_only()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/orders/report")).StatusCode);

        var cashier = await api.CreateClientAsAsync(Roles.Cashier);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync("/api/orders/report")).StatusCode);
    }

    [Fact]
    public async Task Revenue_counts_completed_orders_and_unfinished_orders_are_left_out()
    {
        var rice = await api.AddProductAsync(1000m);
        var drink = await api.AddProductAsync(500m);
        var noon = new DateTime(2001, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        await api.AddOrderAsync(noon, "Completed", CreateOrderRequest.DineIn, (rice, 2));
        await api.AddOrderAsync(noon, "Completed", CreateOrderRequest.Delivery, (drink, 1));
        await api.AddOrderAsync(noon, "Cancelled", CreateOrderRequest.Takeout, (rice, 1));
        await api.AddOrderAsync(noon, "Pending", CreateOrderRequest.DineIn, (rice, 5));
        await api.AddOrderAsync(noon, "Ready", CreateOrderRequest.DineIn, (rice, 5));

        var report = await GetReportAsync("from=2001-01-10&to=2001-01-10");

        Assert.Equal(2, report.CompletedOrders);
        Assert.Equal(1, report.CancelledOrders);
        Assert.Equal(2500m, report.Revenue);
        Assert.Equal(3, report.ItemsSold);

        Assert.Equal(
            [
                new FulfillmentSummary(CreateOrderRequest.DineIn, 1, 0, 2000m),
                new FulfillmentSummary(CreateOrderRequest.Takeout, 0, 1, 0m),
                new FulfillmentSummary(CreateOrderRequest.Delivery, 1, 0, 500m),
            ],
            report.ByFulfillment);

        // Most sold first; cancelled and unfinished orders don't count.
        Assert.Equal(
            [new ProductSales(rice.Id, rice.Name, 2, 2000m), new ProductSales(drink.Id, drink.Name, 1, 500m)],
            report.Products);
    }

    [Fact]
    public async Task Every_day_in_the_range_gets_a_row_even_without_orders()
    {
        var dish = await api.AddProductAsync(700m);
        await api.AddOrderAsync(new DateTime(2001, 3, 2, 9, 0, 0, DateTimeKind.Utc), "Completed", CreateOrderRequest.Takeout, (dish, 3));

        var report = await GetReportAsync("from=2001-03-01&to=2001-03-03");

        Assert.Equal(
            [
                new DaySummary(new DateOnly(2001, 3, 1), 0, 0, 0m),
                new DaySummary(new DateOnly(2001, 3, 2), 1, 0, 2100m),
                new DaySummary(new DateOnly(2001, 3, 3), 0, 0, 0m),
            ],
            report.Days);
    }

    [Fact]
    public async Task Days_follow_the_requested_time_zone()
    {
        // 23:30 UTC on 1 February is 00:30 on 2 February in Lagos (UTC+1).
        var dish = await api.AddProductAsync(1000m);
        await api.AddOrderAsync(new DateTime(2001, 2, 1, 23, 30, 0, DateTimeKind.Utc), "Completed", CreateOrderRequest.DineIn, (dish, 1));

        Assert.Equal(1, (await GetReportAsync("from=2001-02-01&to=2001-02-01")).CompletedOrders);
        Assert.Equal(0, (await GetReportAsync("from=2001-02-01&to=2001-02-01&timeZone=Africa/Lagos")).CompletedOrders);
        Assert.Equal(1, (await GetReportAsync("from=2001-02-02&to=2001-02-02&timeZone=Africa/Lagos")).CompletedOrders);
    }

    [Theory]
    [InlineData("from=2001-05-02&to=2001-05-01", "on or after")]
    [InlineData("from=2001-01-01&to=2002-01-02", "at most 366 days")]
    [InlineData("timeZone=Mars/Olympus_Mons", "Unknown time zone")]
    public async Task Invalid_ranges_are_rejected(string query, string message)
    {
        var admin = await api.CreateClientAsAsync(Roles.Admin);

        var response = await admin.GetAsync($"/api/orders/report?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, (await response.ReadProblemAsync()).Detail);
    }

    private async Task<OrderReport> GetReportAsync(string query)
    {
        var admin = await api.CreateClientAsAsync(Roles.Admin);
        return (await admin.GetFromJsonAsync<OrderReport>($"/api/orders/report?{query}"))!;
    }
}
