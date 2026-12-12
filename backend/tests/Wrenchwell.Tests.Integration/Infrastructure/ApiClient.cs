using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>
/// A browser-like client of the in-process API: keeps cookies itself (so the test can read and drop them) and echoes
/// the double-submit CSRF token (XSRF-TOKEN cookie -> X-XSRF-TOKEN header) the way Angular's HttpClient does.
/// </summary>
public sealed class ApiClient
{
    private readonly HttpClient _http;
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public ApiClient(WebApplicationFactory<Program> factory)
    {
        _http = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        _cookies["XSRF-TOKEN"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>R6c: extra headers sent with every request (for example the test host's simulated client address).</summary>
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A second client carrying the same cookies and headers: the browser's parallel requests after an idle pause (the
    /// session slide race) each get their own copy, because one client's cookie jar is not safe for concurrent requests.
    /// </summary>
    public ApiClient Clone(WebApplicationFactory<Program> factory)
    {
        var c = new ApiClient(factory);
        foreach (var kv in _cookies) c._cookies[kv.Key] = kv.Value;
        foreach (var kv in Headers) c.Headers[kv.Key] = kv.Value;
        return c;
    }

    public bool HasSession => _cookies.ContainsKey("ww_session");

    public bool HasCookie(string name) => _cookies.ContainsKey(name);

    public void DropCookie(string name) => _cookies.Remove(name);

    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    public Task<HttpResponseMessage> PostAsync(string path, object? body, bool echoXsrf = true) => SendAsync(HttpMethod.Post, path, body, echoXsrf);

    /// <summary>
    /// Run 14 R6 (REF53_AC8 harness finding): a POST with headers of its own (the operation id), never written to the shared <see cref="Headers"/>:
    /// two racing posts on one client each keep their own id (writing the shared dictionary let one overwrite or remove the other's).
    /// </summary>
    public Task<HttpResponseMessage> PostAsync(string path, object? body, IReadOnlyDictionary<string, string> requestHeaders) =>
        SendAsync(HttpMethod.Post, path, body, true, requestHeaders);

    public Task<HttpResponseMessage> PutAsync(string path, object? body) => SendAsync(HttpMethod.Put, path, body);

    /// <summary>FX13b-7 (Run 13b R4): a PUT with headers of its own (the operation id), never written to the shared <see cref="Headers"/>.</summary>
    public Task<HttpResponseMessage> PutAsync(string path, object? body, IReadOnlyDictionary<string, string> requestHeaders) =>
        SendAsync(HttpMethod.Put, path, body, true, requestHeaders);

    /// <summary>FX13b-7 (Run 13b R4): a PATCH with headers of its own (the operation id), never written to the shared <see cref="Headers"/>.</summary>
    public Task<HttpResponseMessage> PatchAsync(string path, object? body, IReadOnlyDictionary<string, string>? requestHeaders = null) =>
        SendAsync(HttpMethod.Patch, path, body, true, requestHeaders);

    /// <summary>FX13b-7 (Run 13b R4): a DELETE with headers of its own (the operation id), never written to the shared <see cref="Headers"/>.</summary>
    public Task<HttpResponseMessage> DeleteAsync(string path, IReadOnlyDictionary<string, string>? requestHeaders = null) =>
        SendAsync(HttpMethod.Delete, path, null, true, requestHeaders);

    private static readonly AsyncLocal<IReadOnlyDictionary<string, string>?> FlowHeaders = new();

    /// <summary>
    /// FX13b-7 (Run 13b R4): headers for the requests sent by THIS async flow only, until the scope is disposed (helpers that take a call
    /// closure, R4aQa.WithOpAsync). Never written to the shared <see cref="Headers"/>, so a parallel request on the same client carries none.
    /// </summary>
    public static IDisposable FlowScope(IReadOnlyDictionary<string, string> headers)
    {
        var previous = FlowHeaders.Value;
        FlowHeaders.Value = headers;
        return new Restore(() => FlowHeaders.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>FX13b-7 (Run 13b R4): the per-request header map carrying one operation id.</summary>
    public static IReadOnlyDictionary<string, string> Op(string operationId, string header = "X-Client-Operation-Id") =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [header] = operationId };

    /// <summary>
    /// K8-132 (disclosed harness edit): many test contexts cache this client object (WoQa.Ctx, RqQa, TriageQa, the Run 4 PM
    /// contexts, custody, meters), so replacing it in the fixture's cache never reached them and a session that lapsed by idle
    /// time stayed dead for those holders (PMS14 org B 401 in the second Gate 4 run). The fixture sets this hook on the
    /// clients it signs in: on a 401 it re-signs the user in ONLY under the guarded timed-out rule (TestDatabase.TimedOutAsync /
    /// OperatorSupport: a session a test ended on purpose, or one that timed out early, is never revived), copies the fresh
    /// session cookies into THIS object, and the request is sent once more. A multipart body (consumed) is never resent.
    /// </summary>
    /// K8-133: the hook receives how long THIS client had sent nothing before the refused request; the fixture revives only
    /// when that real idle time reaches the session's own idle window, so a test that ends or ages a session on purpose and
    /// then expects 401 (PLT19_AC5: a 3-minute role override) is never revived.
    public Func<ApiClient, TimeSpan, Task<bool>>? Reviver { get; set; }

    private bool _reviving;

    /// <summary>K8-133: when this client last sent a request (real time).</summary>
    public DateTimeOffset LastSentAt { get; private set; } = DateTimeOffset.UtcNow;

    /// <summary>K8-133: the K8-132 self-test only - pretend this client has been unused for <paramref name="span"/>.</summary>
    public void BackdateLastSentForSelfTest(TimeSpan span) => LastSentAt -= span;

    /// <summary>K8-132: take over another client's cookies in place (the object every holder shares stays the same).</summary>
    public void AdoptSessionFrom(ApiClient fresh)
    {
        _cookies.Clear();
        foreach (var kv in fresh._cookies) _cookies[kv.Key] = kv.Value;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, bool echoXsrf = true, IReadOnlyDictionary<string, string>? requestHeaders = null)
    {
        var idleFor = DateTimeOffset.UtcNow - LastSentAt;
        var res = await SendOnceAsync(method, path, body, echoXsrf, requestHeaders);
        if (res.StatusCode != HttpStatusCode.Unauthorized || Reviver is not { } revive || _reviving || body is HttpContent) return res;
        _reviving = true;
        try
        {
            if (!await revive(this, idleFor)) return res;
        }
        finally
        {
            _reviving = false;
        }

        res.Dispose();
        return await SendOnceAsync(method, path, body, echoXsrf, requestHeaders);
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string path, object? body, bool echoXsrf, IReadOnlyDictionary<string, string>? requestHeaders = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is HttpContent content) req.Content = content; // R5c: multipart uploads
        else if (body is not null) req.Content = JsonContent.Create(body);
        if (_cookies.Count > 0) req.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
        if (echoXsrf && _cookies.TryGetValue("XSRF-TOKEN", out var x)) req.Headers.Add("X-XSRF-TOKEN", x);
        if (FlowHeaders.Value is { } flow)
        {
            // FX13b-7: the flow's headers apply under the per-request ones (a per-request header wins)
            var merged = new Dictionary<string, string>(flow, StringComparer.OrdinalIgnoreCase);
            if (requestHeaders is not null) foreach (var h in requestHeaders) merged[h.Key] = h.Value;
            requestHeaders = merged;
        }

        foreach (var h in Headers)
            if (requestHeaders is null || !requestHeaders.ContainsKey(h.Key)) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
        if (requestHeaders is not null) foreach (var h in requestHeaders) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
        LastSentAt = DateTimeOffset.UtcNow;
        var res = await _http.SendAsync(req);
        if (res.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var sc in setCookies)
            {
                var pair = sc.Split(';', 2)[0];
                var eq = pair.IndexOf('=');
                var name = pair[..eq].Trim();
                var value = pair[(eq + 1)..].Trim();
                var expired = sc.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase);
                if (string.IsNullOrEmpty(value) || expired) _cookies.Remove(name);
                else _cookies[name] = value;
            }
        }

        return res;
    }

    public static async Task<JsonObject> JsonAsync(HttpResponseMessage res) =>
        (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject) ?? throw new InvalidOperationException("expected a JSON object");

    /// <summary>
    /// Full first sign-in (PLT-13): password -> mfa_enrolment_required + ticket -> enrol/start -> TOTP from the manual key
    /// -> enrol/confirm, which sets the session cookie.
    /// </summary>
    public static async Task<ApiClient> SignInWithEnrolmentAsync(WebApplicationFactory<Program> factory, string organization, string email, string password,
        IReadOnlyDictionary<string, string>? headers = null, Action<byte[], long>? onEnrolled = null)
    {
        var client = new ApiClient(factory);
        foreach (var h in headers ?? new Dictionary<string, string>()) client.Headers[h.Key] = h.Value;
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization, email, password });
        var body = await JsonAsync(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;

        res = await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var start = await JsonAsync(res);
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow));

        res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code });
        var confirm = await JsonAsync(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True((bool)confirm["signedIn"]!);
        Assert.True(client.HasSession, "enrol/confirm must set the session cookie");
        onEnrolled?.Invoke(secret, Totp.StepAt(DateTimeOffset.UtcNow)); // K8-124: lets the fixture sign the user in again later
        return client;
    }

    /// <summary>
    /// K8-124: signs an ALREADY-ENROLLED user in again with their authenticator (sign-in, then /auth/mfa/verify), waiting for a
    /// time step after <paramref name="usedStep"/> because a code is accepted once per step. Returns the client and the step used.
    /// </summary>
    public static async Task<(ApiClient Client, long Step)> SignInWithTotpAsync(WebApplicationFactory<Program> factory, string organization, string email,
        string password, byte[] secret, long usedStep)
    {
        var client = new ApiClient(factory);
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization, email, password });
        var body = await JsonAsync(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("mfa_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;

        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        while (step <= usedStep)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            step = Totp.StepAt(DateTimeOffset.UtcNow);
        }

        res = await client.PostAsync("/api/v1/auth/mfa/verify", new { ticket, code = Totp.Code(secret, step) });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(client.HasSession, "mfa/verify must set the session cookie");
        return (client, step);
    }
}

public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] Decode(string s)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in s.TrimEnd('=').ToUpperInvariant())
        {
            var v = Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (v < 0) throw new FormatException($"not base32: {c}");
            buffer = (buffer << 5) | v;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xff));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}
