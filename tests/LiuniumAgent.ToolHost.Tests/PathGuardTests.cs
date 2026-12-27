using LiuniumAgent.ToolHost;
using Xunit;

namespace LiuniumAgent.ToolHost.Tests;

public sealed class PathGuardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"liunium-agent-pg-{Guid.NewGuid():N}");
    private readonly string _outside = Path.Combine(Path.GetTempPath(), $"liunium-agent-out-{Guid.NewGuid():N}");

    public PathGuardTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "top-secret");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        try { Directory.Delete(_outside, true); } catch { }
    }

    [Fact]
    public void AllowsValidRelativePathInsideWorkspace()
    {
        var guard = new PathGuard(_root);
        var resolved = guard.ResolveWritePath("src/app/hello.txt");
        Assert.StartsWith(guard.WorkspaceRoot, resolved, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsParentDirectoryTraversal()
    {
        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("../outside.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
    }

    [Fact]
    public void RejectsAbsolutePathOutsideWorkspace()
    {
        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveReadPath(Path.Combine(_outside, "secret.txt")));
        Assert.Equal("path_out_of_bounds", ex.Code);
    }

    [Fact]
    public void RejectsSymlinkEscapeOutsideWorkspace()
    {
        if (OperatingSystem.IsWindows()) return; // Symlink creation may require elevation on Windows.

        var linkPath = Path.Combine(_root, "escape-link.txt");
        File.CreateSymbolicLink(linkPath, Path.Combine(_outside, "secret.txt"));

        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveReadPath("escape-link.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
    }

    [Fact]
    public void RejectsNulCharacterInPath()
    {
        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveReadPath("foo\0bar.txt"));
        Assert.Equal("invalid_path", ex.Code);
    }

    [Fact]
    public void AllowsConfiguredAdditionalReadRootOnlyForReads()
    {
        var guard = new PathGuard(_root, [_outside]);
        var secret = Path.Combine(_outside, "secret.txt");
        var readPath = guard.ResolveReadPath(secret);
        Assert.True(File.Exists(readPath));
        Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath(secret));
    }

    [Fact]
    public void RejectsDanglingFileSymlinkEscape()
    {
        if (OperatingSystem.IsWindows()) return;

        var outsideTarget = Path.Combine(_outside, "pwned.txt");
        var linkPath = Path.Combine(_root, "dangling.txt");
        File.CreateSymbolicLink(linkPath, outsideTarget);

        var guard = new PathGuard(_root);
        var writeEx = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("dangling.txt"));
        Assert.Equal("path_out_of_bounds", writeEx.Code);

        var readEx = Assert.Throws<ToolBoundaryException>(() => guard.ResolveReadPath("dangling.txt"));
        Assert.Equal("path_out_of_bounds", readEx.Code);
        Assert.False(File.Exists(outsideTarget));
    }

    [Fact]
    public void RejectsRelativeDanglingSymlinkEscape()
    {
        if (OperatingSystem.IsWindows()) return;

        var sub = Path.Combine(_root, "sub");
        Directory.CreateDirectory(sub);
        var outsideTarget = Path.Combine(_outside, "rel-pwned.txt");
        var relativeTarget = Path.GetRelativePath(sub, outsideTarget);
        File.CreateSymbolicLink(Path.Combine(sub, "rel-dangling.txt"), relativeTarget);

        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("sub/rel-dangling.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
        Assert.False(File.Exists(outsideTarget));
    }

    [Fact]
    public void RejectsChainedDanglingSymlinkEscape()
    {
        if (OperatingSystem.IsWindows()) return;

        var outsideTarget = Path.Combine(_outside, "chain-pwned.txt");
        var link2 = Path.Combine(_root, "link2.txt");
        var link1 = Path.Combine(_root, "link1.txt");
        File.CreateSymbolicLink(link2, outsideTarget);
        File.CreateSymbolicLink(link1, link2);

        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("link1.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
    }

    [Fact]
    public void RejectsDanglingDirectorySymlinkEscape()
    {
        if (OperatingSystem.IsWindows()) return;

        var outsideDir = Path.Combine(_outside, "missing-dir");
        File.CreateSymbolicLink(Path.Combine(_root, "dirlink"), outsideDir);

        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("dirlink/sub/pwn.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
        Assert.False(Directory.Exists(outsideDir));
    }

    [Fact]
    public void RejectsSymlinkParentTraversalEscape()
    {
        if (OperatingSystem.IsWindows()) return;

        var outsideSub = Path.Combine(_outside, "nested");
        Directory.CreateDirectory(outsideSub);
        File.CreateSymbolicLink(Path.Combine(_root, "to-outside"), outsideSub);

        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveReadPath("to-outside/../secret.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
    }

    [Fact]
    public void RejectsSymlinkLoop()
    {
        if (OperatingSystem.IsWindows()) return;

        var loop1 = Path.Combine(_root, "loop1");
        var loop2 = Path.Combine(_root, "loop2");
        File.CreateSymbolicLink(loop1, loop2);
        File.CreateSymbolicLink(loop2, loop1);

        var guard = new PathGuard(_root);
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("loop1"));
        Assert.Equal("symlink_loop", ex.Code);
    }

    [Fact]
    public void AllowsDanglingSymlinkTargetingInsideWorkspace()
    {
        if (OperatingSystem.IsWindows()) return;

        var insideTarget = Path.Combine(_root, "nested", "ok.txt");
        File.CreateSymbolicLink(Path.Combine(_root, "inside-link.txt"), insideTarget);

        var guard = new PathGuard(_root);
        var resolved = guard.ResolveWritePath("inside-link.txt");
        Assert.Equal(PathGuard.CanonicalizePath(insideTarget), resolved);
    }

    [Fact]
    public void AllowsForwardSlashWorkspaceRoot_AndNormalizesCanonicalSpelling()
    {
        // On Windows a workspace root supplied with alternate separators (as config/env values and
        // the kernel's execution_context frequently are) used to keep '/' in the canonical root while
        // resolved children used '\', so every in-workspace path failed the prefix check.
        var forwardSlashRoot = _root.Replace('\\', '/');
        var guard = new PathGuard(forwardSlashRoot);

        var resolved = guard.ResolveWritePath("src/app/hello.txt");
        Assert.StartsWith(guard.WorkspaceRoot, resolved, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("src/app/hello.txt", guard.ToDisplayRelative(resolved));

        if (OperatingSystem.IsWindows())
        {
            Assert.DoesNotContain('/', guard.WorkspaceRoot);
            Assert.DoesNotContain('/', resolved);
        }

        // The boundary still holds for the re-spelled root.
        var ex = Assert.Throws<ToolBoundaryException>(() => guard.ResolveWritePath("../outside.txt"));
        Assert.Equal("path_out_of_bounds", ex.Code);
    }

    [Fact]
    public void ForwardSlashAbsolutePathInsideWorkspace_IsAccepted()
    {
        var guard = new PathGuard(_root);
        var absolute = Path.Combine(_root, "nested", "file.txt").Replace('\\', '/');
        var resolved = guard.ResolveWritePath(absolute);
        Assert.Equal("nested/file.txt", guard.ToDisplayRelative(resolved));
    }
}
