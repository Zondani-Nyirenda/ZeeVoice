import {HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel} from '@microsoft/signalr';
import {API_BASE_URL} from '../config';
import {session} from './client';
import type {Transaction} from './types';

/**
 * Live updates from the server (SignalR hub /hubs/assistant). The server pushes:
 *   "transaction"  - a transaction changed state (submitted, succeeded, failed, uncertain)
 *   "notification" - a stored notification (payment results etc.)
 * Best effort: the app still polls slowly as a fallback, so a dropped connection never loses a result.
 */
type Handlers = {
  transaction: Set<(t: Transaction) => void>;
  notification: Set<(n: {title: string; body: string; relatedEntityId: string | null}) => void>;
};
const handlers: Handlers = {transaction: new Set(), notification: new Set()};
let connection: HubConnection | null = null;

export const realtime = {
  async start() {
    if (connection && connection.state !== HubConnectionState.Disconnected) return;
    connection = new HubConnectionBuilder()
      .withUrl(`${API_BASE_URL}/hubs/assistant`, {accessTokenFactory: () => session.freshAccessToken()})
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(LogLevel.Warning)
      .build();
    connection.on('transaction', (t: Transaction) => handlers.transaction.forEach(h => h(t)));
    connection.on('notification', n => handlers.notification.forEach(h => h(n)));
    // If the reconnect attempts run out (e.g. long offline), try again later rather than giving up for the session.
    connection.onclose(() => setTimeout(() => { if (connection) realtime.start().catch(() => {}); }, 30000));
    await connection.start().catch(() => {}); // offline now: the onclose retry and polling cover it
  },

  async stop() {
    const c = connection;
    connection = null;
    await c?.stop().catch(() => {});
  },

  get connected() {
    return connection?.state === HubConnectionState.Connected;
  },

  onTransaction(cb: (t: Transaction) => void) {
    handlers.transaction.add(cb);
    return () => { handlers.transaction.delete(cb); };
  },

  onNotification(cb: Handlers['notification'] extends Set<infer F> ? F : never) {
    handlers.notification.add(cb);
    return () => { handlers.notification.delete(cb); };
  },
};
