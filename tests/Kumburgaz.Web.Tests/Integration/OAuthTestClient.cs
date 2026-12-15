using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kumburgaz.Web.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kumburgaz.Web.Tests.Integration;

public sealed record TokenResult(string ClientId, string AccessToken, string RefreshToken, int ExpiresIn);

// Yetkilendirme isteğinin sonucu: istemcinin dönüş adresine gelen code ya da error.
// Onay ekranı gösterildiyse HTML'i ConsentHtml'dedir.
public sealed record AuthorizationResult(Uri Callback, string CodeVerifier, string? ConsentHtml)
{
    public bool ConsentShown => ConsentHtml is not null;
    public string? Code => QueryValue("code");
    public string? Error => QueryValue("error");

    private string? QueryValue(string key)
        => QueryHelpers.ParseQuery(Callback.Query).TryGetValue(key, out var value) ? value.ToString() : null;
}

/// <summary>
/// claude.ai bağlayıcısının OAuth akışını taklit eder: DCR → giriş → authorize (PKCE S256) → onay → token.
/// Her "tarayıcı" (HttpClient) kendi çerez kabını taşır; yönlendirmeler elle izlenir.
/// </summary>
public sealed class OAuthTestClient(KumburgazAppFactory factory)
{
    public const string RedirectUri = "https://claude.ai/api/mcp/auth_callback";

    private static int _ipCounter;

