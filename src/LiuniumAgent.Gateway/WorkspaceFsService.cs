using System.Text;
using System.Text.Json.Serialization;
using LiuniumAgent.ToolHost;

namespace LiuniumAgent.Gateway;

public sealed record FileTreeNodeDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("size")] long? Size,
    [property: JsonPropertyName("has_children")] bool HasChildren,
    [property: JsonPropertyName("vcs_status")] string? VcsStatus,
    [property: JsonPropertyName("children")] IReadOnlyList<FileTreeNodeDto>? Children);

public sealed record FileTreeResponseDto(
    [property: JsonPropertyName("root")] string Root,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("entries")] IReadOnlyList<FileTreeNodeDto> Entries,
    [property: JsonPropertyName("truncated")] bool Truncated);

public sealed record FileSearchMatchDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("vcs_status")] string? VcsStatus);

public sealed record FileSearchResponseDto(
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("matches")] IReadOnlyList<FileSearchMatchDto> Matches,
    [property: JsonPropertyName("total_indexed")] int TotalIndexed);

public sealed record FileReadResponseDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("total_lines")] int TotalLines,
    [property: JsonPropertyName("start_line")] int StartLine,
    [property: JsonPropertyName("end_line")] int EndLine,
    [property: JsonPropertyName("bytes")] int Bytes,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("content")] string Content);

/// <summary>
/// Strictly read-only workspace filesystem tree, fuzzy path index, and safe file reader.
/// Every access is enforced by the hardened <see cref="PathGuard"/> (rejects traversal &amp; dangling symlinks).
/// </summary>
public sealed class WorkspaceFsService
{
    private const int DefaultMaxReadBytes = 64 * 1024;
    private const int HardMaxReadBytes = 512 * 1024;
    private const int MaxIndexEntries = 8000;

