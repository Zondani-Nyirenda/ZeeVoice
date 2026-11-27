import {create} from 'zustand';
import {ApiError, api, newIdempotencyKey} from '../api/client';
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
const sleep = (ms: number) => new Promise<void>(r => setTimeout(r, ms));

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
        for (let i = 0; i < 30 && !FINAL.includes(tx.status); i++) {
          await sleep(4000);
          tx = await api.transaction(tx.id);
        }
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
