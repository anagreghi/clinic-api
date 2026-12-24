using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Dashboard;
using ClinicApi.Protection;
using ClinicApi.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicApi.Tests;

public sealed class PasswordTests : IDisposable
{
    private readonly ApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    private WebApplicationFactory<Program> With(params (string Key, string Value)[] settings) =>
        _api.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
        });

    [Fact]
    public async Task Password_shorter_than_15_characters_disables_the_account()
    {
        var shortPassword = RandomNumberGenerator.GetHexString(14);
        var longEnough = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", shortPassword), ("Dashboard:Passwords:marina", longEnough));
        using var http = app.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.LoginAsync("admin", shortPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("marina", longEnough)).StatusCode);
        // a disabled password isn't even sent to the breach check
        Assert.DoesNotContain(shortPassword, _api.Pwned.Checked);
    }

    [Fact]
    public async Task Password_longer_than_128_characters_disables_the_account()
    {
        var tooLong = RandomNumberGenerator.GetHexString(129);
        using var app = With(("Dashboard:Password", tooLong));
        using var http = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.LoginAsync("admin", tooLong)).StatusCode);
        Assert.Empty(app.Services.GetRequiredService<StaffAccounts>().Enabled);
    }

    [Fact]
    public async Task Exactly_15_characters_with_no_composition_rules_is_accepted()
    {
        var lowercaseOnly = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz", 15);
        using var app = With(("Dashboard:Password", lowercaseOnly));
        using var http = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("admin", lowercaseOnly)).StatusCode);
    }

    [Fact]
    public async Task Breached_password_is_disabled_on_startup_and_the_others_keep_working()
    {
        var breached = ApiFactory.NewPassword();
        var safe = ApiFactory.NewPassword();
        _api.Pwned.Breached.Add(breached);
        using var app = With(("Dashboard:Password", breached), ("Dashboard:Passwords:rafael", safe));
        using var http = app.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.LoginAsync("admin", breached)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("rafael", safe)).StatusCode);
        Assert.Contains(breached, _api.Pwned.Checked);
        Assert.Contains(safe, _api.Pwned.Checked);
        Assert.Equal(["rafael"], app.Services.GetRequiredService<StaffAccounts>().Enabled);
    }

    // ---- lockout per account ----

    [Fact]
    public async Task Ten_wrong_passwords_lock_password_sign_in_for_15_minutes()
    {
        var password = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", password));
        using var http = app.CreateClient();

        for (var i = 1; i < LoginProtection.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.LoginAsync("admin", $"wrong-{i}")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.LoginAsync("admin", "wrong-10")).StatusCode);

        // even the right password is refused while locked
        var locked = await http.LoginAsync("Admin", password);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Contains("paused for 15 minutes", await locked.Content.ReadAsStringAsync());

        _api.Clock.Advance(LoginProtection.Duration - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.LoginAsync("admin", password)).StatusCode);
        _api.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("admin", password)).StatusCode);
    }

    [Fact]
    public async Task Failures_spread_over_more_than_15_minutes_do_not_lock()
    {
        var password = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", password));
        using var http = app.CreateClient();

        for (var i = 0; i < 15; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.LoginAsync("admin", "wrong")).StatusCode);
            _api.Clock.Advance(TimeSpan.FromMinutes(2));
        }
        Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("admin", password)).StatusCode);
    }

    [Fact]
    public async Task Lockout_of_one_account_does_not_affect_another()
    {
        var admin = ApiFactory.NewPassword();
        var marina = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", admin), ("Dashboard:Passwords:marina", marina));
        using var http = app.CreateClient();

        for (var i = 0; i < LoginProtection.MaxFailures; i++)
            await http.LoginAsync("admin", "wrong");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.LoginAsync("admin", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("marina", marina)).StatusCode);
    }

    [Fact]
    public async Task Username_that_does_not_exist_gets_exactly_the_same_answers()
    {
        var password = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", password));
        using var http = app.CreateClient();

        // the same status, title and message every time (only the per-request traceId differs)
        async Task<List<(HttpStatusCode, string?, string?)>> AttemptsAsync(string username)
        {
            var answers = new List<(HttpStatusCode, string?, string?)>();
            for (var i = 0; i < LoginProtection.MaxFailures + 1; i++)
            {
                var response = await http.LoginAsync(username, "wrong-" + i);
                using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                answers.Add((response.StatusCode, problem.RootElement.GetProperty("title").GetString(),
                    problem.RootElement.GetProperty("detail").GetString()));
            }
            return answers;
        }

        var real = await AttemptsAsync("admin");
        var madeUp = await AttemptsAsync("nobody");
        Assert.Equal(real, madeUp);
        Assert.Equal(HttpStatusCode.TooManyRequests, madeUp[^1].Item1);
    }

    [Fact]
    public async Task Per_ip_limit_still_applies_to_the_login()
    {
        var password = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", password), ("Dashboard:LoginsPerMinute", "5"));
        using var http = app.CreateClient();

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await http.LoginAsync("admin", password)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.LoginAsync("admin", password)).StatusCode);
    }

    [Fact]
    public async Task Wrong_passwords_on_reauthentication_count_towards_the_lockout()
    {
        var password = ApiFactory.NewPassword();
        using var app = With(("Dashboard:Password", password));
        using var http = app.CreateClient();
        await http.SignInAsync("admin", password);

        for (var i = 1; i < LoginProtection.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await http.ReauthenticateAsync("wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.ReauthenticateAsync("wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.ReauthenticateAsync(password)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.LoginAsync("admin", password)).StatusCode);
    }

    // ---- Have I Been Pwned client (k-anonymity) ----

    private sealed class FakeRangeApi(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HaveIBeenPwnedChecker Checker(FakeRangeApi api) =>
        new(new HttpClient(api) { BaseAddress = HaveIBeenPwnedChecker.BaseAddress }, NullLogger<HaveIBeenPwnedChecker>.Instance);

    private static string Sha1(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task Only_the_first_5_characters_of_the_hash_leave_the_server_with_padding()
    {
        var password = ApiFactory.NewPassword();
        var hash = Sha1(password);
        var api = new FakeRangeApi(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"0000000000000000000000000000000000A:0\r\n{hash[5..]}:42\r\n"),
        });

        Assert.True(await Checker(api).IsPwnedAsync(password, default));

        var request = Assert.Single(api.Requests);
        Assert.Equal($"https://api.pwnedpasswords.com/range/{hash[..5]}", request.RequestUri!.ToString());
        Assert.DoesNotContain(hash[5..], request.RequestUri.ToString());
        Assert.DoesNotContain(password, request.RequestUri.ToString());
        Assert.Equal("true", request.Headers.GetValues("Add-Padding").Single());
    }

    [Fact]
    public async Task Padding_lines_with_count_zero_are_not_a_match()
    {
        var password = ApiFactory.NewPassword();
        var api = new FakeRangeApi(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{Sha1(password)[5..]}:0\r\n"),
        });
        Assert.False(await Checker(api).IsPwnedAsync(password, default));
    }

    [Fact]
    public async Task When_the_service_fails_the_password_is_accepted()
    {
        var down = new FakeRangeApi(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Assert.False(await Checker(down).IsPwnedAsync(ApiFactory.NewPassword(), default));

        var unreachable = new FakeRangeApi(_ => throw new HttpRequestException("offline"));
        Assert.False(await Checker(unreachable).IsPwnedAsync(ApiFactory.NewPassword(), default));

        var slow = new FakeRangeApi(_ => throw new TaskCanceledException("timeout"));
        Assert.False(await Checker(slow).IsPwnedAsync(ApiFactory.NewPassword(), default));
    }
}
