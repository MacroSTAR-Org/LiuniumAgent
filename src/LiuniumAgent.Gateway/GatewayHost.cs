using System.Security.Cryptography;
using System.Text;
using LiuniumAgent.Core;
using LiuniumAgent.ToolHost;
using Microsoft.AspNetCore.Http.Features;

namespace LiuniumAgent.Gateway;

public sealed record GatewayOptions
{
    public required string KernelBaseUrl { get; init; }
    public required string HostControlToken { get; init; }
    public required string WorkspaceRoot { get; init; }
    public int Port { get; init; } = 0;
}

/// <summary>
/// Loopback ASP.NET Core client gateway sitting alongside the frozen Liunium v0.1.0 kernel.
/// Proxies /api/v1/* (including unbuffered SSE) and serves read-only FS, VCS diff, and real PTY WS endpoints.
/// </summary>
public sealed class GatewayHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly PtyManager _ptyManager;
    private readonly HttpClient _proxyHttp;

    public string BaseUrl { get; }
    public int Port { get; }

    private GatewayHost(WebApplication app, PtyManager ptyManager, HttpClient proxyHttp, int port)
    {
        _app = app;
        _ptyManager = ptyManager;
        _proxyHttp = proxyHttp;
        Port = port;
        BaseUrl = $"http://127.0.0.1:{port}";
    }

    public static async Task<GatewayHost> StartAsync(GatewayOptions options, CancellationToken ct = default)
    {
        // Bind port 0 when the caller did not pin a port and let Kestrel report the port it actually
        // got. Probing for a free port with a throwaway TcpListener and closing it again (the previous
        // behaviour) left a TOCTOU window in which another process could steal the port before
        // Kestrel bound it, which failed gateway startup with "address already in use".
        var requestedPort = options.Port > 0 ? options.Port : 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{requestedPort}");

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

        var fs = new WorkspaceFsService(options.WorkspaceRoot);
        var vcs = new VcsService(fs.Guard);
        var pty = new PtyManager(fs.Guard);
        var proxyHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var expectedTokenBytes = Encoding.UTF8.GetBytes(options.HostControlToken);

        bool IsAuthorized(HttpContext ctx)
        {
            if (ctx.Request.Path.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase))
                return true;

            var headerVal = ctx.Request.Headers[LiuniumApiClient.HostControlHeader].FirstOrDefault();
            if (!string.IsNullOrEmpty(headerVal) && FixedEquals(headerVal, expectedTokenBytes))
                return true;

            // Allow query token specifically for WebSocket upgrade handshakes.
            if (ctx.WebSockets.IsWebSocketRequest)
            {
                var qToken = ctx.Request.Query["token"].FirstOrDefault();
                if (!string.IsNullOrEmpty(qToken) && FixedEquals(qToken, expectedTokenBytes))
                    return true;
            }
            return false;
        }

        app.Use(async (ctx, next) =>
        {
            if (!IsAuthorized(ctx))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { code = "forbidden", message = "Invalid or missing host control token." }, ctx.RequestAborted).ConfigureAwait(false);
                return;
            }
            await next().ConfigureAwait(false);
        });

        // ── Read-only Workspace FS Tree, Fuzzy Search & Reader ──────────────────

        app.MapGet("/client/v1/fs/tree", async (HttpContext ctx, string? path, int? depth, bool? include_hidden) =>
        {
            try
            {
                var vcsMap = await vcs.GetStatusMapAsync(ctx.RequestAborted).ConfigureAwait(false);
                var dto = fs.GetTree(path, depth ?? 2, include_hidden ?? false, vcsMap);
                return Results.Ok(dto);
            }
            catch (ToolBoundaryException ex) { return Results.Json(new { code = ex.Code, message = ex.Message }, statusCode: 403); }
            catch (DirectoryNotFoundException ex) { return Results.Json(new { code = "not_found", message = ex.Message }, statusCode: 404); }
        });

        app.MapGet("/client/v1/fs/search", async (HttpContext ctx, string? q, int? limit) =>
        {
            var vcsMap = await vcs.GetStatusMapAsync(ctx.RequestAborted).ConfigureAwait(false);
            return Results.Ok(fs.Search(q, limit ?? 50, vcsMap));
        });

        app.MapGet("/client/v1/fs/read", async (HttpContext ctx, string path, int? start_line, int? end_line, int? max_bytes) =>
        {
            try
            {
                var dto = await fs.ReadFileAsync(path, start_line, end_line, max_bytes, ctx.RequestAborted).ConfigureAwait(false);
                return Results.Ok(dto);
            }
            catch (ToolBoundaryException ex) { return Results.Json(new { code = ex.Code, message = ex.Message }, statusCode: 403); }
            catch (FileNotFoundException ex) { return Results.Json(new { code = "not_found", message = ex.Message }, statusCode: 404); }
            catch (InvalidDataException ex) { return Results.Json(new { code = "binary_file", message = ex.Message }, statusCode: 415); }
        });

        app.MapGet("/client/v1/fs/symbols", (string? q, int? limit) =>
            Results.Ok(fs.SearchSymbols(q, limit ?? 50)));

        // ── Read-only VCS Status, Diff & Pre-Approval Preview Diff ──────────────

        app.MapGet("/client/v1/vcs/status", async Task<IResult> (HttpContext ctx) =>
            Results.Ok(await vcs.GetStatusAsync(ctx.RequestAborted).ConfigureAwait(false)));

        app.MapGet("/client/v1/vcs/diff", async (HttpContext ctx, string path, bool? staged) =>
        {
            try
            {
                return Results.Ok(await vcs.GetDiffAsync(path, staged ?? false, ctx.RequestAborted).ConfigureAwait(false));
            }
            catch (ToolBoundaryException ex) { return Results.Json(new { code = ex.Code, message = ex.Message }, statusCode: 403); }
        });

        app.MapPost("/client/v1/vcs/preview-diff", async (HttpContext ctx, PreviewDiffRequestDto req) =>
        {
            try
            {
                return Results.Ok(await vcs.PreviewToolDiffAsync(req, ctx.RequestAborted).ConfigureAwait(false));
            }
            catch (ToolBoundaryException ex) { return Results.Json(new { code = ex.Code, message = ex.Message }, statusCode: 403); }
        });

        // ── Real Interactive OS PTY REST + WebSocket Endpoints ──────────────────

        app.MapPost("/client/v1/pty", (CreatePtyRequestDto? req) =>
        {
            try
            {
                return Results.Ok(pty.Create(req ?? new CreatePtyRequestDto()));
            }
            catch (ToolBoundaryException ex) { return Results.Json(new { code = ex.Code, message = ex.Message }, statusCode: 403); }
            catch (DirectoryNotFoundException ex) { return Results.Json(new { code = "not_found", message = ex.Message }, statusCode: 404); }
            catch (NotSupportedException ex) { return Results.Json(new { code = "pty_unsupported", message = ex.Message }, statusCode: 501); }
            catch (InvalidOperationException ex) { return Results.Json(new { code = "pty_backend_unavailable", message = ex.Message }, statusCode: 503); }
        });

        app.MapGet("/client/v1/pty", (string? session_id) => Results.Ok(pty.List(session_id)));

        app.MapPost("/client/v1/pty/{id}/resize", async (string id, ResizePtyRequestDto req, HttpContext ctx) =>
        {
            var ok = await pty.ResizeAsync(id, req.Cols, req.Rows, ctx.RequestAborted).ConfigureAwait(false);
            return ok ? Results.Ok(new { ok = true }) : Results.NotFound();
        });

        app.MapDelete("/client/v1/pty/{id}", async (string id) =>
        {
            var ok = await pty.CloseAsync(id).ConfigureAwait(false);
            return ok ? Results.Ok(new { ok = true }) : Results.NotFound();
        });

        app.Map("/client/v1/pty/{id}/ws", async (string id, HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            if (!pty.TryGet(id, out var handle))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            await handle.AttachWebSocketAsync(ws, ctx.RequestAborted).ConfigureAwait(false);
        });

        // ── Transparent Kernel /api/v1/* Reverse Proxy (with unbuffered SSE) ────

        app.Map("/api/v1/{**catchAll}", async (HttpContext ctx) =>
        {
            var targetUri = $"{options.KernelBaseUrl.TrimEnd('/')}{ctx.Request.Path}{ctx.Request.QueryString}";
            using var reqMsg = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), targetUri);

            if (ctx.Request.ContentLength is > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
            {
                reqMsg.Content = new StreamContent(ctx.Request.Body);
                if (!string.IsNullOrEmpty(ctx.Request.ContentType))
                    reqMsg.Content.Headers.TryAddWithoutValidation("Content-Type", ctx.Request.ContentType);
            }

            foreach (var header in ctx.Request.Headers)
            {
                if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)
                    || header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                    || header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                    || header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase))
                    continue;
                reqMsg.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            }

            using var resp = await proxyHttp.SendAsync(reqMsg, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted).ConfigureAwait(false);
            ctx.Response.StatusCode = (int)resp.StatusCode;

            foreach (var h in resp.Headers)
            {
                if (h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                ctx.Response.Headers[h.Key] = h.Value.ToArray();
            }
            foreach (var h in resp.Content.Headers)
            {
                if (h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                    && resp.Content.Headers.ContentType?.MediaType == "text/event-stream")
                    continue;
                ctx.Response.Headers[h.Key] = h.Value.ToArray();
            }

            var isSse = string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
            if (isSse)
            {
                ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                await using var src = await resp.Content.ReadAsStreamAsync(ctx.RequestAborted).ConfigureAwait(false);
                var buf = new byte[4096];
                while (true)
                {
                    var n = await src.ReadAsync(buf, ctx.RequestAborted).ConfigureAwait(false);
                    if (n <= 0) break;
                    await ctx.Response.Body.WriteAsync(buf.AsMemory(0, n), ctx.RequestAborted).ConfigureAwait(false);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted).ConfigureAwait(false);
                }
            }
            else
            {
                await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted).ConfigureAwait(false);
            }
        });

        await app.StartAsync(ct).ConfigureAwait(false);
        var boundPort = ResolveBoundPort(app, requestedPort);
        return new GatewayHost(app, pty, proxyHttp, boundPort);
    }

    private static int ResolveBoundPort(WebApplication app, int requestedPort)
    {
        if (requestedPort > 0)
            return requestedPort;

        try
        {
            // Kestrel replaces a "port 0" address with the port it actually bound once the server
            // starts, and the addresses feature is what app.Urls reads.
            foreach (var url in app.Urls)
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Port > 0)
                    return uri.Port;
            }
        }
        catch
        {
            // Fall through: the caller still gets the requested port.
        }

        return requestedPort;
    }

    private static bool FixedEquals(string provided, byte[] expectedBytes)
    {
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return providedBytes.Length == expectedBytes.Length
               && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    public async ValueTask DisposeAsync()
    {
        await _ptyManager.DisposeAsync().ConfigureAwait(false);
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _proxyHttp.Dispose();
    }
}
