using System.Text.Json;
using Liunium.Abstractions.Ports;
using Liunium.Contracts.Dtos;

namespace LiuniumAgent.ToolHost;

/// <summary>
/// Builds the canonical v2 <see cref="ToolManifestDto"/> using Liunium's own
/// <see cref="ToolManifestHasher.Compute(IReadOnlyList{ToolManifestEntryDto})"/>
/// so manifest hash verification always matches the frozen kernel.
/// </summary>
public static class ToolManifestBuilder
{
    public static ToolManifestDto Build(IEnumerable<ToolManifestEntryDto>? extraMcpTools = null)
    {
        var entries = new List<ToolManifestEntryDto>
        {
            new()
            {
                Id = "read_file",
                Description = "Read a UTF-8 text file inside the workspace with optional line range (start_line, end_line) and byte cap. Rejects binary files and paths outside workspace.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string", "description": "Relative or workspace-contained file path." },
                    "filepath": { "type": "string", "description": "Alias of path." },
                    "start_line": { "type": "integer", "description": "1-based inclusive start line." },
                    "end_line": { "type": "integer", "description": "1-based inclusive end line." },
                    "max_bytes": { "type": "integer", "description": "Maximum bytes to return (default 65536)." }
                  }
                }
                """)
            },
            new()
            {
                Id = "list_dir",
                Description = "List files and directories inside the workspace, ignoring .git, bin, obj, and node_modules by default.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string", "description": "Relative directory path (defaults to workspace root)." },
                    "recursive": { "type": "boolean", "description": "Recurse into subdirectories (default false)." },
                    "max_entries": { "type": "integer", "description": "Maximum entries to return (default 200)." }
                  }
                }
                """)
            },
            new()
            {
                Id = "search_text",
                Description = "Search UTF-8 text across files inside the workspace with literal or regex matching.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "query": { "type": "string", "description": "Search text or regex pattern." },
                    "path": { "type": "string", "description": "Optional subdirectory to scope search." },
                    "regex": { "type": "boolean", "description": "Treat query as regular expression (default false)." },
                    "max_results": { "type": "integer", "description": "Maximum matches to return (default 100)." }
                  },
                  "required": ["query"]
                }
                """)
            },
            new()
            {
                Id = "find_files",
                Description = "Find files inside the workspace by glob pattern (e.g. **/*.cs, *.md).",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "pattern": { "type": "string", "description": "Glob or filename substring pattern." },
                    "path": { "type": "string", "description": "Optional subdirectory to scope search." },
                    "max_results": { "type": "integer", "description": "Maximum files to return (default 200)." }
                  }
                }
                """)
            },
            new()
            {
                Id = "write_file",
                Description = "Create or overwrite a UTF-8 file inside the workspace. Requires approval.",
                Risk = "medium",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["path", "filepath"],
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string", "description": "Relative or workspace-contained file path." },
                    "filepath": { "type": "string", "description": "Alias of path." },
                    "content": { "type": "string", "description": "UTF-8 content to write." }
                  },
                  "required": ["content"]
                }
                """)
            },
            new()
            {
                Id = "edit_file",
                Description = "Replace an exact unique substring in an existing UTF-8 file inside the workspace. Rejects missing or ambiguous matches. Requires approval.",
                Risk = "medium",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["path", "filepath"],
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string", "description": "Relative or workspace-contained file path." },
                    "filepath": { "type": "string", "description": "Alias of path." },
                    "target": { "type": "string", "description": "Exact unique text to replace." },
                    "replacement": { "type": "string", "description": "Replacement text." }
                  },
                  "required": ["target", "replacement"]
                }
                """)
            },
            new()
            {
                Id = "run_command",
                Description = "Execute a shell command inside the workspace with timeout and process-tree cleanup. Requires approval.",
                Risk = "high",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["command"],
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "command": { "type": "string", "description": "Shell command line to run." },
                    "cwd": { "type": "string", "description": "Optional relative working directory inside workspace." },
                    "timeout_seconds": { "type": "integer", "description": "Timeout in seconds (default 60, max 300)." }
                  },
                  "required": ["command"]
                }
                """)
            },
            new()
            {
                Id = "git_status",
                Description = "Read-only git status for the workspace repository.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""{ "type": "object", "properties": { "short": { "type": "boolean" } } }""")
            },
            new()
            {
                Id = "git_diff",
                Description = "Read-only git diff for the workspace repository.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""{ "type": "object", "properties": { "staged": { "type": "boolean" }, "path": { "type": "string" } } }""")
            },
            new()
            {
                Id = "git_log",
                Description = "Read-only git log for the workspace repository.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""{ "type": "object", "properties": { "limit": { "type": "integer" } } }""")
            },
            new()
            {
                Id = "git_commit",
                Description = "Create a local git commit for staged files (or specified paths). Requires approval.",
                Risk = "high",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["message"],
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "message": { "type": "string", "description": "Commit message." },
                    "paths": { "type": "array", "items": { "type": "string" }, "description": "Optional relative paths to stage." }
                  },
                  "required": ["message"]
                }
                """)
            },
            new()
            {
                Id = "ls",
                Description = "List files and directories inside the workspace (alias of list_dir).",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""{ "type": "object", "properties": { "path": { "type": "string" }, "recursive": { "type": "boolean" }, "max_entries": { "type": "integer" } } }""")
            },
            new()
            {
                Id = "stat",
                Description = "Inspect file or directory metadata inside the workspace.",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""{ "type": "object", "properties": { "path": { "type": "string" }, "filepath": { "type": "string" } } }""")
            },
            new()
            {
                Id = "file_search",
                Description = "Search UTF-8 text across workspace files (alias of search_text).",
                Risk = "low",
                MutatesWorkspace = false,
                RequiresApproval = false,
                RetrySafety = "safe",
                InputSchema = Schema("""{ "type": "object", "properties": { "query": { "type": "string" }, "path": { "type": "string" }, "regex": { "type": "boolean" }, "max_results": { "type": "integer" } }, "required": ["query"] }""")
            },
            new()
            {
                Id = "replace_lines",
                Description = "Replace a 1-based inclusive line range in a UTF-8 file inside the workspace. Requires approval.",
                Risk = "medium",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["path", "filepath"],
                InputSchema = Schema("""{ "type": "object", "properties": { "path": { "type": "string" }, "filepath": { "type": "string" }, "start_line": { "type": "integer" }, "end_line": { "type": "integer" }, "content": { "type": "string" }, "replacement": { "type": "string" } }, "required": ["start_line", "end_line"] }""")
            },
            new()
            {
                Id = "insert_line",
                Description = "Insert text before a 1-based line number in a UTF-8 file inside the workspace. Requires approval.",
                Risk = "medium",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["path", "filepath"],
                InputSchema = Schema("""{ "type": "object", "properties": { "path": { "type": "string" }, "filepath": { "type": "string" }, "line": { "type": "integer" }, "content": { "type": "string" } }, "required": ["line", "content"] }""")
            },
            new()
            {
                Id = "delete_line",
                Description = "Delete a 1-based line or line range in a UTF-8 file inside the workspace. Requires approval.",
                Risk = "medium",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["path", "filepath"],
                InputSchema = Schema("""{ "type": "object", "properties": { "path": { "type": "string" }, "filepath": { "type": "string" }, "line": { "type": "integer" }, "start_line": { "type": "integer" }, "end_line": { "type": "integer" } } }""")
            },
            new()
            {
                Id = "shell",
                Description = "Execute a shell command inside the workspace (alias of run_command). Requires approval.",
                Risk = "high",
                MutatesWorkspace = true,
                RequiresApproval = true,
                RetrySafety = "unsafe",
                ConfirmationFields = ["command"],
                InputSchema = Schema("""{ "type": "object", "properties": { "command": { "type": "string" }, "cwd": { "type": "string" }, "timeout_seconds": { "type": "integer" } }, "required": ["command"] }""")
            }
        };

        if (extraMcpTools is not null)
        {
            var existingIds = new HashSet<string>(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var tool in extraMcpTools)
            {
                if (existingIds.Add(tool.Id))
                    entries.Add(tool);
            }
        }

        return new ToolManifestDto
        {
            ProtocolVersion = 2,
            ManifestHash = ToolManifestHasher.Compute(entries),
            Tools = entries
        };
    }

    public static JsonElement Schema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
