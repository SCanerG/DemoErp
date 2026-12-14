// "Beni hatırla" testleri: telefondaki sesli asistan için uzun ömürlü oturum, yine de kullanıcı pasifleşince geçersiz.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demo.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Demo.Api.Tests;

public sealed class RememberMeTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Remember_me_lasts_thirty_days_but_is_revoked_when_the_user_is_deactivated()
    {
        var email = $"remember-{Guid.NewGuid():N}@example.com";
        const string password = "RememberMePassword123!";
        Assert.True((await fixture.Client.PostAsJsonAsync("/api/auth/register", new { name = "Patron", email, password }, Ct)).IsSuccessStatusCode);

        var normal = await (await fixture.Client.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.InRange(normal.GetProperty("expiresAt").GetDateTimeOffset() - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(50), TimeSpan.FromMinutes(70));

        var remembered = await (await fixture.Client.PostAsJsonAsync("/api/auth/login", new { email, password, rememberMe = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.InRange(remembered.GetProperty("expiresAt").GetDateTimeOffset() - DateTimeOffset.UtcNow, TimeSpan.FromDays(29), TimeSpan.FromDays(31));

        using var client = fixture.App.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", remembered.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/products", Ct)).StatusCode);
        using (var scope = fixture.App.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Where(u => u.Email == email)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/products", Ct)).StatusCode);
    }
}
