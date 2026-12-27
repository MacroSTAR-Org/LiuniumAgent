namespace LiuniumAgent.ToolHost;

/// <summary>
/// Strict workspace boundary guard preventing path traversal (../), symlink escapes,
/// cross-drive escapes on Windows, and macOS /var -> /private/var canonicalization drift.
/// </summary>
public sealed class PathGuard
{
    private readonly string _workspaceRoot;
    private readonly IReadOnlyList<string> _additionalReadRoots;
    private readonly StringComparison _comparison;

    public PathGuard(string workspaceRoot, IEnumerable<string>? additionalReadRoots = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
            throw new ArgumentException("Workspace root must not be empty.", nameof(workspaceRoot));

        _comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        _workspaceRoot = CanonicalizePath(workspaceRoot);
        _additionalReadRoots = (additionalReadRoots ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(CanonicalizePath)
            .Distinct(StringComparer.FromComparison(_comparison))
            .ToArray();
    }

    public string WorkspaceRoot => _workspaceRoot;
    public IReadOnlyList<string> AdditionalReadRoots => _additionalReadRoots;

    /// <summary>
    /// Resolves a relative or absolute path and verifies it stays strictly within the workspace root.
    /// Throws <see cref="ToolBoundaryException"/> if the path escapes (including via symlinks).
    /// </summary>
    public string ResolveWritePath(string rawPath)
    {
        var candidate = CombineAndCanonicalize(rawPath);
        if (!IsWithinRoot(candidate, _workspaceRoot))
        {
            throw new ToolBoundaryException("path_out_of_bounds",
                $"Path '{rawPath}' resolves outside the authorized workspace root '{_workspaceRoot}'.");
        }
        return candidate;
    }

    /// <summary>
    /// Resolves a relative or absolute path and verifies it stays within the workspace root
    /// or one of the host-configured additional read-only roots.
    /// </summary>
    public string ResolveReadPath(string rawPath)
    {
        var candidate = CombineAndCanonicalize(rawPath);
        if (IsWithinRoot(candidate, _workspaceRoot))
            return candidate;

        foreach (var readRoot in _additionalReadRoots)
        {
            if (IsWithinRoot(candidate, readRoot))
                return candidate;
        }

        throw new ToolBoundaryException("path_out_of_bounds",
            $"Path '{rawPath}' resolves outside the authorized workspace root '{_workspaceRoot}'.");
    }

    /// <summary>
    /// Converts a canonical absolute path back into a forward-slash relative path for display.
    /// </summary>
    public string ToDisplayRelative(string canonicalPath)
    {
        if (IsWithinRoot(canonicalPath, _workspaceRoot))
        {
            var rel = Path.GetRelativePath(_workspaceRoot, canonicalPath);
            return rel == "." ? "." : rel.Replace('\\', '/');
        }
        return canonicalPath.Replace('\\', '/');
    }

    private const int MaxSymlinkHops = 40;

    /// <summary>
    /// Normalizes a path across platforms, resolving existing and dangling symlinks segment by segment
    /// (including macOS /var -> /private/var and symlink/.. traversal) and throwing on symlink loops.
    /// </summary>
    public static string CanonicalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ToolBoundaryException("invalid_path", "Path must not be empty.");

        if (path.IndexOf('\0') >= 0)
            throw new ToolBoundaryException("invalid_path", "Path contains invalid NUL character.");

        var normalized = path.Trim();
        var baseDir = Path.IsPathRooted(normalized)
            ? (Path.GetPathRoot(normalized) ?? Path.DirectorySeparatorChar.ToString())
            : ResolvePathSegments(
                Path.GetPathRoot(Environment.CurrentDirectory) ?? Path.DirectorySeparatorChar.ToString(),
                Environment.CurrentDirectory,
                normalizedForError: path);

        return ResolvePathSegments(baseDir, normalized, normalizedForError: path);
    }

