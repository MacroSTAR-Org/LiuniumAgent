using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Liunium.Contracts.Dtos;

namespace LiuniumAgent.ToolHost;

/// <summary>
/// Real cross-platform local tool executor guarded by <see cref="PathGuard"/> and Liunium approval flags.
/// </summary>
public sealed class BuiltinTools
{
    private const int DefaultMaxReadBytes = 64 * 1024;
    private const int HardMaxReadBytes = 512 * 1024;
    private const int DefaultMaxOutputChars = 32 * 1024;
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", ".vs", ".idea", "__pycache__"
    };

    private static readonly HashSet<string> MutatingTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "write_file", "edit_file", "replace_lines", "insert_line", "delete_line", "run_command", "shell", "git_commit"
    };

    private readonly PathGuard _defaultGuard;

    public BuiltinTools(PathGuard defaultGuard)
    {
        _defaultGuard = defaultGuard;
    }

    public bool CanHandle(string toolId) =>
        toolId.ToLowerInvariant() is
            "read_file" or "list_dir" or "ls" or "stat" or "search_text" or "find_files" or "file_search" or
            "write_file" or "edit_file" or "replace_lines" or "insert_line" or "delete_line" or
            "run_command" or "shell" or
            "git_status" or "git_diff" or "git_log" or "git_commit";

    public async Task<ToolWireResponseDto> ExecuteAsync(ToolWireRequestDto request, CancellationToken ct)
    {
        var toolId = request.ToolId.Trim().ToLowerInvariant();
        var guard = BuildGuard(request.ExecutionContext);

        // Defense-in-depth: never execute a mutating tool unless the Liunium kernel explicitly approved it.
        if (MutatingTools.Contains(toolId) && !request.Approved)
        {
            return Fail(request.ToolCallId, "approval_required",
                $"Tool '{toolId}' mutates workspace or runs external commands and requires kernel approval.");
        }

        var args = request.Params;
        try
        {
            return toolId switch
            {
                "read_file" => await ReadFileAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "list_dir" or "ls" => ListDir(request.ToolCallId, guard, args),
                "stat" => StatPath(request.ToolCallId, guard, args),
                "search_text" or "file_search" => await SearchTextAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "find_files" => FindFiles(request.ToolCallId, guard, args),
                "write_file" => await WriteFileAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "edit_file" => await EditFileAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "replace_lines" => await ReplaceLinesAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "insert_line" => await InsertLineAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "delete_line" => await DeleteLineAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "run_command" or "shell" => await RunCommandAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                "git_status" => await RunGitAsync(request.ToolCallId, guard, BuildGitStatusArgs(args), 30, ct).ConfigureAwait(false),
                "git_diff" => await RunGitAsync(request.ToolCallId, guard, BuildGitDiffArgs(guard, args), 30, ct).ConfigureAwait(false),
                "git_log" => await RunGitAsync(request.ToolCallId, guard, BuildGitLogArgs(args), 30, ct).ConfigureAwait(false),
                "git_commit" => await GitCommitAsync(request.ToolCallId, guard, args, ct).ConfigureAwait(false),
                _ => Fail(request.ToolCallId, "unknown_tool", $"Unknown built-in tool '{request.ToolId}'.")
            };
        }
        catch (ToolBoundaryException ex)
        {
            return Fail(request.ToolCallId, ex.Code, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Fail(request.ToolCallId, "permission_denied", ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return Fail(request.ToolCallId, "file_not_found", ex.Message);
        }
        catch (DirectoryNotFoundException ex)
        {
            return Fail(request.ToolCallId, "directory_not_found", ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Fail(request.ToolCallId, "cancelled", "Tool execution was cancelled.");
        }
        catch (Exception ex)
        {
            return Fail(request.ToolCallId, "execution_error", ex.Message);
        }
    }

    private PathGuard BuildGuard(ToolExecutionContextDto? ctx)
    {
        if (ctx is null) return _defaultGuard;

        var primary = !string.IsNullOrWhiteSpace(ctx.WorkingDirectory)
            ? ctx.WorkingDirectory
            : ctx.WorkspaceRoots.FirstOrDefault()?.Path;

        var readRoots = new List<string>(_defaultGuard.AdditionalReadRoots);
        foreach (var r in ctx.ReadRoots)
        {
            if (!string.IsNullOrWhiteSpace(r.Path))
                readRoots.Add(r.Path);
        }

        if (string.IsNullOrWhiteSpace(primary))
            return readRoots.Count == _defaultGuard.AdditionalReadRoots.Count
                ? _defaultGuard
                : new PathGuard(_defaultGuard.WorkspaceRoot, readRoots);

        return new PathGuard(primary, readRoots);
    }

    private static async Task<ToolWireResponseDto> ReadFileAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath");
        if (string.IsNullOrWhiteSpace(rawPath))
            return Fail(callId, "invalid_params", "Missing required parameter 'path' (or 'filepath').");

        var fullPath = guard.ResolveReadPath(rawPath);
        if (!File.Exists(fullPath))
            return Fail(callId, "file_not_found", $"File not found: '{rawPath}'.");

        var maxBytes = Math.Clamp(GetInt(args, "max_bytes") ?? DefaultMaxReadBytes, 256, HardMaxReadBytes);
        var startLine = GetInt(args, "start_line");
        var endLine = GetInt(args, "end_line");

        var bytes = await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false);
        // Binary heuristic: check first 8 KiB for NUL byte.
        var sampleLen = Math.Min(bytes.Length, 8192);
        for (var i = 0; i < sampleLen; i++)
        {
            if (bytes[i] == 0)
                return Fail(callId, "binary_file", $"File '{rawPath}' appears to be binary and cannot be read as UTF-8 text.");
        }

        var text = Encoding.UTF8.GetString(bytes);
        var lines = text.Split('\n');
        var totalLines = lines.Length;
        var truncated = false;

        string content;
        int actualStart = 1;
        int actualEnd = totalLines;

        if (startLine.HasValue || endLine.HasValue)
        {
            actualStart = Math.Max(1, startLine ?? 1);
            actualEnd = Math.Min(totalLines, endLine ?? totalLines);
            if (actualStart > actualEnd && totalLines > 0)
            {
                content = string.Empty;
            }
            else
            {
                content = string.Join('\n', lines.Skip(actualStart - 1).Take(Math.Max(0, actualEnd - actualStart + 1)));
            }
        }
        else
        {
            content = text;
        }

        var encodedBytes = Encoding.UTF8.GetByteCount(content);
        if (encodedBytes > maxBytes)
        {
            var sliced = Encoding.UTF8.GetBytes(content);
            var safeLen = maxBytes;
            // Back off over continuation bytes so the cut never lands mid-sequence, then drop a
            // trailing multi-byte lead byte whose continuations were cut away (a 2/3/4-byte lead at
            // the very last kept position can never be complete). Without the second step the
            // truncated content ended in U+FFFD.
            while (safeLen > 0 && (sliced[safeLen - 1] & 0xC0) == 0x80) safeLen--;
            if (safeLen > 0 && sliced[safeLen - 1] >= 0xC0) safeLen--;
            content = Encoding.UTF8.GetString(sliced, 0, safeLen);
            truncated = true;
        }

        return Ok(callId, new
        {
            path = guard.ToDisplayRelative(fullPath),
            total_lines = totalLines,
            start_line = actualStart,
            end_line = actualEnd,
            bytes = bytes.Length,
            truncated,
            content
        });
    }

    private static ToolWireResponseDto ListDir(long callId, PathGuard guard, JsonElement? args)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "dirpath") ?? ".";
        var recursive = GetBool(args, "recursive") ?? false;
        var maxEntries = Math.Clamp(GetInt(args, "max_entries") ?? 200, 1, 2000);

        var fullDir = guard.ResolveReadPath(rawPath);
        if (!Directory.Exists(fullDir))
            return Fail(callId, "directory_not_found", $"Directory not found: '{rawPath}'.");

        var items = new List<object>();
        var truncated = false;

        void Walk(string dir)
        {
            if (items.Count >= maxEntries) { truncated = true; return; }

            IEnumerable<string> subEntries;
            try { subEntries = Directory.EnumerateFileSystemEntries(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase); }
            catch (UnauthorizedAccessException) { return; }

            foreach (var entry in subEntries)
            {
                if (items.Count >= maxEntries) { truncated = true; return; }
                string resolvedEntry;
                try
                {
                    resolvedEntry = guard.ResolveReadPath(entry);
                }
                catch (ToolBoundaryException)
                {
                    continue;
                }

                var name = Path.GetFileName(entry);
                var isDir = Directory.Exists(resolvedEntry);
                if (isDir && IgnoredDirs.Contains(name)) continue;

                long? size = null;
                if (!isDir && File.Exists(resolvedEntry))
                {
                    try { size = new FileInfo(resolvedEntry).Length; } catch { }
                }

                items.Add(new
                {
                    path = guard.ToDisplayRelative(entry),
                    name,
                    kind = isDir ? "dir" : "file",
                    size
                });

                if (recursive && isDir && new DirectoryInfo(entry).LinkTarget is null)
                {
                    Walk(entry);
                }
            }
        }

        Walk(fullDir);
        return Ok(callId, new
        {
            path = guard.ToDisplayRelative(fullDir),
            entries = items,
            truncated
        });
    }

    private static async Task<ToolWireResponseDto> SearchTextAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var query = GetString(args, "query") ?? GetString(args, "pattern");
        if (string.IsNullOrEmpty(query))
            return Fail(callId, "invalid_params", "Missing required parameter 'query'.");

        var rawPath = GetString(args, "path") ?? ".";
        var isRegex = GetBool(args, "regex") ?? false;
        var maxResults = Math.Clamp(GetInt(args, "max_results") ?? 100, 1, 500);

        var rootDir = guard.ResolveReadPath(rawPath);
        if (!Directory.Exists(rootDir))
            return Fail(callId, "directory_not_found", $"Directory not found: '{rawPath}'.");

        Regex? rx = null;
        if (isRegex)
        {
            try { rx = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1)); }
            catch (RegexParseException ex) { return Fail(callId, "invalid_regex", ex.Message); }
        }

        var matches = new List<object>();
        var truncated = false;

        foreach (var file in EnumerateWorkspaceFiles(rootDir))
        {
            ct.ThrowIfCancellationRequested();
            if (matches.Count >= maxResults) { truncated = true; break; }

            var info = new FileInfo(file);
            if (info.Length > 2 * 1024 * 1024) continue;

            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false); }
            catch { continue; }
            if (bytes.Take(Math.Min(bytes.Length, 4096)).Any(b => b == 0)) continue;

            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (matches.Count >= maxResults) { truncated = true; break; }
                var line = lines[i].TrimEnd('\r');
                var hit = rx is not null
                    ? rx.IsMatch(line)
                    : line.Contains(query, StringComparison.OrdinalIgnoreCase);

                if (hit)
                {
                    matches.Add(new
                    {
                        path = guard.ToDisplayRelative(file),
                        line = i + 1,
                        text = line.Length > 300 ? line[..300] + "..." : line
                    });
                }
            }
        }

        return Ok(callId, new { query, matches, truncated });
    }

    private static ToolWireResponseDto FindFiles(long callId, PathGuard guard, JsonElement? args)
    {
        var pattern = GetString(args, "pattern") ?? GetString(args, "glob") ?? "*";
        var rawPath = GetString(args, "path") ?? ".";
        var maxResults = Math.Clamp(GetInt(args, "max_results") ?? 200, 1, 2000);

        var rootDir = guard.ResolveReadPath(rawPath);
        if (!Directory.Exists(rootDir))
            return Fail(callId, "directory_not_found", $"Directory not found: '{rawPath}'.");

        var rx = GlobToRegex(pattern);
        var files = new List<string>();
        var truncated = false;

        foreach (var file in EnumerateWorkspaceFiles(rootDir))
        {
            var rel = guard.ToDisplayRelative(file);
            var name = Path.GetFileName(file);
            if (rx.IsMatch(rel) || rx.IsMatch(name))
            {
                if (files.Count >= maxResults) { truncated = true; break; }
                files.Add(rel);
            }
        }

        return Ok(callId, new { pattern, files, truncated });
    }

    private static async Task<ToolWireResponseDto> WriteFileAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath");
        if (string.IsNullOrWhiteSpace(rawPath))
            return Fail(callId, "invalid_params", "Missing required parameter 'path' (or 'filepath').");

        if (args is null || !args.Value.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.String)
            return Fail(callId, "invalid_params", "Missing required string parameter 'content'.");

        var content = contentEl.GetString() ?? string.Empty;
        var fullPath = guard.ResolveWritePath(rawPath);

        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            Directory.CreateDirectory(parent);

        var existed = File.Exists(fullPath);
        await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(false), ct).ConfigureAwait(false);

        return Ok(callId, new
        {
            ok = true,
            path = guard.ToDisplayRelative(fullPath),
            created = !existed,
            bytes_written = Encoding.UTF8.GetByteCount(content)
        });
    }

    private static async Task<ToolWireResponseDto> EditFileAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath");
        if (string.IsNullOrWhiteSpace(rawPath))
            return Fail(callId, "invalid_params", "Missing required parameter 'path' (or 'filepath').");

        var target = GetString(args, "target");
        var replacement = GetString(args, "replacement");
        if (string.IsNullOrEmpty(target) || replacement is null)
            return Fail(callId, "invalid_params", "Missing required parameters 'target' and 'replacement'.");

        var fullPath = guard.ResolveWritePath(rawPath);
        if (!File.Exists(fullPath))
            return Fail(callId, "file_not_found", $"File not found: '{rawPath}'.");

        var original = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false);
        var count = CountOccurrences(original, target);
        if (count == 0)
            return Fail(callId, "target_not_found", $"Target substring was not found in '{rawPath}'.");
        if (count > 1)
            return Fail(callId, "ambiguous_target", $"Target substring matched {count} times in '{rawPath}'. Provide more surrounding context for a unique match.");

        var idx = original.IndexOf(target, StringComparison.Ordinal);
        var updated = original[..idx] + replacement + original[(idx + target.Length)..];
        await File.WriteAllTextAsync(fullPath, updated, new UTF8Encoding(false), ct).ConfigureAwait(false);

        return Ok(callId, new
        {
            ok = true,
            path = guard.ToDisplayRelative(fullPath),
            replacements = 1
        });
    }

    private static async Task<ToolWireResponseDto> RunCommandAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var command = GetString(args, "command");
        if (string.IsNullOrWhiteSpace(command))
            return Fail(callId, "invalid_params", "Missing required parameter 'command'.");

        var rawCwd = GetString(args, "cwd");
        var cwd = string.IsNullOrWhiteSpace(rawCwd) ? guard.WorkspaceRoot : guard.ResolveWritePath(rawCwd);
        if (!Directory.Exists(cwd))
            return Fail(callId, "directory_not_found", $"Working directory not found: '{rawCwd}'.");

        var timeoutSec = Math.Clamp(GetInt(args, "timeout_seconds") ?? 60, 1, 300);

        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", ["/c", command])
            : new ProcessStartInfo("/bin/sh", ["-c", command]);

        startInfo.WorkingDirectory = cwd;
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;
        startInfo.CreateNoWindow = true;
        // Defense-in-depth: never leak host control token into shell commands.
        startInfo.Environment.Remove("TINADEC_HOST_CONTROL_TOKEN");

        using var process = new Process { StartInfo = startInfo };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutTruncated = false;
        var stderrTruncated = false;

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stdout)
            {
                if (stdout.Length < DefaultMaxOutputChars) stdout.AppendLine(e.Data);
                else stdoutTruncated = true;
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderr)
            {
                if (stderr.Length < DefaultMaxOutputChars) stderr.AppendLine(e.Data);
                else stderrTruncated = true;
            }
        };

        var sw = Stopwatch.StartNew();
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillTree(process);
            sw.Stop();
            return Fail(callId, "timeout", $"Command timed out after {timeoutSec}s and its process tree was terminated.");
        }
        catch (OperationCanceledException)
        {
            TryKillTree(process);
            throw;
        }

        sw.Stop();
        string outStr, errStr;
        lock (stdout) outStr = stdout.ToString();
        lock (stderr) errStr = stderr.ToString();

        return Ok(callId, new
        {
            ok = process.ExitCode == 0,
            exit_code = process.ExitCode,
            stdout = outStr,
            stderr = errStr,
            stdout_truncated = stdoutTruncated,
            stderr_truncated = stderrTruncated,
            duration_ms = sw.ElapsedMilliseconds,
            cwd = guard.ToDisplayRelative(cwd)
        });
    }

    private static string[] BuildGitStatusArgs(JsonElement? args) =>
        GetBool(args, "short") == true ? ["status", "--short", "--branch"] : ["status", "--branch"];

    private static string[] BuildGitDiffArgs(PathGuard guard, JsonElement? args)
    {
        var list = new List<string> { "diff" };
        if (GetBool(args, "staged") == true) list.Add("--staged");
        var path = GetString(args, "path");
        if (!string.IsNullOrWhiteSpace(path))
        {
            var resolved = guard.ResolveReadPath(path);
            list.Add("--");
            list.Add(guard.ToDisplayRelative(resolved));
        }
        return list.ToArray();
    }

    private static string[] BuildGitLogArgs(JsonElement? args)
    {
        var limit = Math.Clamp(GetInt(args, "limit") ?? 15, 1, 100);
        return ["log", $"-n{limit}", "--oneline", "--decorate"];
    }

    private static async Task<ToolWireResponseDto> GitCommitAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var message = GetString(args, "message");
        if (string.IsNullOrWhiteSpace(message))
            return Fail(callId, "invalid_params", "Missing required parameter 'message'.");

        if (args is { } p && p.TryGetProperty("paths", out var pathsEl) && pathsEl.ValueKind == JsonValueKind.Array)
        {
            var addArgs = new List<string> { "add", "--" };
            foreach (var item in pathsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var raw = item.GetString();
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var resolved = guard.ResolveWritePath(raw);
                addArgs.Add(guard.ToDisplayRelative(resolved));
            }
            if (addArgs.Count > 2)
            {
                var addResult = await RunGitAsync(callId, guard, addArgs.ToArray(), 30, ct).ConfigureAwait(false);
                if (!addResult.IsSuccess) return addResult;
            }
        }

        return await RunGitAsync(callId, guard, ["commit", "-m", message], 30, ct).ConfigureAwait(false);
    }

    private static async Task<ToolWireResponseDto> RunGitAsync(long callId, PathGuard guard, string[] gitArgs, int timeoutSec, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = guard.WorkspaceRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        foreach (var a in gitArgs) startInfo.ArgumentList.Add(a);
        startInfo.Environment.Remove("TINADEC_HOST_CONTROL_TOKEN");

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        var outTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var errTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillTree(process);
            return Fail(callId, "timeout", $"git command timed out after {timeoutSec}s.");
        }

        var stdout = await outTask.ConfigureAwait(false);
        var stderr = await errTask.ConfigureAwait(false);
        if (stdout.Length > DefaultMaxOutputChars) stdout = stdout[..DefaultMaxOutputChars] + "\n...[truncated]";
        if (stderr.Length > DefaultMaxOutputChars) stderr = stderr[..DefaultMaxOutputChars] + "\n...[truncated]";

        return Ok(callId, new
        {
            ok = process.ExitCode == 0,
            exit_code = process.ExitCode,
            stdout,
            stderr
        });
    }

    private static IEnumerable<string> EnumerateWorkspaceFiles(string rootDir)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(current); }
            catch (UnauthorizedAccessException) { continue; }
            catch (DirectoryNotFoundException) { continue; }

            foreach (var entry in entries)
            {
                if (Directory.Exists(entry))
                {
                    var info = new DirectoryInfo(entry);
                    if (IgnoredDirs.Contains(info.Name)) continue;
                    if (info.LinkTarget is not null) continue; // Do not follow directory symlinks during traversal.
                    stack.Push(entry);
                }
                else
                {
                    var info = new FileInfo(entry);
                    if (info.LinkTarget is not null) continue; // Skip symlinked files during search.
                    yield return entry;
                }
            }
        }
    }

    private static Regex GlobToRegex(string glob)
    {
        var normalized = glob.Replace('\\', '/');
        var sb = new StringBuilder("^");
        for (var i = 0; i < normalized.Length; i++)
        {
            var c = normalized[i];
            if (c == '*')
            {
                if (i + 1 < normalized.Length && normalized[i + 1] == '*')
                {
                    sb.Append(".*");
                    i++;
                }
                else
                {
                    sb.Append("[^/]*");
                }
            }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    private static int CountOccurrences(string text, string target)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(target, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += target.Length;
        }
        return count;
    }

    private static ToolWireResponseDto StatPath(long callId, PathGuard guard, JsonElement? args)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath") ?? ".";
        var fullPath = guard.ResolveReadPath(rawPath);
        if (Directory.Exists(fullPath))
        {
            var di = new DirectoryInfo(fullPath);
            return Ok(callId, new { path = guard.ToDisplayRelative(fullPath), kind = "dir", exists = true, modified_at = di.LastWriteTimeUtc });
        }
        if (File.Exists(fullPath))
        {
            var fi = new FileInfo(fullPath);
            return Ok(callId, new { path = guard.ToDisplayRelative(fullPath), kind = "file", exists = true, bytes = fi.Length, modified_at = fi.LastWriteTimeUtc });
        }
        return Ok(callId, new { path = rawPath, exists = false });
    }

    private static async Task<ToolWireResponseDto> ReplaceLinesAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath");
        var startLine = GetInt(args, "start_line");
        var endLine = GetInt(args, "end_line");
        var replacement = GetString(args, "content") ?? GetString(args, "replacement") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || startLine is null or < 1 || endLine is null || endLine < startLine)
            return Fail(callId, "invalid_params", "replace_lines requires 'path', 'start_line' >= 1, and 'end_line' >= start_line.");
        var fullPath = guard.ResolveWritePath(rawPath);
        if (!File.Exists(fullPath))
            return Fail(callId, "file_not_found", $"File not found: '{rawPath}'.");
        var lines = (await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false)).Split('\n').ToList();
        if (startLine.Value > lines.Count)
            return Fail(callId, "invalid_params", $"start_line {startLine} exceeds file length ({lines.Count}).");
        var actualEnd = Math.Min(endLine.Value, lines.Count);
        var newLines = replacement.Split('\n');
        lines.RemoveRange(startLine.Value - 1, actualEnd - startLine.Value + 1);
        lines.InsertRange(startLine.Value - 1, newLines);
        await File.WriteAllTextAsync(fullPath, string.Join('\n', lines), new UTF8Encoding(false), ct).ConfigureAwait(false);
        return Ok(callId, new { path = guard.ToDisplayRelative(fullPath), start_line = startLine.Value, end_line = actualEnd, lines_replaced = actualEnd - startLine.Value + 1, lines_inserted = newLines.Length });
    }

    private static async Task<ToolWireResponseDto> InsertLineAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath");
        var line = GetInt(args, "line") ?? GetInt(args, "line_number");
        var content = GetString(args, "content") ?? GetString(args, "text") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || line is null or < 1)
            return Fail(callId, "invalid_params", "insert_line requires 'path' and 'line' >= 1.");
        var fullPath = guard.ResolveWritePath(rawPath);
        if (!File.Exists(fullPath))
            return Fail(callId, "file_not_found", $"File not found: '{rawPath}'.");
        var lines = (await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false)).Split('\n').ToList();
        var insertAt = Math.Clamp(line.Value - 1, 0, lines.Count);
        var newLines = content.Split('\n');
        lines.InsertRange(insertAt, newLines);
        await File.WriteAllTextAsync(fullPath, string.Join('\n', lines), new UTF8Encoding(false), ct).ConfigureAwait(false);
        return Ok(callId, new { path = guard.ToDisplayRelative(fullPath), line = insertAt + 1, lines_inserted = newLines.Length });
    }

    private static async Task<ToolWireResponseDto> DeleteLineAsync(long callId, PathGuard guard, JsonElement? args, CancellationToken ct)
    {
        var rawPath = GetString(args, "path") ?? GetString(args, "filepath");
        var startLine = GetInt(args, "line") ?? GetInt(args, "start_line");
        var endLine = GetInt(args, "end_line") ?? startLine;
        if (string.IsNullOrWhiteSpace(rawPath) || startLine is null or < 1 || endLine is null || endLine < startLine)
            return Fail(callId, "invalid_params", "delete_line requires 'path' and 'line' (or 'start_line'/'end_line') >= 1.");
        var fullPath = guard.ResolveWritePath(rawPath);
        if (!File.Exists(fullPath))
            return Fail(callId, "file_not_found", $"File not found: '{rawPath}'.");
        var lines = (await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false)).Split('\n').ToList();
        if (startLine.Value > lines.Count)
            return Fail(callId, "invalid_params", $"line {startLine} exceeds file length ({lines.Count}).");
        var actualEnd = Math.Min(endLine.Value, lines.Count);
        lines.RemoveRange(startLine.Value - 1, actualEnd - startLine.Value + 1);
        await File.WriteAllTextAsync(fullPath, string.Join('\n', lines), new UTF8Encoding(false), ct).ConfigureAwait(false);
        return Ok(callId, new { path = guard.ToDisplayRelative(fullPath), start_line = startLine.Value, end_line = actualEnd, lines_deleted = actualEnd - startLine.Value + 1 });
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static string? GetString(JsonElement? args, string key)
    {
        if (args is null || args.Value.ValueKind != JsonValueKind.Object) return null;
        return args.Value.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
    }

    private static int? GetInt(JsonElement? args, string key)
    {
        if (args is null || args.Value.ValueKind != JsonValueKind.Object) return null;
        if (!args.Value.TryGetProperty(key, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val)) return val;
        return null;
    }

    private static bool? GetBool(JsonElement? args, string key)
    {
        if (args is null || args.Value.ValueKind != JsonValueKind.Object) return null;
        if (!args.Value.TryGetProperty(key, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    public static ToolWireResponseDto Ok(long callId, object payload) => new()
    {
        CallId = callId,
        IsSuccess = true,
        Result = JsonSerializer.SerializeToElement(payload)
    };

    public static ToolWireResponseDto Fail(long callId, string code, string message) => new()
    {
        CallId = callId,
        IsSuccess = false,
        Error = $"{code}: {message}"
    };
}
