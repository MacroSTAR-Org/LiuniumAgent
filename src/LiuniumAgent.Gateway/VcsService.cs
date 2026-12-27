using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
using LiuniumAgent.ToolHost;

namespace LiuniumAgent.Gateway;

public sealed record VcsFileChangeDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("staged")] bool Staged,
    [property: JsonPropertyName("unstaged")] bool Unstaged,
    [property: JsonPropertyName("additions")] int Additions,
    [property: JsonPropertyName("deletions")] int Deletions);

public sealed record VcsStatusResponseDto(
    [property: JsonPropertyName("is_git_repo")] bool IsGitRepo,
    [property: JsonPropertyName("branch")] string? Branch,
    [property: JsonPropertyName("ahead")] int Ahead,
    [property: JsonPropertyName("behind")] int Behind,
    [property: JsonPropertyName("changes")] IReadOnlyList<VcsFileChangeDto> Changes);

public sealed record VcsDiffResponseDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("diff")] string Diff,
    [property: JsonPropertyName("additions")] int Additions,
    [property: JsonPropertyName("deletions")] int Deletions,
    [property: JsonPropertyName("is_new_file")] bool IsNewFile);

public sealed record PreviewDiffRequestDto(
    [property: JsonPropertyName("tool_id")] string ToolId,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("content")] string? Content = null,
    [property: JsonPropertyName("target")] string? Target = null,
    [property: JsonPropertyName("replacement")] string? Replacement = null);

/// <summary>
/// Read-only Git status, unified diff, and pre-approval write/edit diff preview service.
/// </summary>
public sealed class VcsService
{
    private readonly PathGuard _guard;

    public VcsService(PathGuard guard)
    {
        _guard = guard;
    }

    public async Task<VcsStatusResponseDto> GetStatusAsync(CancellationToken ct)
    {
        var statusRes = await RunGitAsync(["status", "--porcelain=v2", "--branch"], ct).ConfigureAwait(false);
        if (statusRes.ExitCode != 0)
            return new VcsStatusResponseDto(false, null, 0, 0, []);

        string? branch = null;
        var ahead = 0;
        var behind = 0;
        var fileStates = new Dictionary<string, (string Status, bool Staged, bool Unstaged)>(StringComparer.Ordinal);

        foreach (var rawLine in statusRes.Stdout.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;

            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = line["# branch.head ".Length..].Trim();
            }
            else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var ab = line["# branch.ab ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (ab.Length >= 1 && int.TryParse(ab[0].TrimStart('+'), out var a)) ahead = a;
                if (ab.Length >= 2 && int.TryParse(ab[1].TrimStart('-'), out var b)) behind = Math.Abs(b);
            }
            else if (line.StartsWith("? ", StringComparison.Ordinal))
            {
                var rel = line[2..].Trim();
                fileStates[rel] = ("?", false, true);
            }
            else if (line.StartsWith("1 ", StringComparison.Ordinal) || line.StartsWith("2 ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ', 9);
                if (parts.Length < 9) continue;
                var xy = parts[1];
                var staged = xy.Length >= 1 && xy[0] != '.';
                var unstaged = xy.Length >= 2 && xy[1] != '.';
                var pathField = line.StartsWith("2 ", StringComparison.Ordinal)
                    ? parts[8].Split('\t')[0]
                    : parts[8];

                var statusChar = xy.Length >= 2 && xy[1] != '.' ? xy[1] : xy[0];
                fileStates[pathField] = (statusChar.ToString(), staged, unstaged);
            }
        }

        var stats = new Dictionary<string, (int Add, int Del)>(StringComparer.Ordinal);
        await AccumulateNumStatAsync(["diff", "--numstat"], stats, ct).ConfigureAwait(false);
        await AccumulateNumStatAsync(["diff", "--cached", "--numstat"], stats, ct).ConfigureAwait(false);

        var changes = fileStates
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv =>
            {
                var (add, del) = stats.GetValueOrDefault(kv.Key);
                return new VcsFileChangeDto(kv.Key, kv.Value.Status, kv.Value.Staged, kv.Value.Unstaged, add, del);
            })
            .ToList();

