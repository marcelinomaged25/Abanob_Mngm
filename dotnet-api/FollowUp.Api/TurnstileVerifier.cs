using System.Text.Json;

internal sealed class TurnstileVerifier
{
    private const string SiteverifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
    private readonly HttpClient client;
    private readonly string secret;
    private readonly HashSet<string> expectedHostnames;
    private readonly ILogger<TurnstileVerifier> logger;

    public TurnstileVerifier(IHttpClientFactory factory, IConfiguration configuration, ILogger<TurnstileVerifier> logger)
    {
        client = factory.CreateClient("turnstile");
        this.logger = logger;
        secret = (configuration["TURNSTILE_SECRET"] ?? "").Trim();
        expectedHostnames = new HashSet<string>(
            (configuration["TURNSTILE_HOSTNAMES"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
    }

    public bool IsEnabled => !string.IsNullOrWhiteSpace(secret);

    public async Task<bool> VerifyAsync(string? token, string expectedAction, string? remoteIp, CancellationToken cancellationToken)
    {
        if (!IsEnabled) return true;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return false;
        if (expectedHostnames.Count == 0)
        {
            logger.LogWarning("Turnstile is enabled but TURNSTILE_HOSTNAMES is empty; failing closed");
            return false;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));

        var fields = new List<KeyValuePair<string, string>>
        {
            new("secret", secret),
            new("response", token)
        };
        if (!string.IsNullOrWhiteSpace(remoteIp))
            fields.Add(new("remoteip", remoteIp));

        try
        {
            using var content = new FormUrlEncodedContent(fields);
            using var response = await client.PostAsync(SiteverifyUrl, content, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Turnstile siteverify returned HTTP {Status}", (int)response.StatusCode);
                return false;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
            var root = document.RootElement;
            var success = root.TryGetProperty("success", out var successProp) && successProp.ValueKind == JsonValueKind.True;
            var action = root.TryGetProperty("action", out var actionProp) && actionProp.ValueKind == JsonValueKind.String ? actionProp.GetString() : null;
            var hostname = root.TryGetProperty("hostname", out var hostProp) && hostProp.ValueKind == JsonValueKind.String ? hostProp.GetString() : null;
            if (!success || !string.Equals(action, expectedAction, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(hostname) || !expectedHostnames.Contains(hostname))
            {
                logger.LogWarning("Turnstile verification rejected (success={Success}, actionMatch={ActionMatch}, hostMatch={HostMatch})",
                    success,
                    string.Equals(action, expectedAction, StringComparison.Ordinal),
                    !string.IsNullOrWhiteSpace(hostname) && expectedHostnames.Contains(hostname));
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning("Turnstile siteverify request failed; failing closed");
            return false;
        }
    }
}
