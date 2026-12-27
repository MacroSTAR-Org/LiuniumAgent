export type ChatProtocol =
  | "openai-chat"
  | "openai-responses"
  | "anthropic-messages"
  | "acp"
  | "opencode-serve"
  | "headless-cli"
  | "tui";

export type ReasoningVariant = "none" | "low" | "medium" | "high" | "xhigh";

export const HTTP_PROTOCOLS: readonly ChatProtocol[] = [
  "openai-chat",
  "openai-responses",
  "anthropic-messages",
];

export const HARNESS_PROTOCOLS: readonly ChatProtocol[] = [
  "acp",
  "opencode-serve",
  "headless-cli",
  "tui",
];

export const REASONING_VARIANTS: readonly ReasoningVariant[] = [
  "none",
  "low",
  "medium",
  "high",
  "xhigh",
];

export const NATIVE_GEMINI_GAP_NOTE =
  "Native Google Gemini HTTP protocol (v1beta/models/*:generateContent, x-goog-api-key, thinkingConfig, thoughtSignature) is not yet implemented in the Liunium kernel. Use OpenAI-compatible endpoint https://generativelanguage.googleapis.com/v1beta/openai with protocol=openai-chat, or run gemini-cli via acp/tui harness.";

export interface SseEvent {
  id: string | null;
  event: string;
  data: string;
}

export interface KernelHealth {
  status: string;
  name?: string;
  version?: string;
  [key: string]: unknown;
}

export interface ToolLayerReadiness {
  status: string;
  tool_count: number;
  [key: string]: unknown;
}

export interface ReadinessItem {
  id: string;
  status: string;
  reason_code?: string | null;
  reason?: string | null;
  action?: string | null;
  [key: string]: unknown;
}

export interface ReadinessReceipt {
  status: string;
  items?: ReadinessItem[];
  [key: string]: unknown;
}

export interface AgentMode {
  id: string;
  slug: string;
  display_name?: string;
  description?: string;
  latest_published_mode_version_id?: string;
  published_version_id?: string;
  [key: string]: unknown;
}

export interface AgentTemplate {
  id: string;
  slug: string;
  display_name?: string;
  description?: string;
  status?: string;
  role?: string;
  tool_scope?: string[];
  [key: string]: unknown;
}

export interface SkillResource {
  id?: string;
  resource_id?: string;
  name?: string;
  slug?: string;
  description?: string;
  scope?: string;
  source?: string;
  rank?: number;
  shadowed_by?: string | null;
  enabled?: boolean;
  [key: string]: unknown;
}

export interface McpServer {
  id: string;
  name?: string;
  transport?: string;
  url?: string;
  command?: string;
  status?: string;
  enabled?: boolean;
  tool_count?: number;
  last_error?: string | null;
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
  mode_slug?: string;
  created_at?: string;
  updated_at?: string;
  archived?: boolean;
  [key: string]: unknown;
}

export interface SessionMessage {
  id?: string;
  role?: string;
  content?: string;
  created_at?: string;
  metadata?: Record<string, unknown>;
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

export interface ToolExecutionRecord {
  id?: string;
  run_id?: string;
  tool_id?: string;
  tool?: string;
  status?: string;
  duration_ms?: number;
  arguments_preview?: string;
  result_preview?: string;
  error?: string | null;
  created_at?: string;
  [key: string]: unknown;
}

export interface TaskNodeRecord {
  id?: string;
  task_key?: string;
  title?: string;
  status?: string;
  assignee?: string;
  summary?: string;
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

export interface ModelParameters {
  temperature?: number | null;
  max_output_tokens?: number | null;
  reasoning_effort?: ReasoningVariant | null;
  [key: string]: unknown;
}

export interface ModelProvider {
  id: string;
  display_name?: string;
  driver?: string;
  protocol?: ChatProtocol | string;
  channel?: string | null;
  connection_kind?: string;
  base_url?: string | null;
  model?: string | null;
  models?: string[];
  model_parameters?: Record<string, ModelParameters>;
  headers?: Record<string, string> | null;
  timeout_seconds?: number | null;
  default_variant?: ReasoningVariant | string | null;
  has_api_key?: boolean;
  binary_path?: string | null;
  home_path?: string | null;
  server_url?: string | null;
  launch_args?: string | null;
  status?: string;
  status_message?: string;
  enabled?: boolean;
  revision?: number;
  cooldown_until?: string | null;
  [key: string]: unknown;
}

export interface ProviderWriteInput {
  id?: string;
  display_name: string;
  driver?: string;
  protocol?: ChatProtocol | string;
  connection_kind?: string;
  base_url?: string | null;
  model?: string | null;
  models?: string[];
  api_key?: string | null;
  clear_api_key?: boolean;
  headers?: Record<string, string> | null;
  timeout_seconds?: number | null;
  default_variant?: ReasoningVariant | string | null;
  binary_path?: string | null;
  home_path?: string | null;
  server_url?: string | null;
  launch_args?: string | null;
  enabled?: boolean;
}

export interface ProviderProbeResult {
  status: "ok" | "failed" | string;
  provider_instance_id?: string | null;
  provider_display_name?: string | null;
  protocol?: string | null;
  model?: string | null;
  latency_ms?: number | null;
  error?: string | null;
  category?: string | null;
  checked_at?: string | null;
}

export interface HarnessCandidate {
  driver: string;
  display_name: string;
  binary_path?: string;
  channels?: Array<{ channel?: string; protocol: string }>;
  detected_models?: string[];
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

export interface ModelHealthEntry {
  provider_instance_id: string;
  provider_display_name?: string | null;
  protocol?: string | null;
  model: string;
  status: "healthy" | "degraded" | "cooling" | string;
  is_cooling: boolean;
  consecutive_failures: number;
  failure_threshold: number;
  remaining_cooldown_seconds: number;
  cooldown_until?: string | null;
  last_category?: string | null;
  last_error?: string | null;
  last_failure_at?: string | null;
}

export interface ModelFailoverEvent {
  call_id: string;
  purpose: string;
  provider_instance_id?: string | null;
  model?: string | null;
  fallback_provider_instance_id?: string | null;
  fallback_model?: string | null;
  category?: string | null;
  reason?: string | null;
  status?: string | null;
  created_at?: string | null;
}

export interface ModelHealthSnapshot {
  entries: ModelHealthEntry[];
  recent_failovers: ModelFailoverEvent[];
  failure_threshold?: number;
  cooldown_seconds?: number;
  generated_at?: string | null;
}

export interface ModelCatalogEntry {
  provider_instance_id: string;
  provider_display_name?: string;
  protocol?: string;
  model: string;
  context_window?: number;
  input_cost_per_million?: number;
  output_cost_per_million?: number;
  supports_tool_calls?: boolean;
  supports_vision?: boolean;
  supports_reasoning?: boolean;
  [key: string]: unknown;
}

export interface ModelCatalogResponse {
  providers?: ModelProvider[];
  routes?: ModelRoute[];
  models?: ModelCatalogEntry[];
  health?: ModelHealthSnapshot | null;
}

export interface ModelInvocation {
  id?: string;
  call_id?: string;
  provider_instance_id?: string;
  model?: string;
  purpose?: string;
  protocol?: string;
  status?: string;
  error_category?: string;
  input_tokens?: number;
  output_tokens?: number;
  latency_ms?: number;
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

export interface SymbolSearchMatch {
  name: string;
  kind: string;
  path: string;
  line: number;
}

export interface SymbolSearchResponse {
  query: string;
  symbols: SymbolSearchMatch[];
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
  status: string;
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
