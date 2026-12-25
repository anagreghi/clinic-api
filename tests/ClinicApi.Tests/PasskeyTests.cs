using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Contracts;
using ClinicApi.Dashboard;
using ClinicApi.Protection;
using ClinicApi.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.Tests;

public sealed class PasskeyTests : IDisposable
{
    private const string Route = "/api/dashboard/appointments";
    private static readonly string AdminPassword = ApiFactory.NewPassword();
    private static readonly string MarinasPassword = ApiFactory.NewPassword();

    private readonly ApiFactory _api = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _http;
    private readonly SoftwareAuthenticator _authenticator = new();

    public PasskeyTests()
    {
        _app = _api.WithWebHostBuilder(b => b
            .UseSetting("Dashboard:Password", AdminPassword)
            .UseSetting("Dashboard:Passwords:marina", MarinasPassword));
        _http = _app.CreateClient();
    }

    public void Dispose()
    {
        _authenticator.Dispose();
        _app.Dispose();
        _api.Dispose();
    }

    private static async Task<PasskeyOptionsResponse> OptionsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PasskeyOptionsResponse>())!;
    }

    private static async Task<HttpResponseMessage> RegisterAsync(HttpClient http, SoftwareAuthenticator authenticator, string name = "phone")
    {
        var challenge = await OptionsAsync(await http.PostAsync("/api/dashboard/passkeys/options", null));
        return await http.PostAsJsonAsync("/api/dashboard/passkeys",
            new PasskeyRegistrationRequest { Id = challenge.Id, Name = name, Response = authenticator.Create(challenge.Options) });
    }

    private static async Task<HttpResponseMessage> SignInWithPasskeyAsync(HttpClient http, SoftwareAuthenticator authenticator)
    {
        var challenge = await OptionsAsync(await http.PostAsync("/api/dashboard/passkeys/login/options", null));
        return await http.PostAsJsonAsync("/api/dashboard/passkeys/login",
            new PasskeyAssertionRequest { Id = challenge.Id, Response = authenticator.Get(challenge.Options) });
    }

    [Fact]
    public async Task Registration_options_carry_the_rp_id_and_require_user_verification()
    {
        await _http.SignInAsync("admin", AdminPassword);
        var challenge = await OptionsAsync(await _http.PostAsync("/api/dashboard/passkeys/options", null));

        using var json = JsonDocument.Parse(challenge.Options);
        var root = json.RootElement;
        Assert.Equal(ApiFactory.RpId, root.GetProperty("rp").GetProperty("id").GetString());
        var selection = root.GetProperty("authenticatorSelection");
        Assert.Equal("required", selection.GetProperty("userVerification").GetString());
        Assert.Equal("required", selection.GetProperty("residentKey").GetString());
        Assert.Equal("none", root.GetProperty("attestation").GetString());
        // the WebAuthn user handle is random, not the username
        var handle = Base64Url.Decode(root.GetProperty("user").GetProperty("id").GetString()!);
        Assert.Equal(32, handle.Length);
        Assert.True(Base64Url.Decode(root.GetProperty("challenge").GetString()!).Length >= 16);
    }

    [Fact]
    public async Task Sign_in_options_carry_the_rp_id_and_require_user_verification()
    {
        var challenge = await OptionsAsync(await _http.PostAsync("/api/dashboard/passkeys/login/options", null));
        using var json = JsonDocument.Parse(challenge.Options);
        Assert.Equal(ApiFactory.RpId, json.RootElement.GetProperty("rpId").GetString());
        Assert.Equal("required", json.RootElement.GetProperty("userVerification").GetString());
        Assert.Equal(0, json.RootElement.TryGetProperty("allowCredentials", out var allowed) && allowed.ValueKind == JsonValueKind.Array
            ? allowed.GetArrayLength() : 0);
    }

    [Fact]
    public async Task Registers_signs_in_confirms_the_identity_and_removes_a_passkey()
    {
        await _http.SignInAsync("marina", MarinasPassword);
        var registration = await RegisterAsync(_http, _authenticator);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var created = (await registration.Content.ReadFromJsonAsync<PasskeyResponse>())!;
        Assert.Equal("phone", created.Name);

        // another device, without typing the username
        using var laptop = _app.CreateClient();
        var signIn = await SignInWithPasskeyAsync(laptop, _authenticator);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var login = (await signIn.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.Equal("marina", login.ProfessionalId);
        laptop.UseToken(login.Token);
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync(Route)).StatusCode);

        var list = await laptop.GetFromJsonAsync<List<PasskeyResponse>>("/api/dashboard/passkeys");
        Assert.NotNull(Assert.Single(list!).LastUsedAtUtc);

        // after 11 minutes, removing asks for a confirmation; the passkey confirms it
        _api.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.DeleteAsync($"/api/dashboard/passkeys/{created.Id}")).StatusCode);
        var challenge = await OptionsAsync(await laptop.PostAsync("/api/dashboard/passkeys/reauthenticate/options", null));
        using (var json = JsonDocument.Parse(challenge.Options))
            Assert.Equal(Base64Url.Encode(_authenticator.CredentialId),
                json.RootElement.GetProperty("allowCredentials")[0].GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostAsJsonAsync("/api/dashboard/passkeys/reauthenticate",
            new PasskeyAssertionRequest { Id = challenge.Id, Response = _authenticator.Get(challenge.Options) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.DeleteAsync($"/api/dashboard/passkeys/{created.Id}")).StatusCode);

        // once removed, it no longer signs in
        using var third = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInWithPasskeyAsync(third, _authenticator)).StatusCode);
    }

    [Fact]
    public async Task Registration_needs_a_session()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsync("/api/dashboard/passkeys/options", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/dashboard/passkeys")).StatusCode);
    }

    [Fact]
    public async Task Authenticator_without_user_verification_is_refused()
    {
        await _http.SignInAsync("admin", AdminPassword);
        _authenticator.VerifiesUser = false;
        Assert.Equal(HttpStatusCode.BadRequest, (await RegisterAsync(_http, _authenticator)).StatusCode);

        _authenticator.VerifiesUser = true;
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator)).StatusCode);

        _authenticator.VerifiesUser = false;
        using var other = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInWithPasskeyAsync(other, _authenticator)).StatusCode);
    }

    [Fact]
    public async Task Answer_for_another_site_or_a_reused_challenge_is_refused()
    {
        await _http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator)).StatusCode);

        using var other = _app.CreateClient();
        async Task<HttpResponseMessage> TryAsync(string? rpId = null)
        {
            var c = await OptionsAsync(await other.PostAsync("/api/dashboard/passkeys/login/options", null));
            return await other.PostAsJsonAsync("/api/dashboard/passkeys/login",
                new PasskeyAssertionRequest { Id = c.Id, Response = _authenticator.Get(c.Options, rpId) });
        }

        // phishing page: the origin doesn't match
        _authenticator.Origin = "https://acolher-clinic.example";
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync()).StatusCode);
        _authenticator.Origin = "http://greghiapm.github.io"; // not HTTPS
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync()).StatusCode);
        _authenticator.Origin = ApiFactory.Origin;
        // signature made for another domain (RP ID)
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync(rpId: "acolher-clinic.example")).StatusCode);

        // the same challenge only works once
        var challenge = await OptionsAsync(await other.PostAsync("/api/dashboard/passkeys/login/options", null));
        var answer = new PasskeyAssertionRequest { Id = challenge.Id, Response = _authenticator.Get(challenge.Options) };
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/api/dashboard/passkeys/login", answer)).StatusCode);
        using var copy = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.PostAsJsonAsync("/api/dashboard/passkeys/login", answer)).StatusCode);
    }

    [Fact]
    public async Task Challenge_expires_after_5_minutes_and_is_bound_to_its_purpose()
    {
        await _http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator)).StatusCode);
        using var other = _app.CreateClient();

        var old = await OptionsAsync(await other.PostAsync("/api/dashboard/passkeys/login/options", null));
        _api.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.PostAsJsonAsync("/api/dashboard/passkeys/login",
            new PasskeyAssertionRequest { Id = old.Id, Response = _authenticator.Get(old.Options) })).StatusCode);

        // a reauthentication challenge doesn't sign anyone in
        await _http.SignInAsync("admin", AdminPassword);
        var reauth = await OptionsAsync(await _http.PostAsync("/api/dashboard/passkeys/reauthenticate/options", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.PostAsJsonAsync("/api/dashboard/passkeys/login",
            new PasskeyAssertionRequest { Id = reauth.Id, Response = _authenticator.Get(reauth.Options) })).StatusCode);
    }

    [Fact]
    public async Task Passkey_still_works_while_password_sign_in_is_locked()
    {
        await _http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator)).StatusCode);

        using var attacker = _app.CreateClient();
        for (var i = 0; i < LoginProtection.MaxFailures; i++)
            await attacker.LoginAsync("admin", "wrong");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await attacker.LoginAsync("admin", AdminPassword)).StatusCode);

        using var phone = _app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await SignInWithPasskeyAsync(phone, _authenticator)).StatusCode);
    }

    [Fact]
    public async Task Cannot_remove_or_use_someone_elses_passkey()
    {
        await _http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator)).StatusCode);
        var adminsId = Assert.Single((await _http.GetFromJsonAsync<List<PasskeyResponse>>("/api/dashboard/passkeys"))!).Id;

        using var marina = _app.CreateClient();
        await marina.SignInAsync("marina", MarinasPassword);
        Assert.Empty((await marina.GetFromJsonAsync<List<PasskeyResponse>>("/api/dashboard/passkeys"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await marina.DeleteAsync($"/api/dashboard/passkeys/{adminsId}")).StatusCode);

        // nor confirm her own identity with the admin's passkey
        _api.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.Conflict, (await marina.PostAsync("/api/dashboard/passkeys/reauthenticate/options", null)).StatusCode);

        using var scope = _app.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ClinicDbContext>().Passkeys.AnyAsync(p => p.Id == adminsId));
    }

    [Fact]
    public async Task Database_stores_only_the_public_key()
    {
        await _http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator, "laptop")).StatusCode);

        using var scope = _app.Services.CreateScope();
        var stored = Assert.Single(await scope.ServiceProvider.GetRequiredService<ClinicDbContext>().Passkeys.ToListAsync());
        Assert.Equal("admin", stored.Username);
        Assert.Equal(_authenticator.CredentialId, stored.CredentialId);
        Assert.Equal("internal", stored.Transports);
        Assert.Equal(ApiFactory.Start.UtcDateTime, stored.CreatedAtUtc);
        Assert.NotEmpty(stored.PublicKey);
    }

    [Fact]
    public async Task Disabled_account_cannot_sign_in_with_its_passkey()
    {
        await _http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(_http, _authenticator)).StatusCode);

        // the password was replaced by one found in a breach and the service restarted
        _api.Pwned.Breached.Add(AdminPassword);
        await _app.Services.GetRequiredService<StaffAccounts>().LoadAsync();

        using var phone = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInWithPasskeyAsync(phone, _authenticator)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task Without_configuration_passkey_routes_answer_503_and_the_password_still_works()
    {
        using var app = _app.WithWebHostBuilder(b => b.UseSetting("Passkeys:RpId", ""));
        using var http = app.CreateClient();

        var response = await http.PostAsync("/api/dashboard/passkeys/login/options", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("use your password", await response.Content.ReadAsStringAsync());

        await http.SignInAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/api/dashboard/passkeys")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.PostAsync("/api/dashboard/passkeys/options", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public void Origin_outside_the_rp_id_or_without_https_is_rejected_on_startup()
    {
        Assert.Throws<InvalidOperationException>(() => new Fido2Provider(
            new PasskeyOptions { RpId = ApiFactory.RpId, Origins = ["https://example.com"] }, development: false));
        Assert.Throws<InvalidOperationException>(() => new Fido2Provider(
            new PasskeyOptions { RpId = ApiFactory.RpId, Origins = ["http://greghiapm.github.io"] }, development: false));
        Assert.Throws<InvalidOperationException>(() => new Fido2Provider(
            new PasskeyOptions { RpId = ApiFactory.RpId, Origins = [] }, development: false));
        Assert.NotNull(new Fido2Provider(new PasskeyOptions { RpId = "localhost", Origins = ["http://localhost:5288"] }, development: true).Fido);
        Assert.Null(new Fido2Provider(new PasskeyOptions(), development: false).Fido);
    }
}
