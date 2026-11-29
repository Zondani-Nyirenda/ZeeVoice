import {create} from 'zustand';
import {ApiError, api, newIdempotencyKey} from '../api/client';
import {realtime} from '../api/realtime';
import type {AssistantState, Transaction} from '../api/types';
import {Zee} from '../native/ZeeAssistant';

type Line = {role: 'user' | 'assistant'; text: string};

type State = {
  state: AssistantState;
  partial: string;
  lines: Line[];
  conversationId: string | null;
  pending: Transaction | null;
  /** Kept per transaction so a retry after a network error reuses the same key and can never pay twice. */
  confirmKey: string | null;
  speechRate: number;
  listen(): Promise<void>;
  stop(): void;
  send(text: string): Promise<void>;
  confirm(): Promise<void>;
  cancel(): Promise<void>;
  reset(): void;
};

const FINAL: Transaction['status'][] = ['Succeeded', 'Failed', 'Cancelled', 'Expired'];

/**
 * Resolves with the transaction once it reaches a final state, or with its latest state after `timeoutMs`.
 * Listens for the server's live "transaction" push; polls as a fallback (slowly while the live connection is up).
 */
function waitForFinal(tx: Transaction, timeoutMs = 120_000): Promise<Transaction> {
  return new Promise(resolve => {
    let latest = tx;
    let done = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const finish = (t: Transaction) => {
      if (done) return;
      done = true;
      unsubscribe();
      clearTimeout(timer);
      clearTimeout(deadline);
      resolve(t);
    };
    const consider = (t: Transaction) => {
      if (t.id !== tx.id) return;
      latest = t;
      if (FINAL.includes(t.status)) finish(t);
    };
    const unsubscribe = realtime.onTransaction(consider);
    const deadline = setTimeout(() => finish(latest), timeoutMs);
    const poll = async () => {
      if (done) return;
      try { consider(await api.transaction(tx.id)); } catch {}
      if (!done) timer = setTimeout(poll, realtime.connected ? 15_000 : 4_000);
    };
    timer = setTimeout(poll, realtime.connected ? 15_000 : 4_000);
  });
}

async function grantedPermissions(): Promise<string[]> {
  try {
    const s = await Zee.status();
    return Object.entries(s.permissions).filter(([, v]) => v).map(([k]) => k);
  } catch {
    return [];
  }
}

export const useAssistant = create<State>((set, get) => {
  const say = (text: string) => {
    set(s => ({lines: [...s.lines, {role: 'assistant', text}]}));
    Zee.speak(text, get().speechRate).catch(() => {});
  };

  // "Hey Zee" heard while the app is open: start listening, unless something needs finishing first.
  Zee.on('zee:wake', () => {
    const s = get().state;
    if (s === 'idle') get().listen();
    else Zee.resumeWakeWord();
  });

  // Native speech events -> state
  Zee.on('zee:partial', (t: string) => set({partial: t}));
  Zee.on('zee:result', (t: string) => {
    set({partial: ''});
    if (t.trim()) get().send(t);
    else set({state: 'idle'});
  });
  Zee.on('zee:error', (code: string) => {
    if (get().state !== 'listening') return;
    set({state: 'idle', partial: ''});
    if (code === 'no_match') say("Sorry, I didn't catch that. Please try again.");
    else if (code === 'network') say('Speech recognition needs an internet connection right now.');
  });

  return {
    state: 'idle',
    partial: '',
    lines: [],
    conversationId: null,
    pending: null,
    confirmKey: null,
    speechRate: 1,

    async listen() {
      if (get().state === 'awaiting_confirmation') return; // finish the payment decision first
      Zee.stopSpeaking();
      set({state: 'listening', partial: ''});
      try {
        await Zee.startListening();
      } catch (e: any) {
        set({state: 'idle'});
        say(e?.message ?? 'I could not start listening.');
      }
    },

    stop() {
      Zee.stopListening();
      if (get().state === 'listening') set({state: 'idle'});
    },

    async send(text) {
      set(s => ({state: 'processing', lines: [...s.lines, {role: 'user', text}]}));
      try {
        const res = await api.sendMessage(text, get().conversationId, await grantedPermissions());
        set({conversationId: res.conversationId});
        say(res.reply);

        if (res.pendingTransaction) {
          set({state: 'awaiting_confirmation', pending: res.pendingTransaction, confirmKey: newIdempotencyKey()});
          return;
        }
        if (res.deviceActions.length) {
          set({state: 'executing'});
          for (const action of res.deviceActions) {
            const result = await Zee.run(action);
            // Report what the phone actually did. Only speak when it adds information or something failed.
            if (!result.success || action.type === 'battery_status' || action.type === 'read_notifications') say(result.message);
          }
        }
        set({state: 'idle'});
      } catch (e) {
        set({state: 'idle'});
        say(e instanceof ApiError ? e.message : 'Something went wrong. Please try again.');
      }
    },

    async confirm() {
      const {pending, confirmKey} = get();
      if (!pending || !confirmKey) return;
      let method: string;
      try {
        method = await Zee.authenticate('Confirm payment', `K${pending.total.toFixed(2)} to ${pending.recipientName ?? pending.recipientAccount}`);
      } catch {
        say('Payment not confirmed. You can try again or cancel.');
        return;
      }

      set({state: 'executing'});
      try {
        let tx = await api.confirmTransaction(pending.id, method, confirmKey);
        say(tx.spokenSummary);
        // Wait for the provider's real result (customer approves on the provider prompt with their PIN).
        if (!FINAL.includes(tx.status)) tx = await waitForFinal(tx);
        if (FINAL.includes(tx.status)) say(tx.spokenSummary);
        else say("It's still processing. I'll notify you when your provider confirms it.");
        set({state: 'idle', pending: null, confirmKey: null});
      } catch (e) {
        // Keep pending + confirmKey: tapping Confirm again safely replays the same idempotent request.
        set({state: 'awaiting_confirmation'});
        say(e instanceof ApiError ? e.message : 'I lost the connection. Tap confirm again; you will not be charged twice.');
        if (e instanceof ApiError && e.status === 409) set({state: 'idle', pending: null, confirmKey: null});
      }
    },

    async cancel() {
      const {pending} = get();
      set({pending: null, confirmKey: null, state: 'idle'});
      if (pending) await api.cancelTransaction(pending.id).catch(() => {});
      say('Cancelled. Nothing was sent.');
    },

    reset() {
      set({lines: [], conversationId: null, pending: null, confirmKey: null, state: 'idle'});
    },
  };
});
