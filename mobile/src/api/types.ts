export type AuthResponse = {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  userId: string;
  fullName: string;
  deviceId: string | null;
};

export type DeviceInfo = {deviceIdentifier: string; model: string; osVersion: string; pushToken?: string | null};

export type DeviceAction = {
  type: string;
  parameters: Record<string, string>;
  requiresUserConfirmation: boolean;
};

export type TransactionStatus =
  | 'Previewed' | 'Confirmed' | 'Submitted' | 'Succeeded' | 'Failed' | 'Uncertain' | 'Cancelled' | 'Expired';

export type Transaction = {
  id: string;
  type: 'Transfer' | 'Airtime' | 'BillPayment' | 'MerchantPayment';
  status: TransactionStatus;
  providerCode: string;
  amount: number;
  fee: number;
  total: number;
  currency: string;
  recipientAccount: string;
  recipientName: string | null;
  reference: string | null;
  providerReference: string | null;
  failureReason: string | null;
  createdAt: string;
  previewExpiresAt: string;
  completedAt: string | null;
  spokenSummary: string;
};

export type AssistantState = 'idle' | 'listening' | 'processing' | 'awaiting_confirmation' | 'executing';

export type AssistantResponse = {
  conversationId: string;
  reply: string;
  state: 'idle' | 'awaiting_confirmation' | 'executing';
  deviceActions: DeviceAction[];
  pendingTransaction: Transaction | null;
  handledLocally: boolean;
};

export type Settings = {
  assistantEnabled: boolean;
  wakeWordEnabled: boolean;
  wakePhrase: string;
  wakeWordSensitivity: number;
  language: string;
  voice: string;
  speechRate: number;
  conversationRetentionDays: number;
  saveConversationHistory: boolean;
  defaultPaymentProvider: string | null;
  transactionLimit: number;
  /** Talk with the Realtime voice model instead of on-device recognition + spoken text replies. */
  realtimeVoice: boolean;
};

export type ConversationSummary = {id: string; title: string | null; lastActivityAt: string};

export type Payee = {id: string; name: string; recipientAccount: string; providerCode: string | null; timesUsed: number; lastUsedAt: string};

/** Short-lived key for one realtime voice session. */
export type RealtimeKey = {clientSecret: string; expiresAt: string; model: string; voice: string};

export type RealtimeToolResult = {
  success: boolean;
  output: string;
  deviceAction: DeviceAction | null;
  pendingTransaction: Transaction | null;
};
