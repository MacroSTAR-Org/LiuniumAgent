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

    /// <summary>
    /// Normalizes a path across platforms, resolving existing symlinks (including macOS /var -> /private/var)
    /// and walking up to the deepest existing ancestor when the target does not yet exist.
    /// </summary>
    public static string CanonicalizePath(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        var resolved = ResolveSymlinksBestEffort(full);
        return TrimTrailingSeparators(Path.GetFullPath(resolved));
    }

    private string CombineAndCanonicalize(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ToolBoundaryException("invalid_path", "Path must not be empty.");

        if (rawPath.IndexOf('\0') >= 0)
            throw new ToolBoundaryException("invalid_path", "Path contains invalid NUL character.");

        var normalized = rawPath.Trim();
        var combined = Path.IsPathRooted(normalized)
            ? normalized
            : Path.Combine(_workspaceRoot, normalized);

        // Quick full-path check first before symlink walk to catch obvious traversals early.
        var full = Path.GetFullPath(combined);
        return TrimTrailingSeparators(Path.GetFullPath(ResolveSymlinksBestEffort(full)));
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

    private static string ResolveSymlinksBestEffort(string fullPath)
    {
        // Walk up to the deepest existing ancestor, resolving symlink chains at each step.
        var current = fullPath;
        var remainder = new Stack<string>();

        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                var resolvedBase = ResolveFinalTarget(current);
                while (remainder.Count > 0)
                {
                    resolvedBase = Path.Combine(resolvedBase, remainder.Pop());
                }
                return resolvedBase;
            }

            var name = Path.GetFileName(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                break;

            remainder.Push(name);
            current = parent;
        }

        return fullPath;
    }

    private static string ResolveFinalTarget(string existingPath)
    {
        // Iteratively resolve links across every path segment (handles macOS /var -> /private/var
        // and nested symlinks anywhere in the ancestor chain).
        var root = Path.GetPathRoot(existingPath) ?? string.Empty;
        var relative = existingPath[root.Length..];
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = root;
        foreach (var part in parts)
        {
            var next = Path.Combine(current, part);
            var target = ResolveSingleLinkChain(next, maxDepth: 16);
            current = target;
        }
        return current;
    }

    private static string ResolveSingleLinkChain(string path, int maxDepth)
    {
        var current = path;
        for (var i = 0; i < maxDepth; i++)
        {
            FileSystemInfo? info = null;
            if (File.Exists(current))
                info = new FileInfo(current);
            else if (Directory.Exists(current))
                info = new DirectoryInfo(current);
            else
                break;

            if (info.LinkTarget is null)
                break;

            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is null)
                break;

            var next = Path.GetFullPath(target.FullName);
            if (string.Equals(next, current, StringComparison.Ordinal))
                break;
            current = next;
        }
        return current;
    }

    private static string TrimTrailingSeparators(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is not null && string.Equals(path, root, StringComparison.Ordinal))
            return path;

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}

public sealed class ToolBoundaryException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