    private static readonly HashSet<string> DefaultIgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", ".vs", ".idea", "__pycache__", ".venv", "venv"
    };

    private readonly PathGuard _guard;
    private readonly object _indexLock = new();
    private DateTimeOffset _indexBuiltAt = DateTimeOffset.MinValue;
    private List<(string Path, string Name, string Kind)> _cachedIndex = [];

    public WorkspaceFsService(string workspaceRoot)
    {
        _guard = new PathGuard(workspaceRoot);
    }

    public PathGuard Guard => _guard;

    public FileTreeResponseDto GetTree(
        string? rawPath,
        int depth,
        bool includeHidden,
        IReadOnlyDictionary<string, string>? vcsMap = null,
        int maxEntries = 500)
    {
        var reqPath = string.IsNullOrWhiteSpace(rawPath) ? "." : rawPath.Trim();
        var fullDir = _guard.ResolveReadPath(reqPath);
        if (!Directory.Exists(fullDir))
            throw new DirectoryNotFoundException($"Directory not found: '{reqPath}'.");

        depth = Math.Clamp(depth, 1, 6);
        maxEntries = Math.Clamp(maxEntries, 1, 2000);
        var gitIgnore = LoadGitIgnorePatterns(_guard.WorkspaceRoot);
        var count = 0;
        var truncated = false;

        IReadOnlyList<FileTreeNodeDto> Walk(string dir, int remainingDepth)
        {
            var result = new List<FileTreeNodeDto>();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (UnauthorizedAccessException) { return result; }
            catch (DirectoryNotFoundException) { return result; }

            var items = new List<(string Raw, string Resolved, string Name, string Rel, bool IsDir)>();
            foreach (var entry in entries)
            {
                string resolved;
                try
                {
                    resolved = _guard.ResolveReadPath(entry);
                }
                catch (ToolBoundaryException)
                {
                    // Skip escaping / dangling symlinks safely.
                    continue;
                }

                var name = Path.GetFileName(entry);
                if (!includeHidden && name.StartsWith('.') && name is not (".gitignore" or ".editorconfig" or ".env.example"))
                    continue;

                var isDir = Directory.Exists(resolved);
                if (isDir && DefaultIgnoredDirs.Contains(name))
                    continue;

                var rel = _guard.ToDisplayRelative(entry);
                if (IsIgnored(rel, name, isDir, gitIgnore))
                    continue;

                items.Add((entry, resolved, name, rel, isDir));
            }

            foreach (var item in items
                .OrderByDescending(i => i.IsDir)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (count >= maxEntries)
                {
                    truncated = true;
                    break;
                }
                count++;

                string? vcsStatus = null;
                if (vcsMap is not null)
                {
                    if (vcsMap.TryGetValue(item.Rel, out var exact))
                        vcsStatus = exact;
                    else if (item.IsDir)
                    {
                        var prefix = item.Rel + "/";
                        if (vcsMap.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)))
                            vcsStatus = "M";
                    }
                }

                if (item.IsDir)
                {
                    var isSymlink = new DirectoryInfo(item.Raw).LinkTarget is not null;
                    IReadOnlyList<FileTreeNodeDto>? children = null;
                    var hasChildren = false;
                    if (!isSymlink)
                    {
                        if (remainingDepth > 1)
                        {
                            children = Walk(item.Resolved, remainingDepth - 1);
                            hasChildren = children.Count > 0;
                        }
                        else
                        {
                            try { hasChildren = Directory.EnumerateFileSystemEntries(item.Resolved).Any(); }
                            catch { hasChildren = false; }
                        }
                    }

                    result.Add(new FileTreeNodeDto(item.Name, item.Rel, "dir", null, hasChildren, vcsStatus, children));
                }
                else
                {
                    long? size = null;
                    if (File.Exists(item.Resolved))
                    {
                        try { size = new FileInfo(item.Resolved).Length; } catch { }
                    }
                    result.Add(new FileTreeNodeDto(item.Name, item.Rel, "file", size, false, vcsStatus, null));
                }
            }

            return result;
        }

        var rootRel = _guard.ToDisplayRelative(fullDir);
        var nodes = Walk(fullDir, depth);
        return new FileTreeResponseDto(_guard.WorkspaceRoot, rootRel, nodes, truncated);
    }

    public FileSearchResponseDto Search(
        string? query,
        int limit = 50,
        IReadOnlyDictionary<string, string>? vcsMap = null)
    {
        var index = GetOrBuildIndex();
        limit = Math.Clamp(limit, 1, 200);
        var q = (query ?? string.Empty).Trim().Replace('\\', '/');

        var matches = new List<FileSearchMatchDto>();
        foreach (var entry in index)
        {
            var score = q.Length == 0 ? 1 : ComputeFuzzyScore(q, entry.Path, entry.Name);
            if (score <= 0) continue;

            var status = vcsMap is not null && vcsMap.TryGetValue(entry.Path, out var st) ? st : null;
            matches.Add(new FileSearchMatchDto(entry.Path, entry.Name, entry.Kind, score, status));
        }

        var ordered = matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Path.Length)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();

        return new FileSearchResponseDto(q, ordered, index.Count);
    }

    public async Task<FileReadResponseDto> ReadFileAsync(
        string rawPath,
        int? startLine,
        int? endLine,
        int? maxBytes,
        CancellationToken ct)
    {
        var fullPath = _guard.ResolveReadPath(rawPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"File not found: '{rawPath}'.");

        var cap = Math.Clamp(maxBytes ?? DefaultMaxReadBytes, 256, HardMaxReadBytes);
        var bytes = await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false);
        var sampleLen = Math.Min(bytes.Length, 8192);
        for (var i = 0; i < sampleLen; i++)
        {
            if (bytes[i] == 0)
                throw new InvalidDataException($"File '{rawPath}' appears to be binary.");
        }

        var text = Encoding.UTF8.GetString(bytes);
        var lines = text.Split('\n');
        var totalLines = lines.Length;
        var truncated = false;
        int actualStart = 1;
        int actualEnd = totalLines;
        string content;

        if (startLine.HasValue || endLine.HasValue)
        {
            actualStart = Math.Max(1, startLine ?? 1);
            actualEnd = Math.Min(totalLines, endLine ?? totalLines);
            content = actualStart > actualEnd
                ? string.Empty
                : string.Join('\n', lines.Skip(actualStart - 1).Take(Math.Max(0, actualEnd - actualStart + 1)));
        }
        else
        {
            content = text;
        }

        if (Encoding.UTF8.GetByteCount(content) > cap)
        {
            var sliced = Encoding.UTF8.GetBytes(content);
            var safeLen = cap;
            // Back off over continuation bytes and then drop a trailing multi-byte lead byte whose
            // continuations were cut away, so the truncated content never ends in U+FFFD.
            while (safeLen > 0 && (sliced[safeLen - 1] & 0xC0) == 0x80) safeLen--;
            if (safeLen > 0 && sliced[safeLen - 1] >= 0xC0) safeLen--;
            content = Encoding.UTF8.GetString(sliced, 0, safeLen);
            truncated = true;
        }

        var rel = _guard.ToDisplayRelative(fullPath);
        return new FileReadResponseDto(
            Path: rel,
            Language: DetectLanguage(rel),
            TotalLines: totalLines,
            StartLine: actualStart,
            EndLine: actualEnd,
            Bytes: bytes.Length,
            Truncated: truncated,
            Content: content);
    }

    private List<(string Path, string Name, string Kind)> GetOrBuildIndex()
    {
        lock (_indexLock)
        {
            if (DateTimeOffset.UtcNow - _indexBuiltAt < TimeSpan.FromSeconds(5) && _cachedIndex.Count > 0)
                return _cachedIndex;

            var list = new List<(string Path, string Name, string Kind)>();
            var gitIgnore = LoadGitIgnorePatterns(_guard.WorkspaceRoot);
            var stack = new Stack<string>();
            stack.Push(_guard.WorkspaceRoot);

            while (stack.Count > 0 && list.Count < MaxIndexEntries)
            {
                var dir = stack.Pop();
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(dir); }
                catch { continue; }

                foreach (var entry in entries)
                {
                    if (list.Count >= MaxIndexEntries) break;

                    string resolved;
                    try { resolved = _guard.ResolveReadPath(entry); }
                    catch (ToolBoundaryException) { continue; }

                    var name = Path.GetFileName(entry);
                    var isDir = Directory.Exists(resolved);
                    if (isDir && DefaultIgnoredDirs.Contains(name)) continue;

                    var rel = _guard.ToDisplayRelative(entry);
                    if (IsIgnored(rel, name, isDir, gitIgnore)) continue;

                    list.Add((rel, name, isDir ? "dir" : "file"));
                    if (isDir && new DirectoryInfo(entry).LinkTarget is null)
                        stack.Push(resolved);
                }
            }

            _cachedIndex = list;
            _indexBuiltAt = DateTimeOffset.UtcNow;
            return list;
        }
    }

    private static int ComputeFuzzyScore(string query, string path, string name)
    {
        var q = query.ToLowerInvariant();
        var p = path.ToLowerInvariant();
        var n = name.ToLowerInvariant();

        if (n == q) return 1000;
        if (p == q) return 980;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 850 - n.Length;
        if (n.Contains(q, StringComparison.Ordinal)) return 700 - n.IndexOf(q, StringComparison.Ordinal);
        if (p.Contains(q, StringComparison.Ordinal)) return 550 - p.IndexOf(q, StringComparison.Ordinal);

        // Subsequence fuzzy match with bonus for separator boundaries.
        var qi = 0;
        var score = 0;
        var lastHit = -2;
        for (var pi = 0; pi < p.Length && qi < q.Length; pi++)
        {
            if (p[pi] == q[qi])
            {
                score += 10;
                if (pi == lastHit + 1) score += 12;
                if (pi == 0 || p[pi - 1] is '/' or '_' or '-' or '.') score += 15;
                lastHit = pi;
                qi++;
            }
        }
        return qi == q.Length ? Math.Max(1, score) : 0;
    }

    private static List<string> LoadGitIgnorePatterns(string root)
    {
        var file = Path.Combine(root, ".gitignore");
        if (!File.Exists(file)) return [];
        try
        {
            return File.ReadLines(file)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith('!'))
                .ToList();
        }
        catch { return []; }
    }

    private static bool IsIgnored(string rel, string name, bool isDir, List<string> patterns)
    {
        foreach (var raw in patterns)
        {
            var pat = raw.TrimEnd('/');
            var dirOnly = raw.EndsWith('/');
            if (dirOnly && !isDir) continue;
            if (pat.StartsWith('/'))
            {
                var trimmed = pat[1..];
                if (string.Equals(rel, trimmed, StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith(trimmed + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (pat.StartsWith("*."))
            {
                if (name.EndsWith(pat[1..], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (string.Equals(name, pat, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(rel, pat, StringComparison.OrdinalIgnoreCase)
                     || rel.StartsWith(pat + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static string DetectLanguage(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" or ".csx" => "csharp",
        ".ts" or ".tsx" or ".mts" => "typescript",
        ".js" or ".jsx" or ".mjs" => "javascript",
        ".json" => "json",
        ".toml" => "toml",
        ".yaml" or ".yml" => "yaml",
        ".xml" or ".csproj" or ".slnx" or ".props" => "xml",
        ".md" => "markdown",
        ".py" => "python",
        ".rs" => "rust",
        ".go" => "go",
        ".sh" or ".bash" => "bash",
        ".sql" => "sql",
        ".css" => "css",
        ".html" => "html",
        _ => "text"
    };

    private static readonly System.Text.RegularExpressions.Regex SymbolRegex = new(
        @"^\s*(?:export\s+)?(?:public\s+|private\s+|protected\s+|internal\s+)?(?:async\s+|static\s+|sealed\s+|abstract\s+|default\s+)*(?:class|interface|struct|record|enum|function|def|fn|type|const)\s+([A-Za-z_][A-Za-z0-9_]*)",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".ts", ".tsx", ".js", ".jsx", ".mts", ".mjs", ".py", ".go", ".rs", ".java", ".vue"
    };

    public object SearchSymbols(string? query, int limit = 50)
    {
        limit = Math.Clamp(limit, 1, 200);
        var q = (query ?? string.Empty).Trim().ToLowerInvariant();
        var results = new List<(object Item, int Score)>();
        var files = Search("", 400, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)).Matches;

        foreach (var file in files)
        {
            if (file.Kind != "file") continue;
            if (!SourceExtensions.Contains(Path.GetExtension(file.Path))) continue;
            try
            {
                var full = _guard.ResolveReadPath(file.Path);
                if (!File.Exists(full) || new FileInfo(full).Length > 256 * 1024) continue;
                var lineNo = 0;
                foreach (var line in File.ReadLines(full))
                {
                    lineNo++;
                    if (lineNo > 1200) break;
                    var m = SymbolRegex.Match(line);
                    if (!m.Success) continue;
                    var symName = m.Groups[1].Value;
                    var score = string.IsNullOrEmpty(q) ? 10 : ComputeFuzzyScore(q, symName, symName);
                    if (score <= 0) continue;
                    var kind = line.Contains("class ") ? "class"
                        : line.Contains("interface ") ? "interface"
                        : line.Contains("record ") ? "record"
                        : line.Contains("struct ") ? "struct"
                        : line.Contains("enum ") ? "enum"
                        : line.Contains("type ") ? "type"
                        : line.Contains("const ") ? "const"
                        : "function";
                    results.Add((new { name = symName, kind, path = file.Path, line = lineNo }, score));
                    if (results.Count >= limit * 4) break;
                }
            }
            catch { }
            if (results.Count >= limit * 4) break;
        }

        return new
        {
            query = query ?? string.Empty,
            symbols = results
                .OrderByDescending(r => r.Score)
                .Take(limit)
                .Select(r => r.Item)
                .ToArray()
        };
    }
}
