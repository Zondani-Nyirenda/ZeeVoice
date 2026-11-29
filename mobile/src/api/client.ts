import {server} from './server';
import {secureStore} from '../auth/secureStore';
import type {
  AssistantResponse, AuthResponse, ConversationSummary, DeviceInfo, Payee, RealtimeKey, RealtimeToolResult, Settings,
  Transaction,
} from './types';

export class ApiError extends Error {
  constructor(public status: number, public code: string, message: string) {
    super(message);
  }
}

let accessToken: string | null = null;
let refreshing: Promise<boolean> | null = null;
let onSessionExpired: () => void = () => {};

export const session = {
  setAccessToken: (t: string | null) => { accessToken = t; },
  /** For the SignalR connection, which authenticates with the current access token. Refreshes first if needed. */
  async freshAccessToken(): Promise<string> {
    if (!accessToken) {
      refreshing ??= refresh().finally(() => { refreshing = null; });
      await refreshing;
    }
    return accessToken ?? '';
  },
  onExpired: (cb: () => void) => { onSessionExpired = cb; },
};

async function refresh(): Promise<boolean> {
  const token = await secureStore.getRefreshToken();
  if (!token) return false;
  const res = await fetch(`${server.url}/api/auth/refresh`, {
    method: 'POST',
    headers: {'Content-Type': 'application/json'},
    body: JSON.stringify({refreshToken: token}),
  });
  if (!res.ok) return false;
  const auth = (await res.json()) as AuthResponse;
  accessToken = auth.accessToken;
  await secureStore.setRefreshToken(auth.refreshToken);
  return true;
}

async function request<T>(method: string, path: string, body?: unknown, headers: Record<string, string> = {}, retry = true): Promise<T> {
  let res: Response;
  try {
    res = await fetch(`${server.url}${path}`, {
      method,
      headers: {
        'Content-Type': 'application/json',
        ...(accessToken ? {Authorization: `Bearer ${accessToken}`} : {}),
        ...headers,
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(0, 'network', "I can't reach the server. Check your internet connection.");
  }

  if (res.status === 401 && retry && !path.startsWith('/api/auth/')) {
    // Single-flight refresh so parallel requests don't burn the rotating refresh token twice.
    refreshing ??= refresh().finally(() => { refreshing = null; });
    if (await refreshing) return request<T>(method, path, body, headers, false);
    onSessionExpired();
  }

  if (!res.ok) {
    const problem = await res.json().catch(() => ({} as any));
    throw new ApiError(res.status, problem.code ?? 'error', problem.detail ?? 'Something went wrong.');
  }
  return res.status === 204 ? (undefined as T) : ((await res.json()) as T);
}

/** Not security-sensitive: only needs to be unique per confirm tap. */
export function newIdempotencyKey(): string {
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, c => {
    const r = (Math.random() * 16) | 0;
    return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
  });
}

export const api = {
  register: (b: {fullName: string; email: string; phoneNumber: string; password: string; device: DeviceInfo}) =>
    request<AuthResponse>('POST', '/api/auth/register', b),
  login: (b: {email: string; password: string; device: DeviceInfo}) => request<AuthResponse>('POST', '/api/auth/login', b),
  logout: (refreshToken: string) => request<void>('POST', '/api/auth/logout', {refreshToken}),
  tryRestore: refresh,
  forgotPassword: (email: string) => request<{message: string}>('POST', '/api/auth/forgot-password', {email}),
  resetPassword: (email: string, code: string, newPassword: string) =>
    request<void>('POST', '/api/auth/reset-password', {email, code, newPassword}),

  sendMessage: (text: string, conversationId: string | null, grantedPermissions: string[]) =>
    request<AssistantResponse>('POST', '/api/assistant/messages', {text, conversationId, grantedPermissions}),

  /** 503 realtime_unavailable when the server has no OpenAI key. */
  realtimeSession: () => request<RealtimeKey>('POST', '/api/assistant/realtime/session'),
  realtimeTool: (b: {name: string; argumentsJson: string; conversationId: string | null; grantedPermissions: string[]}) =>
    request<RealtimeToolResult>('POST', '/api/assistant/realtime/tools', b),

  transactions: (skip = 0) => request<Transaction[]>('GET', `/api/transactions?skip=${skip}&take=20`),
  transaction: (id: string) => request<Transaction>('GET', `/api/transactions/${id}`),
  confirmTransaction: (id: string, approvalMethod: string, idempotencyKey: string) =>
    request<Transaction>('POST', `/api/transactions/${id}/confirm`, {approvalMethod}, {'Idempotency-Key': idempotencyKey}),
  cancelTransaction: (id: string) => request<Transaction>('POST', `/api/transactions/${id}/cancel`),
  refreshTransaction: (id: string) => request<Transaction>('POST', `/api/transactions/${id}/refresh-status`),

  settings: () => request<Settings>('GET', '/api/settings'),
  saveSettings: (s: Settings) => request<Settings>('PUT', '/api/settings', s),
  reportDeviceStatus: (isDefaultAssistant: boolean, permissions: {permission: string; granted: boolean}[]) =>
    request<void>('PUT', '/api/devices/current/status', {isDefaultAssistant, permissions}),

  payees: () => request<Payee[]>('GET', '/api/payees'),
  deletePayee: (id: string) => request<void>('DELETE', `/api/payees/${id}`),

  conversations: () => request<ConversationSummary[]>('GET', '/api/conversations'),
  deleteAllConversations: () => request<void>('DELETE', '/api/conversations'),
};
