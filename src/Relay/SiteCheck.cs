using System.Net;
using System.Net.Http;
using System.Text;

namespace Relay;

internal record Probe(string State, string Detail, DateTime Time);

internal static class SiteCheck
{
    internal static readonly (string Name, string Url)[] Sites =
    [
        ("Discord", "https://discord.com/api/v10/gateway"),
        ("YouTube", "https://www.youtube.com/generate_204"),
        ("X", "https://x.com/robots.txt")
    ];

    public static async Task<Probe> RunAsync(int site, CancellationToken stop)
    {
        // Use a fresh direct connection so switching a profile never reuses an old TLS session.
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All });
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RelayDesktop/" + Paths.Release);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        var timer = Stopwatch.StartNew();
        try
        {
            using var response = await http.GetAsync(Sites[site].Url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            int code = (int)response.StatusCode;
            string detail = $"HTTP {code} · {timer.ElapsedMilliseconds} ms";
            if (code is 403 or 429 or >= 300 and < 400) return new("Limited", detail, DateTime.Now);
            bool expected = site == 1 ? code == 204 : code == 200;
            if (!expected) return new("Offline", detail, DateTime.Now);
            if (site != 1)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                var bytes = new byte[4096];
                int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, deadline.Token);
                string body = Encoding.UTF8.GetString(bytes, 0, count);
                bool matches = site == 0 ? body.Contains("wss://gateway.discord", StringComparison.OrdinalIgnoreCase) :
                    body.Contains("User-agent:", StringComparison.OrdinalIgnoreCase);
                if (!matches) return new("Limited", detail, DateTime.Now);
            }
            return new(timer.ElapsedMilliseconds >= 2500 ? "Slow" : "Online",
                $"HTTP {code} · {timer.ElapsedMilliseconds} ms", DateTime.Now);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new("Offline", "Timeout · 9 s", DateTime.Now); }
        catch (HttpRequestException ex) { return new("Offline", ex.HttpRequestError.ToString(), DateTime.Now); }
        catch (IOException ex) { return new("Offline", ex.Message, DateTime.Now); }
    }
}
