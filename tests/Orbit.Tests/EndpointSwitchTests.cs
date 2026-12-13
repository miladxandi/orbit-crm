using System.Net;
using Orbit.ApiClient;
using Orbit.ApiClient.Auth;
using Orbit.ApiClient.Http;

namespace Orbit.Tests;

/// <summary>
/// A phone or a Windows install can be moved to another server while it keeps running. Nothing restarts, so the
/// only thing standing between that and a silent half-move is how the client turns "api/leads" into a URL: the
/// pooled HttpClient still carries the address the process started with. Were a request ever to go back to being
/// relative, a moved app would keep dialing the old server and the user would get a password error from a
/// machine they are no longer using.
/// </summary>
public sealed class EndpointSwitchTests
{
    [Fact]
    public async Task A_request_follows_the_server_picked_after_the_process_started()
    {
        var captured = new List<Uri>();
        var options = new OrbitClientOptions { BaseAddress = new Uri("https://chosen.test") };

        var http = new HttpClient(new RecordingHandler(captured)) { BaseAddress = new Uri("https://startup.test/") };
        var client = new OrbitHttpClient(http, new MemoryTokenStore(), new AuthEvents(), options, OrbitJson.Default);

        await client.GetAsync<Dictionary<string, string>>("api/leads");

        var uri = Assert.Single(captured);
        Assert.Equal("https://chosen.test/api/leads", uri.ToString());
    }

    [Fact]
    public async Task A_server_hiding_behind_a_subpath_keeps_that_subpath()
    {
        var captured = new List<Uri>();
        // AddOrbitApiClient normalises every base to a trailing slash, which is what keeps a subpath mounted
        // behind a reverse proxy instead of being overwritten by the request's own first segment.
        var options = new OrbitClientOptions { BaseAddress = new Uri("https://crm.example.test/orbit/") };

        var http = new HttpClient(new RecordingHandler(captured)) { BaseAddress = new Uri("https://startup.test/") };
        var client = new OrbitHttpClient(http, new MemoryTokenStore(), new AuthEvents(), options, OrbitJson.Default);

        await client.GetAsync<Dictionary<string, string>>("api/leads");

        var uri = Assert.Single(captured);
        Assert.Equal("https://crm.example.test/orbit/api/leads", uri.ToString());
    }

    /// <summary>Answers every call with a readable body and remembers the address it was actually asked for.</summary>
    private sealed class RecordingHandler(List<Uri> captured) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            captured.Add(request.RequestUri!);

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent("""{"ok":"ok"}""", System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