        return new VcsStatusResponseDto(true, branch, ahead, behind, changes);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetStatusMapAsync(CancellationToken ct)
    {
        var st = await GetStatusAsync(ct).ConfigureAwait(false);
        return st.Changes.ToDictionary(c => c.Path, c => c.Status, StringComparer.Ordinal);
    }

    public async Task<VcsDiffResponseDto> GetDiffAsync(string rawPath, bool staged, CancellationToken ct)
    {
        var full = _guard.ResolveReadPath(rawPath);
        var rel = _guard.ToDisplayRelative(full);

        var args = staged
            ? new[] { "diff", "--cached", "--", rel }
            : new[] { "diff", "--", rel };
        var res = await RunGitAsync(args, ct).ConfigureAwait(false);

        if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout))
        {
            var (add, del) = CountDiffLines(res.Stdout);
            return new VcsDiffResponseDto(rel, res.Stdout, add, del, IsNewFile: res.Stdout.Contains("--- /dev/null", StringComparison.Ordinal));
        }

        // Untracked new file: synthesize unified diff so Split Diff renders properly.
        if (File.Exists(full))
        {
            var text = await File.ReadAllTextAsync(full, Encoding.UTF8, ct).ConfigureAwait(false);
            var diff = BuildUnifiedDiff(rel, original: null, updated: text);
            var (add, del) = CountDiffLines(diff);
            return new VcsDiffResponseDto(rel, diff, add, del, IsNewFile: true);
        }

        return new VcsDiffResponseDto(rel, string.Empty, 0, 0, IsNewFile: false);
    }

    public async Task<VcsDiffResponseDto> PreviewToolDiffAsync(PreviewDiffRequestDto req, CancellationToken ct)
    {
        var full = _guard.ResolveWritePath(req.Path);
        var rel = _guard.ToDisplayRelative(full);

        var exists = File.Exists(full);
        var original = exists ? await File.ReadAllTextAsync(full, Encoding.UTF8, ct).ConfigureAwait(false) : null;
        string updated;

        if (string.Equals(req.ToolId, "edit_file", StringComparison.OrdinalIgnoreCase))
        {
            var baseText = original ?? string.Empty;
            if (!string.IsNullOrEmpty(req.Target) && req.Replacement is not null)
            {
                var idx = baseText.IndexOf(req.Target, StringComparison.Ordinal);
                updated = idx >= 0
                    ? baseText[..idx] + req.Replacement + baseText[(idx + req.Target.Length)..]
                    : baseText;
            }
            else
            {
                updated = baseText;
            }
        }
        else
        {
            updated = req.Content ?? string.Empty;
        }

        var diff = await ComputeUnifiedDiffViaGitAsync(rel, original, updated, ct).ConfigureAwait(false);
        var (add, del) = CountDiffLines(diff);
        return new VcsDiffResponseDto(rel, diff, add, del, IsNewFile: !exists);
    }

    private async Task<string> ComputeUnifiedDiffViaGitAsync(string rel, string? original, string updated, CancellationToken ct)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"liunium-diff-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var oldPath = Path.Combine(tempDir, "old.txt");
            var newPath = Path.Combine(tempDir, "new.txt");
            await File.WriteAllTextAsync(oldPath, original ?? string.Empty, new UTF8Encoding(false), ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(newPath, updated, new UTF8Encoding(false), ct).ConfigureAwait(false);

            var res = await RunGitAsync(["diff", "--no-index", "--unified=3", "--", oldPath, newPath], ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(res.Stdout))
            {
                var lines = res.Stdout.Split('\n').Select(l =>
                {
                    if (l.StartsWith("--- ", StringComparison.Ordinal))
                        return original is null ? "--- /dev/null" : $"--- a/{rel}";
                    if (l.StartsWith("+++ ", StringComparison.Ordinal))
                        return $"+++ b/{rel}";
                    if (l.StartsWith("diff --git ", StringComparison.Ordinal))
                        return $"diff --git a/{rel} b/{rel}";
                    return l;
                });
                return string.Join('\n', lines);
            }
        }
        catch
        {
            // Fall back to pure managed unified diff below.
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        return BuildUnifiedDiff(rel, original, updated);
    }

    public static string BuildUnifiedDiff(string relPath, string? original, string updated)
    {
        var newLines = SplitLines(updated);
        if (original is null)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"diff --git a/{relPath} b/{relPath}");
            sb.AppendLine("new file mode 100644");
            sb.AppendLine("--- /dev/null");
            sb.AppendLine($"+++ b/{relPath}");
            sb.AppendLine($"@@ -0,0 +1,{newLines.Length} @@");
            foreach (var line in newLines) sb.Append('+').AppendLine(line);
            return sb.ToString();
        }

        var oldLines = SplitLines(original);
        if (oldLines.SequenceEqual(newLines)) return string.Empty;

        var prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length && oldLines[prefix] == newLines[prefix])
            prefix++;

        var suffix = 0;
        while (suffix < oldLines.Length - prefix && suffix < newLines.Length - prefix
               && oldLines[oldLines.Length - 1 - suffix] == newLines[newLines.Length - 1 - suffix])
            suffix++;

        var ctxStart = Math.Max(0, prefix - 3);
        var oldEnd = oldLines.Length - suffix;
        var newEnd = newLines.Length - suffix;
        var ctxEndOld = Math.Min(oldLines.Length, oldEnd + 3);
        var ctxEndNew = Math.Min(newLines.Length, newEnd + 3);

        var buf = new StringBuilder();
        buf.AppendLine($"diff --git a/{relPath} b/{relPath}");
        buf.AppendLine($"--- a/{relPath}");
        buf.AppendLine($"+++ b/{relPath}");
        buf.AppendLine($"@@ -{ctxStart + 1},{ctxEndOld - ctxStart} +{ctxStart + 1},{ctxEndNew - ctxStart} @@");
        for (var i = ctxStart; i < prefix; i++) buf.Append(' ').AppendLine(oldLines[i]);
        for (var i = prefix; i < oldEnd; i++) buf.Append('-').AppendLine(oldLines[i]);
        for (var i = prefix; i < newEnd; i++) buf.Append('+').AppendLine(newLines[i]);
        for (var i = oldEnd; i < ctxEndOld; i++) buf.Append(' ').AppendLine(oldLines[i]);
        return buf.ToString();
    }

    private async Task AccumulateNumStatAsync(string[] args, Dictionary<string, (int Add, int Del)> stats, CancellationToken ct)
    {
        var res = await RunGitAsync(args, ct).ConfigureAwait(false);
        if (res.ExitCode != 0) return;

        foreach (var rawLine in res.Stdout.Split('\n'))
        {
            var parts = rawLine.TrimEnd('\r').Split('\t');
            if (parts.Length < 3) continue;
            var add = int.TryParse(parts[0], out var a) ? a : 0;
            var del = int.TryParse(parts[1], out var d) ? d : 0;
            var path = parts[2];
            var cur = stats.GetValueOrDefault(path);
            stats[path] = (cur.Add + add, cur.Del + del);
        }
    }

    private static (int Additions, int Deletions) CountDiffLines(string diff)
    {
        var add = 0;
        var del = 0;
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal)) add++;
            else if (line.StartsWith('-') && !line.StartsWith("---", StringComparison.Ordinal)) del++;
        }
        return (add, del);
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length == 0) return [];
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var parts = normalized.Split('\n');
        return parts.Length > 0 && parts[^1].Length == 0 ? parts[..^1] : parts;
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunGitAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = _guard.WorkspaceRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment.Remove("TINADEC_HOST_CONTROL_TOKEN");
        psi.Environment.Remove("LIUNIUM_MAGPIE_API_KEY");

        Process? proc = null;
        try
        {
            proc = Process.Start(psi);
            if (proc is null) return (-1, "", "Failed to spawn git");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (proc.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            // A timed-out/cancelled git invocation must not leave an orphaned git process (and a
            // discarded Process handle) behind: kill the tree before unwinding.
            try
            {
                if (proc is { HasExited: false })
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            return (-1, "", ex.Message);
        }
        finally
        {
            try { proc?.Dispose(); } catch { }
        }
    }
}
