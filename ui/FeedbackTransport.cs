using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace StudioMute;

internal enum FeedbackOutcome { Sent, Duplicate, RateLimited, Invalid, Failed, Timeout, Cancelled }

internal static class FeedbackTransport
{
    internal const int Limit = 2000;
    internal const int MaxReplyBytes = 8192;
    private const string Origin = "https://pc.hua31.com/";
    private static readonly Regex Link = new(@"https?://|www\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex VersionPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9. _+()-]{0,63}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxResponseHeadersLength = 16
    }) { BaseAddress = new Uri(Origin), Timeout = Timeout.InfiniteTimeSpan };

    internal static int Count(string text) => text.EnumerateRunes().Count();
    internal static bool HasText(string text) => text.Any(c =>
        !char.IsWhiteSpace(c) && c is not ('\uFEFF' or '\u200B' or '\u200D'));

    internal static bool Valid(string text) =>
        text.Length <= Limit * 2 && Count(text) <= Limit && HasText(text) &&
        !text.Contains('\0') && Link.Count(text) <= 3;

    internal static Task<FeedbackOutcome> SendAsync(string version, string content,
        CancellationToken cancellationToken = default) =>
        SendAsync(Client, version, content, cancellationToken);

    // Tests supply a synthetic HTTP handler. Neither the endpoint nor project
    // can be selected by the user, a configuration file or the server.
    internal static async Task<FeedbackOutcome> SendAsync(HttpClient client, string version, string content,
        CancellationToken cancellationToken = default)
    {
        if (!Valid(content) || !VersionPattern.IsMatch(version))
            return FeedbackOutcome.Invalid;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { project = "studiomute", version, content }, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/feedback");
            request.Content = new ByteArrayContent(payload);
            request.Content.Headers.ContentType = new("application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Conflict: return FeedbackOutcome.Duplicate;
                case HttpStatusCode.TooManyRequests: return FeedbackOutcome.RateLimited;
                case HttpStatusCode.BadRequest:
                case HttpStatusCode.RequestEntityTooLarge:
                case HttpStatusCode.UnprocessableEntity: return FeedbackOutcome.Invalid;
                case HttpStatusCode.OK:
                case HttpStatusCode.Created: break;
                default: return FeedbackOutcome.Failed;
            }
            if (response.Content.Headers.ContentLength > MaxReplyBytes) return FeedbackOutcome.Failed;
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[MaxReplyBytes + 1];
            int n = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
            if (n == 0 || n > MaxReplyBytes) return FeedbackOutcome.Failed;
            using var document = JsonDocument.Parse(buffer.AsMemory(0, n),
                new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 12 });
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.True ? FeedbackOutcome.Sent : FeedbackOutcome.Failed;
        }
        catch (OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested ? FeedbackOutcome.Cancelled : FeedbackOutcome.Timeout;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TimeoutException)
        {
            // Never log report contents, server response text or exception details.
            return FeedbackOutcome.Failed;
        }
    }
}
