using System.Net;
using Orbit.ApiClient;
using Orbit.ApiClient.Auth;
using Orbit.ApiClient.Http;

namespace Orbit.Tests;

/// <summary>
/// Screens across the app show <c>ex.Message</c>, so whatever leaves this client has to be a sentence a person
/// wrote for another person. The server's own failures are already Persian — the danger is the answers that
/// never come from the API at all: a refused port, an unresolvable name, a body no parser produced. Those used
/// to arrive as framework English full of hostnames, which is exactly the "why are you sending me a stack
/// trace" class of bug, just one client-hop earlier.
/// </summary>
public sealed class ApiClientErrorTests
{
    [Fact]
    public async Task A_server_that_never_answers_arrives_as_a_sentence()
    {
        var client = Client(new ThrowingHandler(new HttpRequestException(
            "No connection could be made because the target machine actively refused it. (localhost:5080)")));

        var ex = await Assert.ThrowsAsync<ApiException>(() => client.GetAsync<List<string>>("api/leads"));

        Assert.Equal("ارتباط با سرور برقرار نشد، کمی بعد دوباره امتحان کنید", ex.Message);
        Assert.DoesNotContain("localhost", ex.Message, StringComparison.OrdinalIgnoreCase);
        // Kept for the log line, never shown: the caller still needs to know which call went nowhere.
        Assert.Equal("https://api.test/api/leads", ex.RequestUri);
    }

    [Fact]
    public async Task An_answer_nobody_can_read_stays_a_sentence()
    {
        // A development error page or an HTML gateway body: the shape itself must not travel to a screen.
        var client = Client(new FixedHandler("<html><body>500 Internal Server Error</body></html>"));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync<List<string>>("api/leads"));

        var api = Assert.IsType<ApiException>(ex);
        Assert.DoesNotContain("<html>", api.Message, StringComparison.Ordinal);
        // Neither the markup nor the protocol's English reason phrase — just the number a person can quote.
        Assert.Equal("خطای ارتباط با سرور (500)", api.Message);
        Assert.Equal(500, api.StatusCode);
    }

    [Fact]
    public async Task A_cancelled_call_is_still_a_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Client(new ThrowingHandler(new OperationCanceledException()))
                .GetAsync<List<string>>("api/leads", cts.Token));

        Assert.IsNotType<ApiException>(ex);
    }

    private static OrbitHttpClient Client(HttpMessageHandler handler)
    {
        var options = new OrbitClientOptions { BaseAddress = new Uri("https://api.test/") };

        return new OrbitHttpClient(new HttpClient(handler), new MemoryTokenStore(), new AuthEvents(), options,
            OrbitJson.Default);
    }

    /// <summary>Fails the way a transport does, before any status code exists.</summary>
    private sealed class ThrowingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromException<HttpResponseMessage>(failure);
    }

    /// <summary>Answers, but with markup instead of the documented error shape.</summary>
    private sealed class FixedHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                RequestMessage = request,
                Content = new StringContent(body, System.Text.Encoding.UTF8, "text/html"),
            });
    }
}
