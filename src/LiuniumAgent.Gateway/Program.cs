using LiuniumAgent.Core;

namespace LiuniumAgent.Gateway;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var dataRoot = GetOption(args, "--data-root") ?? AgentPaths.ResolveDataRoot();
        var workspace = Path.GetFullPath(GetOption(args, "--workspace") ?? Environment.CurrentDirectory);
        var kernelUrl = GetOption(args, "--kernel-url") ?? "http://127.0.0.1:5000";
        var port = int.TryParse(GetOption(args, "--port"), out var p) ? p : 0;
        var token = AgentConfig.EnsureHostControlToken(dataRoot);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        await using var gateway = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = kernelUrl,
            HostControlToken = token,
            WorkspaceRoot = workspace,
            Port = port
        }, cts.Token).ConfigureAwait(false);

        Console.WriteLine(gateway.BaseUrl);
        try { await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
