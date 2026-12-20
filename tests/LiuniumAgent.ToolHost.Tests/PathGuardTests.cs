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
}