    public HttpClient CreateBrowser() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost")
    });

    public async Task<ApplicationUser> CreateUserAsync(string userName, string password, params string[] roles)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = $"{userName}@test.local",
            EmailConfirmed = true,
            FullName = $"{userName} Test"
        };
        AssertSucceeded(await users.CreateAsync(user, password));
        if (roles.Length > 0)
        {
            AssertSucceeded(await users.AddToRolesAsync(user, roles));
        }

        return user;
    }

    // Kullanıcıyı bağlantı kurulduktan sonra değiştirir (kilit, rol, silme).
    public async Task WithUserAsync(
        string userName, Func<UserManager<ApplicationUser>, ApplicationUser, Task<IdentityResult>> change)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByNameAsync(userName) ?? throw new InvalidOperationException(userName);
        AssertSucceeded(await change(users, user));
    }

    public Task LockOutAsync(string userName) => WithUserAsync(userName, async (users, user) =>
    {
        AssertSucceeded(await users.SetLockoutEnabledAsync(user, true));
        return await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddYears(100));
    });

    public Task ResetPasswordAsync(string userName, string newPassword) => WithUserAsync(userName, async (users, user)
        => await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), newPassword));

    // Bağlayıcının /mcp'ye ilk çağrısı. Token verilmezse kimliksizdir; browser verilirse onun çerezleri gider.
    public async Task<HttpResponseMessage> InitializeMcpAsync(
        string? accessToken = null, HttpClient? browser = null, string path = "/mcp")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await (browser ?? CreateBrowser()).SendAsync(request);
    }

    public async Task<TokenResult> GetTokensAsync(string userName, string password, string? resource = null)
    {
        var clientId = await RegisterClientAsync();
        var authorization = await AuthorizeAsync(CreateBrowser(), clientId, userName, password, resource);
        Assert.True(authorization.Code is not null, $"Yetki kodu dönmedi: {authorization.Callback}");

        var response = await ExchangeCodeAsync(clientId, authorization.Code!, authorization.CodeVerifier, resource);
        return await ReadTokensAsync(clientId, response);
    }

    public async Task<HttpResponseMessage> RefreshAsync(string clientId, string refreshToken, string? clientSecret = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken
        };
        if (clientSecret is not null) form["client_secret"] = clientSecret;

        return await CreateBrowser().PostAsync("/connect/token", new FormUrlEncodedContent(form));
    }

    public async Task<string> RegisterClientAsync(string clientName = "Claude")
        => (await RegisterClientAsync(clientName, "none")).ClientId;

    // Hız sınırı CF-Connecting-IP başına tutulur; her kayıt ayrı bir IP'den gelir.
    public async Task<(string ClientId, string? ClientSecret)> RegisterClientAsync(
        string clientName, string authMethod, string redirectUri = RedirectUri)
    {
        var n = Interlocked.Increment(ref _ipCounter);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/register")
        {
            Content = JsonContent.Create(new
            {
                client_name = clientName,
                redirect_uris = new[] { redirectUri },
                token_endpoint_auth_method = authMethod
            })
        };
        request.Headers.Add("CF-Connecting-IP", $"172.16.{(n >> 8) & 0xFF}.{n & 0xFF}");

        var response = await CreateBrowser().SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        return (root.GetProperty("client_id").GetString()!,
            root.TryGetProperty("client_secret", out var secret) ? secret.GetString() : null);
    }

    public static (string Url, string CodeVerifier) CreateAuthorizeRequest(
        string clientId, string? resource = null, Action<Dictionary<string, string?>>? customize = null)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var parameters = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "mcp",
            ["state"] = Guid.NewGuid().ToString("N"),
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["resource"] = resource
        };
        customize?.Invoke(parameters);

        var url = QueryHelpers.AddQueryString("/connect/authorize",
            parameters.Where(p => p.Value is not null).Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)));
        return (url, verifier);
    }

    // Tarayıcıyı authorize isteğinden istemcinin dönüş adresine kadar götürür:
    // gerekirse giriş yapar, onay ekranı çıkarsa izin verir (deny: true ise reddeder).
    // extraConsentFields: onay POST'una tıklanan düğmeden önce eklenen alanlar (kurcalanmış form).
    public async Task<AuthorizationResult> AuthorizeAsync(
        HttpClient browser, string clientId, string userName, string password, string? resource = null, bool deny = false,
        Action<Dictionary<string, string?>>? customize = null,
        IEnumerable<KeyValuePair<string, string>>? extraConsentFields = null,
        string redirectUri = RedirectUri)
    {
        var (url, verifier) = CreateAuthorizeRequest(clientId, resource, parameters =>
        {
            parameters["redirect_uri"] = redirectUri;
            customize?.Invoke(parameters);
        });
        string? consentHtml = null;
        var response = await browser.GetAsync(url);

        for (var step = 0; step < 10; step++)
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var html = await response.Content.ReadAsStringAsync();
                Assert.Contains("name=\"submit\"", html);
                consentHtml = html;

                var form = ReadHiddenInputs(html);
                form.AddRange(extraConsentFields ?? []);
                form.Add(new("submit", deny ? "deny" : "accept"));
                var action = Attribute(Regex.Match(html, "<form\\b[^>]*>", RegexOptions.IgnoreCase).Value, "action");
                Assert.Equal("/connect/authorize", action);
                response = await browser.PostAsync(action, new FormUrlEncodedContent(form));
                continue;
            }

            Assert.True(response.StatusCode == HttpStatusCode.Redirect,
                $"Beklenmeyen yanıt {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            var location = response.Headers.Location!;
            if (location.IsAbsoluteUri && location.GetLeftPart(UriPartial.Path) == redirectUri)
            {
                return new AuthorizationResult(location, verifier, consentHtml);
            }

            var path = location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
            response = path.StartsWith("/Identity/Account/Login", StringComparison.OrdinalIgnoreCase)
                ? await LoginAsync(browser, path, userName, password)
                : await browser.GetAsync(path);
        }

        throw new InvalidOperationException("Yetkilendirme akışı dönüş adresine ulaşmadı.");
    }

    public async Task<HttpResponseMessage> ExchangeCodeAsync(
        string clientId, string code, string? codeVerifier, string? resource = null, string? clientSecret = null,
        string redirectUri = RedirectUri)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code,
            ["redirect_uri"] = redirectUri
        };
        if (codeVerifier is not null) form["code_verifier"] = codeVerifier;
        if (resource is not null) form["resource"] = resource;
        if (clientSecret is not null) form["client_secret"] = clientSecret;

        return await CreateBrowser().PostAsync("/connect/token", new FormUrlEncodedContent(form));
    }

    public static async Task<TokenResult> ReadTokensAsync(string clientId, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Token yanıtı {(int)response.StatusCode}: {body}");
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        return new TokenResult(
            clientId,
            root.GetProperty("access_token").GetString()!,
            root.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString()! : "",
            root.GetProperty("expires_in").GetInt32());
    }

    // Tarayıcıyı doğrudan giriş sayfasından oturum açtırır (çerez tarayıcıda kalır).
    public static Task<HttpResponseMessage> LoginAsync(HttpClient browser, string userName, string password)
        => LoginAsync(browser, "/Identity/Account/Login", userName, password);

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient browser, string loginPath, string userName, string password)
    {
        var n = Interlocked.Increment(ref _ipCounter);
        var ip = $"172.17.{(n >> 8) & 0xFF}.{n & 0xFF}";

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, loginPath);
        getRequest.Headers.Add("CF-Connecting-IP", ip);
        var page = await browser.SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var form = ReadHiddenInputs(await page.Content.ReadAsStringAsync());
        form.Add(new("Input.UserNameOrEmail", userName));
        form.Add(new("Input.Password", password));

        using var postRequest = new HttpRequestMessage(HttpMethod.Post, loginPath)
        {
            Content = new FormUrlEncodedContent(form)
        };
        postRequest.Headers.Add("CF-Connecting-IP", ip);
        var response = await browser.SendAsync(postRequest);
        Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"Giriş başarısız: {userName}");
        return response;
    }

    // Formdaki gizli alanlar (antiforgery token, ReturnUrl, OAuth parametreleri).
    private static List<KeyValuePair<string, string>> ReadHiddenInputs(string html)
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (Match input in Regex.Matches(html, "<input\\b[^>]*>", RegexOptions.IgnoreCase))
        {
            var tag = input.Value;
            if (!string.Equals(Attribute(tag, "type"), "hidden", StringComparison.OrdinalIgnoreCase)) continue;
            var name = Attribute(tag, "name");
            if (name is null) continue;
            fields.Add(new(name, Attribute(tag, "value") ?? ""));
        }

        return fields;
    }

    private static string? Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $"\\s{name}=\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    private static void AssertSucceeded(IdentityResult result)
        => Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
}
