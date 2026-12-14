using System.Net;
using System.Net.Http.Json;
using backend.Models;
using backend.Tests.Infrastructure;

namespace backend.Tests;

[Collection(ApiCollection.Name)]
public class MenuTests(ApiFactory api)
{
    [Fact]
    public async Task Customers_see_available_products_only()
    {
        var available = await api.AddProductAsync(1000m);
        var hidden = await api.AddProductAsync(1000m, isAvailable: false);

        var products = await api.CreateClient().GetFromJsonAsync<List<Product>>("/api/products");

        Assert.Contains(products!, p => p.Id == available.Id);
        Assert.DoesNotContain(products!, p => p.Id == hidden.Id);
    }

    [Fact]
    public async Task Only_admins_can_list_unavailable_products()
    {
        var hidden = await api.AddProductAsync(1000m, isAvailable: false);
        const string url = "/api/products?includeUnavailable=true";

        Assert.Equal(HttpStatusCode.Forbidden, (await api.CreateClient().GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.CreateClientAsAsync(Roles.Cashier)).GetAsync(url)).StatusCode);

        var admin = await api.CreateClientAsAsync(Roles.Admin);
        Assert.Contains(await admin.GetFromJsonAsync<List<Product>>(url) ?? [], p => p.Id == hidden.Id);
    }

    [Fact]
    public async Task Only_admins_can_change_the_menu()
    {
        var product = await api.AddProductAsync(1000m);
        var body = ProductBody("Pepper soup", 4500m, product.CategoryId);
        var cashier = await api.CreateClientAsAsync(Roles.Cashier);

        foreach (var (client, expected) in new[] { (api.CreateClient(), HttpStatusCode.Unauthorized), (cashier, HttpStatusCode.Forbidden) })
        {
            Assert.Equal(expected, (await client.PostAsJsonAsync("/api/products", body)).StatusCode);
            Assert.Equal(expected, (await client.PutAsJsonAsync($"/api/products/{product.Id}", body)).StatusCode);
            Assert.Equal(expected, (await client.DeleteAsync($"/api/products/{product.Id}")).StatusCode);
            Assert.Equal(expected, (await client.PostAsJsonAsync("/api/categories", new { name = "Soups" })).StatusCode);
            Assert.Equal(expected, (await client.PutAsJsonAsync($"/api/categories/{product.CategoryId}", new { name = "Soups" })).StatusCode);
            Assert.Equal(expected, (await client.DeleteAsync($"/api/categories/{product.CategoryId}")).StatusCode);
        }

        var unchanged = await api.WithDbAsync(db => db.Products.FindAsync(product.Id).AsTask());
        Assert.Equal(product.Name, unchanged!.Name);
    }

    [Fact]
    public async Task Admin_adds_and_edits_a_product()
    {
        var existing = await api.AddProductAsync(1000m);
        var admin = await api.CreateClientAsAsync(Roles.Admin);

        var created = await admin.PostAsJsonAsync("/api/products", ProductBody("  Pepper soup  ", 4500m, existing.CategoryId));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var product = await created.Content.ReadFromJsonAsync<Product>();
        Assert.Equal("Pepper soup", product!.Name);
        Assert.Equal(4500m, product.Price);

        var updated = await admin.PutAsJsonAsync($"/api/products/{product.Id}", ProductBody("Pepper soup", 5000m, existing.CategoryId, isAvailable: false));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var stored = await api.WithDbAsync(db => db.Products.FindAsync(product.Id).AsTask());
        Assert.Equal(5000m, stored!.Price);
        Assert.False(stored.IsAvailable);
    }

    [Theory]
    [InlineData("", 1000, "Name")]
    [InlineData("Soup", 0, "Price")]
    [InlineData("Soup", 1000001, "Price")]
    public async Task Invalid_products_are_rejected(string name, int price, string field)
    {
        var existing = await api.AddProductAsync(1000m);
        var admin = await api.CreateClientAsAsync(Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/products", ProductBody(name, price, existing.CategoryId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, (await response.ReadProblemAsync()).Errors.Keys);
    }

    [Fact]
    public async Task Product_needs_an_existing_category()
    {
        var admin = await api.CreateClientAsAsync(Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/products", ProductBody("Soup", 1000m, int.MaxValue));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("does not exist", (await response.ReadProblemAsync()).Detail);
    }

    [Fact]
    public async Task Ordered_products_cannot_be_deleted_so_order_history_survives()
    {
        var ordered = await api.AddProductAsync(1000m);
        var neverOrdered = await api.AddProductAsync(1000m);
        await api.CreateClient().PlaceOrderAsync(OrdersTests.CounterOrder(ordered.Id));
        var admin = await api.CreateClientAsAsync(Roles.Admin);

        var refused = await admin.DeleteAsync($"/api/products/{ordered.Id}");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("unavailable", (await refused.ReadProblemAsync()).Detail);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/products/{neverOrdered.Id}")).StatusCode);
        Assert.Null(await api.WithDbAsync(db => db.Products.FindAsync(neverOrdered.Id).AsTask()));
    }

    [Fact]
    public async Task Categories_with_products_cannot_be_deleted()
    {
        var product = await api.AddProductAsync(1000m);
        var admin = await api.CreateClientAsAsync(Roles.Admin);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/categories/{product.CategoryId}")).StatusCode);

        var empty = await admin.PostAsJsonAsync("/api/categories", new { name = $"Empty {Guid.NewGuid():N}" });
        var category = await empty.Content.ReadFromJsonAsync<Category>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/categories/{category!.Id}")).StatusCode);
    }

    [Fact]
    public async Task Category_names_are_unique()
    {
        var admin = await api.CreateClientAsAsync(Roles.Admin);
        var name = $"Grills {Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/categories", new { name })).StatusCode);

        var duplicate = await admin.PostAsJsonAsync("/api/categories", new { name = $"  {name}  " });

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    private static object ProductBody(string name, decimal price, int categoryId, bool isAvailable = true) =>
        new { name, price, categoryId, isAvailable, description = "Test dish" };
}
