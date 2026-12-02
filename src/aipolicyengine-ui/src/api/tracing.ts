import { authFetch, parseErrorMessage } from "../api";

export interface TraceSpan {
  traceId: string;
  spanId: string;
  parentId?: string | null;
  name: string;
  kind: "request" | "dependency";
  start: string;
  durationMs: number;
  success: boolean;
  resultCode?: string | null;
  target?: string | null;
  dependencyType?: string | null;
  role?: string | null;
  properties: Record<string, string>;
}

export interface TraceSummary {
  traceId: string;
  start: string;
  durationMs: number;
  name: string;
  requests: number;
  errors: number;
  totalTokens: number;
  costToUs: number;
  conversationId?: string | null;
  clientAppId?: string | null;
  tenantId?: string | null;
  resultCode?: string | null;
}

interface NotConfigured { configured: false; message: string }
export type TraceListResponse = { configured: true; traces: TraceSummary[] } | NotConfigured;
export type SpansResponse = { configured: true; spans: TraceSpan[] } | NotConfigured;

async function getJson<T>(path: string, fallback: string): Promise<T> {
  const res = await authFetch(path);
  if (!res.ok) throw new Error(await parseErrorMessage(res, fallback));
  return res.json();
}

export function fetchTraces(filters: { clientAppId?: string; conversationId?: string; hours: number }): Promise<TraceListResponse> {
  const query = new URLSearchParams({ hours: String(filters.hours) });
  if (filters.clientAppId) query.set("clientAppId", filters.clientAppId);
  if (filters.conversationId) query.set("conversationId", filters.conversationId);
  return getJson(`/api/traces?${query}`, "Failed to fetch traces");
}

export function fetchTrace(traceId: string): Promise<SpansResponse> {
  return getJson(`/api/traces/${encodeURIComponent(traceId)}`, "Failed to fetch trace");
}

export function fetchConversation(conversationId: string): Promise<SpansResponse> {
  return getJson(`/api/conversations/${encodeURIComponent(conversationId)}`, "Failed to fetch conversation");
}

// --- Foundry BYO model gateway ---

export interface FoundryProject {
  id: string;
  name: string;
  displayName?: string | null;
  accountName: string;
  resourceGroup: string;
  subscriptionId: string;
  location?: string | null;
}

export interface GatewayConnection {
  id: string;
  name: string;
  category: string;
  target?: string | null;
  authType?: string | null;
  isSharedToAll: boolean;
  metadata: Record<string, string>;
}

export interface GatewayModel { name: string; model: string; version?: string; format: string }

export interface GatewayConnectionRequest {
  name: string;
  target: string;
  authType: "OAuth2" | "ApiKey";
  apiKey?: string;
  clientId?: string;
  clientSecret?: string;
  tokenUrl?: string;
  scopes: string[];
  isSharedToAll: boolean;
  deploymentInPath: boolean;
  inferenceApiVersion: string;
  deploymentApiVersion?: string;
  customHeaders?: Record<string, string>;
  models?: GatewayModel[];
  modelDiscovery?: { listModelsEndpoint: string; getModelEndpoint: string; deploymentProvider: string };
}

export interface GatewayDefaults {
  target: string;
  authType: "OAuth2";
  tokenUrl: string;
  scopes: string[];
  deploymentInPath: boolean;
  inferenceApiVersion: string;
}

export function fetchGatewayDefaults(): Promise<GatewayDefaults> {
  return getJson("/api/foundry/gateway-defaults", "Failed to fetch gateway defaults");
}

export function fetchFoundryProjects(): Promise<FoundryProject[]> {
  return getJson("/api/foundry/projects", "Failed to fetch Foundry projects");
}

export function fetchGatewayConnections(projectId: string): Promise<GatewayConnection[]> {
  return getJson(`/api/foundry/connections?projectId=${encodeURIComponent(projectId)}`, "Failed to fetch connections");
}

export async function upsertGatewayConnection(projectId: string, request: GatewayConnectionRequest): Promise<GatewayConnection> {
  const res = await authFetch(`/api/foundry/connections?projectId=${encodeURIComponent(projectId)}`, {
    method: "PUT",
    body: JSON.stringify(request),
  });
  if (!res.ok) throw new Error(await parseErrorMessage(res, "Failed to save connection"));
  return res.json();
}

export async function deleteGatewayConnection(projectId: string, name: string): Promise<void> {
  const res = await authFetch(
    `/api/foundry/connections/${encodeURIComponent(name)}?projectId=${encodeURIComponent(projectId)}`,
    { method: "DELETE" });
  if (!res.ok) throw new Error(await parseErrorMessage(res, "Failed to delete connection"));
}
