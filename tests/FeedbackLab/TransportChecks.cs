using System.Net;
using System.Text;
using System.Text.Json;
using StudioMute;

// No real socket, clipboard, credentials or user logs are used by these tests.
internal static class TransportChecks
{
    private sealed class Handler : HttpMessageHandler
    {
        internal int Calls;
        internal string Expected = "反馈内容";
        internal Func<CancellationToken,Task<HttpResponseMessage>> Reply = _ =>
            Task.FromResult(Response(201, "{\"ok\":true}"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Check(request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsoluteUri == "https://feedback.invalid/api/feedback" &&
                request.Content?.Headers.ContentType?.MediaType == "application/json" &&
                request.Headers.Authorization == null && !request.Headers.Contains("Cookie") &&
                !request.Headers.Contains("Origin"), "HTTPS request metadata");
            byte[] bytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            Check(bytes.Length <= 32768, "server body limit");
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            Check(root.EnumerateObject().Count() == 3 &&
                root.GetProperty("project").GetString() == "studiomute" &&
                root.GetProperty("version").GetString() == "1.2.3" &&
                root.GetProperty("content").GetString() == Expected, "exact feedback payload");
            return await Reply(cancellationToken);
        }
    }

    private static HttpResponseMessage Response(int code,string json) =>
        new((HttpStatusCode)code){ Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static void Check(bool condition,string name)
    {
        if (!condition) throw new InvalidOperationException("Feedback transport: " + name);
    }

    internal static async Task Run()
    {
        var fake = new Handler();
        using var client = new HttpClient(fake){BaseAddress=new Uri("https://feedback.invalid/")};
        foreach (var invalid in new[] { "", " \t\uFEFF\u200B\u200D", "bad\0text",
            new string('x',2001), "www.a www.b http://c HTTPS://www.d" })
            Check(await FeedbackTransport.SendAsync(client,"1.2.3",invalid) == FeedbackOutcome.Invalid,
                "invalid input");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Check(await FeedbackTransport.SendAsync(client,"1.2.3",fake.Expected,cancelled.Token)
            == FeedbackOutcome.Cancelled, "cancel");
        Check(await FeedbackTransport.SendAsync(client,"1/2",fake.Expected) == FeedbackOutcome.Invalid,
            "invalid version");
        Check(fake.Calls == 0, "rejected input reached transport");
        fake.Expected = string.Concat(Enumerable.Repeat("🚀",2000));
        Check(FeedbackTransport.Count(fake.Expected) == 2000 &&
            await FeedbackTransport.SendAsync(client,"1.2.3",fake.Expected) == FeedbackOutcome.Sent,
            "Unicode code points");
        fake.Expected = "测试\n[脱敏日志] 中文";
        foreach (var (status,body,outcome) in new[] {
            (200,"{\"ok\":true}", FeedbackOutcome.Sent),
            (201,"{\"ok\":false}", FeedbackOutcome.Failed),
            (201,"{\"ok\":\"true\"}", FeedbackOutcome.Failed),
            (201,"{\"ok\":false,\"ok\":true}", FeedbackOutcome.Failed),
            (201,"not-json", FeedbackOutcome.Failed),
            (201,"{\"ok\":true}"+new string(' ',8192), FeedbackOutcome.Failed),
            (204,"", FeedbackOutcome.Failed),
            (307,"{\"ok\":true}", FeedbackOutcome.Failed),
            (400,"", FeedbackOutcome.Invalid),
            (409,"", FeedbackOutcome.Duplicate),
            (429,"", FeedbackOutcome.RateLimited),
            (503,"", FeedbackOutcome.Failed) })
        {
            fake.Reply = _ => Task.FromResult(Response(status,body));
            var before = fake.Calls;
            Check(await FeedbackTransport.SendAsync(client,"1.2.3",fake.Expected) == outcome &&
                fake.Calls == before + 1, "HTTP result " + status);
        }
        fake.Reply = _ => throw new HttpRequestException();
        Check(await FeedbackTransport.SendAsync(client,"1.2.3",fake.Expected) == FeedbackOutcome.Failed,"offline");
        fake.Reply = _ => throw new TaskCanceledException();
        Check(await FeedbackTransport.SendAsync(client,"1.2.3",fake.Expected) == FeedbackOutcome.Timeout,"timeout");
        Console.WriteLine("PASS: private feedback body, Unicode, response bounds, success and failure paths (mock HTTP).");
    }
}
