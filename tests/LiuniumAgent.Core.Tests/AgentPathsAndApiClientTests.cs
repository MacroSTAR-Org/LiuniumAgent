using System.Net;
using System.Text;
using System.Text.Json;
using LiuniumAgent.Core;
using Xunit;

namespace LiuniumAgent.Core.Tests;

public sealed class AgentPathsAndApiClientTests
{
    [Fact]
    public void CanonicalizePath_PreservesFilesystemRoot_AndTrimsTrailingSeparators()
    {
        var cwd = Path.GetFullPath(Environment.CurrentDirectory);
        var root = Path.GetPathRoot(cwd);
        Assert.False(string.IsNullOrEmpty(root));

        // Regression: trimming the trailing separator off a root produced "C:" (a drive-relative path
        // that resolves against the current directory) on Windows and "" on Unix.
        Assert.Equal(root, AgentPaths.CanonicalizePath(root!));

        var dir = Path.Combine(root!, "liunium-agent-canonicalize-test");
        Assert.Equal(dir, AgentPaths.CanonicalizePath(dir + Path.DirectorySeparatorChar));
        Assert.Equal(dir, AgentPaths.CanonicalizePath(dir + Path.AltDirectorySeparatorChar));
        Assert.Equal(dir, AgentPaths.CanonicalizePath(dir));
    }

    [Fact]
    public async Task Dispose_DoesNotDisposeInjectedHttpClient_UsedByStorageScopeSiblings()
    {
        var handler = new RecordingHandler();
        var http = new HttpClient(handler);
        try
        {
            var root = new LiuniumApiClient("http://127.0.0.1:1/", "host-control-token", http);
            var scoped = root.WithStorageScope("storage-1");

            // Disposing either view must not tear down the shared transport of the other.
            root.Dispose();

            var health = await scoped.GetHealthAsync();
            Assert.Equal("ok", health.GetProperty("status").GetString());

            var last = handler.Requests[^1];
            Assert.Equal("/api/v1/health", last.Path);
            Assert.Equal("host-control-token", last.HostControl);
            Assert.Equal("storage-1", last.StorageId);

            scoped.Dispose();
            var again = await http.GetAsync("http://127.0.0.1:1/ping");
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        }
        finally
        {
            http.Dispose();
        }
    }

    private sealed record RecordedRequest(string? Path, string? HostControl, string? StorageId);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.RequestUri?.AbsolutePath,
                Header(request, LiuniumApiClient.HostControlHeader),
                Header(request, LiuniumApiClient.StorageScopeHeader)));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"ok"}""", Encoding.UTF8, "application/json")
            });
        }

        private static string? Header(HttpRequestMessage request, string name)
        {
            if (request.Headers.TryGetValues(name, out var values))
                return values.FirstOrDefault();
            return null;
        }
    }
}
