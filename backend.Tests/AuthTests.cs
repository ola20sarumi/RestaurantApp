using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using backend.Dtos;
using backend.Models;
using backend.Tests.Infrastructure;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace backend.Tests;

[Collection(ApiCollection.Name)]
public class AuthTests(ApiFactory api)
{
    [Theory]
    [InlineData("admin", "Admin123!", Roles.Admin)]
    [InlineData("cashier", "Cashier123!", Roles.Cashier)]
    [InlineData("  admin  ", "Admin123!", Roles.Admin)] // username is trimmed
    public async Task Staff_log_in_with_the_seeded_accounts(string username, string password, string role)
    {
        var response = await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { username, password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.Equal(username.Trim(), login!.Username);
        Assert.Equal(role, login.Role);
        Assert.False(string.IsNullOrEmpty(login.Token));
        Assert.InRange(login.ExpiresAt, DateTime.UtcNow.AddHours(7), DateTime.UtcNow.AddHours(9)); // Jwt:ExpiryHours is 8
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_get_the_same_answer()
    {
        // So nobody can find out which usernames exist.
        var client = api.CreateClient();
        var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "wrong" });
        var unknownUser = await client.PostAsJsonAsync("/api/auth/login", new { username = "nobody", password = "Admin123!" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal((await wrongPassword.ReadProblemAsync()).Detail, (await unknownUser.ReadProblemAsync()).Detail);
    }

    [Fact]
    public async Task Password_is_case_sensitive()
    {
        var response = await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "admin123!" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Missing_credentials_are_a_validation_error()
    {
        var response = await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { username = "", password = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.ReadProblemAsync();
        Assert.Contains("Username", problem.Errors.Keys);
        Assert.Contains("Password", problem.Errors.Keys);
    }

    [Fact]
    public async Task Token_signed_with_another_key_is_rejected()
    {
        var forged = CreateToken(Roles.Admin, "a-different-key-that-is-at-least-32-bytes-long!", DateTime.UtcNow.AddHours(1));

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetOrdersWithTokenAsync(forged)).StatusCode);
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        // Past the one minute of clock skew the API allows.
        var expired = CreateToken(Roles.Admin, DevKey, DateTime.UtcNow.AddMinutes(-5));

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetOrdersWithTokenAsync(expired)).StatusCode);
    }

    [Fact]
    public async Task Token_with_the_right_key_and_role_is_accepted()
    {
        // Checks the two tests above fail for the reason they claim, not because the test token is malformed.
        var valid = CreateToken(Roles.Cashier, DevKey, DateTime.UtcNow.AddHours(1));

        Assert.Equal(HttpStatusCode.OK, (await GetOrdersWithTokenAsync(valid)).StatusCode);
    }

    private const string DevKey = "dev-only-signing-key-change-me-outside-development-0123456789"; // appsettings.Development.json

    private static string CreateToken(string role, string key, DateTime expires) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "RestaurantApp",
            Audience = "RestaurantApp",
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.Name, "intruder"), new Claim(ClaimTypes.Role, role)]),
            NotBefore = expires.AddHours(-2),
            IssuedAt = expires.AddHours(-2),
            Expires = expires,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256),
        });

    private Task<HttpResponseMessage> GetOrdersWithTokenAsync(string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.GetAsync("/api/orders");
    }
}
