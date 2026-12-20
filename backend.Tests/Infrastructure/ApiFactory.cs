using System.Net.Http.Headers;
using System.Net.Http.Json;
using backend.AI;
using backend.Data;
using backend.Dtos;
using backend.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace backend.Tests.Infrastructure;

// Runs the real API in memory (routing, validation, auth, controllers, EF Core) against a separate SQL Server
// database, which is deleted and recreated from the migrations once per test run. Paystack is replaced by FakePaystack
// and the AI model by FakeAiModel; every log line is collected in Logs.
// The Development environment supplies the JWT key, CORS origins and the seeded staff accounts, as in the e2e tests.
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string PaystackSecretKey = "sk_test_backend_tests";

    // TEST_CONNECTION_STRING overrides the default (local SQL Server, Windows auth); CI points it at a container.
    public static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_CONNECTION_STRING") is { Length: > 0 } connectionString
            ? connectionString
            : "Server=localhost;Database=RestaurantDb_Tests;Trusted_Connection=True;TrustServerCertificate=True";

    public FakePaystack Paystack { get; } = new();

    public FakeAiModel Ai { get; } = new();

    public CapturedLogs Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // Added last, so these win over appsettings, user secrets and environment variables.
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = ConnectionString,
            ["Paystack:SecretKey"] = PaystackSecretKey,
            ["Paystack:BaseUrl"] = FakePaystack.BaseUrl,
            ["Paystack:CallbackUrl"] = "http://localhost:4200/order/{reference}",
            ["Paystack:Currency"] = "NGN",
            ["Paystack:PhoneOnlyEmailDomain"] = "example.com",
            ["AI:Endpoint"] = FakeAiModel.Endpoint,
            ["AI:Model"] = FakeAiModel.Model,
            ["AI:ModelDigest"] = FakeAiModel.ModelDigest,
            ["AI:ApiKey"] = FakeAiModel.ApiKey,
            ["AI:TimeoutSeconds"] = "2",
            [$"AI:Features:{AiFeatures.OrderingAssistant}"] = "true",
            [$"AI:Features:{AiProbeController.OnFeature}"] = "true",
        }));

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));

        builder.ConfigureServices(services =>
        {
            services.AddHttpClient<PaystackClient>().ConfigurePrimaryHttpMessageHandler(Paystack.CreateHandler);
            services.AddHttpClient(AiServiceCollectionExtensions.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(Ai.CreateHandler);
            // Test-only endpoints, such as the stand-in AI feature in AiProbeController.
            services.AddControllers().AddApplicationPart(typeof(ApiFactory).Assembly);
        });
    }

    public async ValueTask InitializeAsync()
    {
        await WithDbAsync(async db =>
        {
            // The database is deleted below, so refuse anything that doesn't look like a test database.
            var database = db.Database.GetDbConnection().Database;
            if (!database.EndsWith("_Tests", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"The backend tests delete their database, so its name must end in \"_Tests\" (got \"{database}\").");
            }

            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync(); // also runs SeedData: the sample menu and the dev staff accounts
        });
    }

    public async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    // A client signed in as the seeded staff account with this role (credentials from appsettings.Development.json).
    public async Task<HttpClient> CreateClientAsAsync(string role)
    {
        var account = Services.GetRequiredService<IConfiguration>()
            .GetSection("StaffAccounts").GetChildren()
            .First(a => a["Role"] == role);

        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = account["Username"]!, Password = account["Password"]! });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.Token);
        return client;
    }
}

// One API and one database for all tests. Test classes in the same collection run one after another.
[CollectionDefinition(Name)]
public class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Api";
}
