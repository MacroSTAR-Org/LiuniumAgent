export interface SseEvent {
  id: string | null;
  event: string;
  data: string;
}

export interface KernelHealth {
  status: string;
  version?: string;
  [key: string]: unknown;
}

export interface ToolLayerReadiness {
  status: string;
  tool_count: number;
  [key: string]: unknown;
}

export interface AgentMode {
  id: string;
  slug: string;
  display_name?: string;
  latest_published_mode_version_id?: string;
  published_version_id?: string;
  [key: string]: unknown;
}

export interface ProjectInfo {
  id: string;
  name: string;
  path?: string;
  storage_id?: string;
  [key: string]: unknown;
}

export interface SessionInfo {
  id: string;
  project_id?: string;
  title?: string;
  mode_version_id?: string;
  created_at?: string;
  updated_at?: string;
  [key: string]: unknown;
}

export interface SessionMessage {
  id?: string;
  role?: string;
  content?: string;
  created_at?: string;
  [key: string]: unknown;
}

export interface InteractionResponse {
  run_id?: string;
  session_id?: string;
  [key: string]: unknown;
}

export interface ExpertInstance {
  id?: string;
  handle?: string;
  agent_slug?: string;
  role?: string;
  status?: string;
  generation_depth?: number;
  write_scope?: string[] | string;
  allowed_tools?: string[];
  current_tool?: string;
  summary?: string;
  [key: string]: unknown;
}

export interface TeamPlanStep {
  task_key?: string;
  id?: string;
  title?: string;
  assignee?: string;
  status?: string;
  write_scope?: string[];
  [key: string]: unknown;
}

export interface RunOrchestration {
  run_id?: string;
  status?: string;
  phase?: string;
  agent_instances?: ExpertInstance[];
  tasks?: TeamPlanStep[];
  plan?: TeamPlanStep[];
  [key: string]: unknown;
}

export interface ApprovalRequest {
  id: string;
  run_id?: string;
  session_id?: string;
  tool_id?: string;
  tool?: string;
  risk?: string;
  status?: string;
  summary?: string;
  parameters_preview?: string;
  parameters_json?: string;
  arguments_digest?: string;
  created_at?: string;
  [key: string]: unknown;
}

export interface ModelProvider {
  id: string;
  display_name?: string;
  driver?: string;
  protocol?: string;
  base_url?: string;
  model?: string;
  enabled?: boolean;
  [key: string]: unknown;
}

export interface ModelRouteCandidate {
  provider_instance_id: string;
  model: string;
}

export interface ModelRoute {
  purpose: string;
  revision?: number;
  candidates?: ModelRouteCandidate[];
  [key: string]: unknown;
}

export interface ModelInvocation {
  id?: string;
  provider_instance_id?: string;
  model?: string;
  status?: string;
  error_category?: string;
  created_at?: string;
  [key: string]: unknown;
}

export interface FileTreeNode {
  name: string;
  path: string;
  kind: "file" | "dir";
  size?: number | null;
  has_children?: boolean;
  vcs_status?: string | null;
  children?: FileTreeNode[];
}

export interface FileTreeResponse {
  root: string;
  path: string;
  entries: FileTreeNode[];
  truncated?: boolean;
}

export interface FileSearchMatch {
  path: string;
  name: string;
  kind: "file" | "dir";
  score: number;
  vcs_status?: string | null;
}

export interface FileSearchResponse {
  query: string;
  matches: FileSearchMatch[];
  total_indexed: number;
}

export interface FileReadResponse {
  path: string;
  language: string;
  total_lines: number;
  start_line: number;
  end_line: number;
  bytes: number;
  truncated: boolean;
  content: string;
}

export interface VcsFileChange {
  path: string;
  status: string; // A | M | D | R | ?
  staged: boolean;
  unstaged: boolean;
  additions: number;
  deletions: number;
}

export interface VcsStatusResponse {
  is_git_repo: boolean;
  branch?: string | null;
  ahead: number;
  behind: number;
  changes: VcsFileChange[];
}

export interface VcsDiffResponse {
  path: string;
  diff: string;
  additions: number;
  deletions: number;
  is_new_file: boolean;
}

export interface PreviewDiffRequest {
  tool_id: string;
  path: string;
  content?: string;
  target?: string;
  replacement?: string;
}

export interface PtySessionInfo {
  id: string;
  session_id?: string | null;
  title: string;
  cwd: string;
  cols: number;
  rows: number;
  pid: number;
  alive: boolean;
  exit_code?: number | null;
  foreground_process?: string | null;
}