    private string CombineAndCanonicalize(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ToolBoundaryException("invalid_path", "Path must not be empty.");

        if (rawPath.IndexOf('\0') >= 0)
            throw new ToolBoundaryException("invalid_path", "Path contains invalid NUL character.");

        var normalized = rawPath.Trim();
        var baseDir = Path.IsPathRooted(normalized)
            ? (Path.GetPathRoot(normalized) ?? Path.DirectorySeparatorChar.ToString())
            : _workspaceRoot;

        return ResolvePathSegments(baseDir, normalized, normalizedForError: rawPath);
    }

    private bool IsWithinRoot(string candidate, string root)
    {
        if (string.Equals(candidate, root, _comparison))
            return true;

        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return candidate.StartsWith(prefix, _comparison);
    }

    /// <summary>
    /// Resolves path segments strictly left-to-right like POSIX realpath, inspecting LinkTarget on every
    /// segment without calling File.Exists/Directory.Exists (which return false for dangling symlinks).
    /// </summary>
    private static string ResolvePathSegments(string baseDir, string rawPath, string normalizedForError)
    {
        var current = TrimTrailingSeparators(Path.GetFullPath(baseDir));
        var pending = new LinkedList<string>();

        var relativePart = rawPath;
        if (Path.IsPathRooted(rawPath))
        {
            var root = Path.GetPathRoot(rawPath) ?? string.Empty;
            // Root spells such as "C:/" keep the alternate separator verbatim, while every segment
            // later gets combined with the native separator. Normalize the root so the canonical
            // result (and every StartsWith root comparison) uses one separator spelling.
            current = NormalizeSeparators(TrimTrailingSeparators(root));
            relativePart = rawPath[root.Length..];
        }

        EnqueueSegments(pending, relativePart, prepend: false);

        var hops = 0;
        while (pending.Count > 0)
        {
            var segment = pending.First!.Value;
            pending.RemoveFirst();

            if (string.IsNullOrEmpty(segment) || segment == ".")
                continue;

            if (segment == "..")
            {
                var parent = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(parent))
                    current = TrimTrailingSeparators(parent);
                continue;
            }

            var next = Path.Combine(current, segment);
            var linkTarget = TryGetLinkTarget(next);
            if (linkTarget is not null)
            {
                hops++;
                if (hops > MaxSymlinkHops)
                {
                    throw new ToolBoundaryException("symlink_loop",
                        $"Path '{normalizedForError}' exceeded maximum symlink depth ({MaxSymlinkHops}).");
                }

                if (Path.IsPathRooted(linkTarget))
                {
                    var targetRoot = Path.GetPathRoot(linkTarget) ?? Path.DirectorySeparatorChar.ToString();
                    current = TrimTrailingSeparators(targetRoot);
                    EnqueueSegments(pending, linkTarget[targetRoot.Length..], prepend: true);
                }
                else
                {
                    // Relative symlink resolves relative to current (the canonicalized parent directory).
                    EnqueueSegments(pending, linkTarget, prepend: true);
                }
                continue;
            }

            current = next;
        }

        return TrimTrailingSeparators(current);
    }

    private static void EnqueueSegments(LinkedList<string> queue, string pathPart, bool prepend)
    {
        var parts = pathPart.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        if (prepend)
        {
            for (var i = parts.Length - 1; i >= 0; i--)
                queue.AddFirst(parts[i]);
        }
        else
        {
            for (var i = 0; i < parts.Length; i++)
                queue.AddLast(parts[i]);
        }
    }

    private static string? TryGetLinkTarget(string path)
    {
        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.LinkTarget is not null)
                return fileInfo.LinkTarget;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }

        try
        {
            var dirInfo = new DirectoryInfo(path);
            if (dirInfo.LinkTarget is not null)
                return dirInfo.LinkTarget;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }

        return null;
    }

    private static string TrimTrailingSeparators(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is not null && string.Equals(path, root, StringComparison.Ordinal))
            return path;

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>
    /// Rewrites alternate directory separators ('/' on Windows) to the native separator so that
    /// canonical paths always use a single spelling. Path.Combine preserves whatever separator the
    /// root already carries, which otherwise made forward-slash workspace roots reject every child path.
    /// </summary>
    private static string NormalizeSeparators(string path)
    {
        if (Path.DirectorySeparatorChar == Path.AltDirectorySeparatorChar)
            return path;

        return path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }
}

public sealed class ToolBoundaryException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
