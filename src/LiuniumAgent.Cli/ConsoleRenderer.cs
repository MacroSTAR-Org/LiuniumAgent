using System.Text.Json;
using LiuniumAgent.Core;

namespace LiuniumAgent.Cli;

/// <summary>
/// Clean ANSI console rendering helpers for streaming tokens, reasoning, expert rosters,
/// team messages, write_scope hints, and inline approval cards.
/// </summary>
public static class ConsoleRenderer
{
    private static readonly bool UseColor = !Console.IsOutputRedirected && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));

    private static string Color(string code, string text) => UseColor ? $"\x1b[{code}m{text}\x1b[0m" : text;
    public static string Cyan(string text) => Color("36", text);
    public static string Green(string text) => Color("32", text);
    public static string Yellow(string text) => Color("33", text);
    public static string Red(string text) => Color("31", text);
    public static string Magenta(string text) => Color("35", text);
    public static string Dim(string text) => Color("90", text);
    public static string Bold(string text) => Color("1", text);

    public static void PrintBanner(string mode, string workspace, string baseUrl, int toolCount, string sandboxStatus)
    {
        Console.WriteLine();
        Console.WriteLine(Bold(Cyan("╔══════════════════════════════════════════════════════════════╗")));
        Console.WriteLine(Bold(Cyan("║                  LiuniumAgent v0.1.0                         ║")));
        Console.WriteLine(Bold(Cyan("╚══════════════════════════════════════════════════════════════╝")));
        Console.WriteLine($"  {Dim("Kernel:")}    {baseUrl} {Dim("(Liunium v0.1.0)")}");
        Console.WriteLine($"  {Dim("Mode:")}      {Green(mode)}  {Dim("| Tools:")} {toolCount}  {Dim("| Sandbox:")} {sandboxStatus}");
        Console.WriteLine($"  {Dim("Workspace:")} {workspace}");
        Console.WriteLine($"  {Dim("Help:")}      type {Bold("/help")} for commands, or enter your request directly.");
        Console.WriteLine();
    }

    public static void PrintHelp()
    {
        Console.WriteLine(Bold("Commands:"));
        Console.WriteLine($"  {Cyan("/help")}                       Show this help");
        Console.WriteLine($"  {Cyan("/status")}                     Show kernel health, tool readiness & sandbox status");
        Console.WriteLine($"  {Cyan("/mode [experts-core|experts-full]")}  Show or switch active expert mode");
        Console.WriteLine($"  {Cyan("/workspace <path>")}           Switch active workspace project");
        Console.WriteLine($"  {Cyan("/sessions")}                   List sessions and replay last messages");
        Console.WriteLine($"  {Cyan("/wish <goal>")}                Run TinaChat wish-planning -> intent brief check");
        Console.WriteLine($"  {Cyan("/models")}                     List providers, routes & recent invocations");
        Console.WriteLine($"  {Cyan("/provider-add")}               Interactively add an OpenAI-compatible provider");
        Console.WriteLine($"  {Cyan("/approvals")}                  List and resolve pending approvals");
        Console.WriteLine($"  {Cyan("/cancel")}                     Cancel the active run");
        Console.WriteLine($"  {Cyan("/quit")}                       Gracefully stop kernel and exit");
        Console.WriteLine();
    }

    public static void RenderSseEvent(SseEvent ev)
    {
        var type = ev.EventType;
        JsonElement payload = default;
        var hasJson = false;
        try
        {
            using var doc = JsonDocument.Parse(ev.Data);
            payload = doc.RootElement.Clone();
            hasJson = true;
        }
        catch { }

        if (type.Contains("delta", StringComparison.OrdinalIgnoreCase) && hasJson)
        {
            var text = TryGetString(payload, "text") ?? TryGetString(payload, "delta") ?? TryGetString(payload, "content");
            if (!string.IsNullOrEmpty(text))
            {
                Console.Write(text);
                return;
            }
        }

        if (type.Contains("reasoning", StringComparison.OrdinalIgnoreCase) && hasJson)
        {
            var text = TryGetString(payload, "text") ?? TryGetString(payload, "summary");
            if (!string.IsNullOrEmpty(text))
            {
                Console.WriteLine(Dim($"  [thinking] {Truncate(text, 180)}"));
                return;
            }
        }

        if (type.Contains("team_spawn", StringComparison.OrdinalIgnoreCase) && hasJson)
        {
            var handle = TryGetString(payload, "handle") ?? TryGetString(payload, "agent_slug") ?? "specialist";
            var scope = TryGetString(payload, "write_scope");
            var scopeHint = string.IsNullOrEmpty(scope) ? string.Empty : $" {Yellow($"write_scope=[{scope}]")}";
            Console.WriteLine($"  {Magenta($"[spawn] @{handle}")}{scopeHint}");
            return;
        }

        if (type.Contains("team_message", StringComparison.OrdinalIgnoreCase) && hasJson)
        {
            var kind = TryGetString(payload, "kind") ?? "update";
            var from = TryGetString(payload, "from") ?? TryGetString(payload, "sender") ?? "?";
            var target = TryGetString(payload, "target") ?? "all";
            var content = TryGetString(payload, "content") ?? string.Empty;
            Console.WriteLine($"  {Cyan($"[team:{kind}]")} {Bold(from)} -> {Bold(target)}: {Truncate(content, 160)}");
            return;
        }

        if (type.Contains("team_plan", StringComparison.OrdinalIgnoreCase) && hasJson)
        {
            Console.WriteLine($"  {Green("[plan]")} {Truncate(ev.Data, 160)}");
            return;
        }

        if (type.Contains("tool", StringComparison.OrdinalIgnoreCase) && hasJson)
        {
            var toolId = TryGetString(payload, "tool_id") ?? TryGetString(payload, "tool") ?? type;
            var status = TryGetString(payload, "status") ?? "";
            Console.WriteLine($"  {Dim($"[tool] {toolId} {status}")}");
            return;
        }

        if (type.Contains("approval", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine();
            Console.WriteLine(Yellow($"  [awaiting_approval] Run paused for human approval. ({Truncate(ev.Data, 140)})"));
            return;
        }

        if (type.Contains("error", StringComparison.OrdinalIgnoreCase) || type.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine();
            Console.WriteLine(Red($"  [{type}] {Truncate(ev.Data, 240)}"));
            return;
        }

        if (type is "run.completed" or "completed" or "turn.completed")
        {
            Console.WriteLine();
            Console.WriteLine(Green($"  [{type}]"));
        }
    }

    public static void PrintApprovalCard(JsonElement approval)
    {
        var id = TryGetString(approval, "id") ?? "?";
        var tool = TryGetString(approval, "tool_id") ?? TryGetString(approval, "tool") ?? "unknown";
        var risk = TryGetString(approval, "risk") ?? "unknown";
        var summary = TryGetString(approval, "summary") ?? TryGetString(approval, "parameters_preview") ?? "";
        var status = TryGetString(approval, "status") ?? "pending";
        var runId = TryGetString(approval, "run_id") ?? "";

        var riskBadge = risk.Equals("high", StringComparison.OrdinalIgnoreCase) ? Red(risk.ToUpperInvariant())
            : risk.Equals("medium", StringComparison.OrdinalIgnoreCase) ? Yellow(risk.ToUpperInvariant())
            : Green(risk.ToUpperInvariant());

        Console.WriteLine(Yellow("┌─ Approval Request ───────────────────────────────────────────"));
        Console.WriteLine($"│ {Dim("ID:")}      {id}");
        Console.WriteLine($"│ {Dim("Run:")}     {runId}");
        Console.WriteLine($"│ {Dim("Tool:")}    {Bold(tool)}   {Dim("Risk:")} {riskBadge}   {Dim("Status:")} {status}");
        if (!string.IsNullOrWhiteSpace(summary))
            Console.WriteLine($"│ {Dim("Summary:")} {Truncate(summary, 200)}");
        Console.WriteLine(Yellow("└──────────────────────────────────────────────────────────────"));
    }

    public static string? TryGetString(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Array => string.Join(", ", v.EnumerateArray().Select(x => x.ToString())),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => v.GetRawText()
        };
    }

    public static string Truncate(string s, int max)
    {
        var clean = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= max ? clean : clean[..max] + "...";
    }
}
