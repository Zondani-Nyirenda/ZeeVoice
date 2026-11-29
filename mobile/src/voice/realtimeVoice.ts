import {api} from '../api/client';
import {openTransport, type VoiceTransport} from './transport';

/**
 * One speech-to-speech conversation with the OpenAI Realtime model over WebRTC.
 *
 * The server mints a 10-minute key with Zee's instructions and tools already fixed (POST /api/assistant/realtime/session),
 * so the phone never holds the OpenAI API key and cannot change what the model is allowed to do. Every tool call the
 * model makes is sent back to our server (onToolCall), which applies the same validation, permissions and
 * preview-only money rules as typed messages.
 */
const CALLS_URL = 'https://api.openai.com/v1/realtime/calls';
const IDLE_MS = 60_000;          // hang up after a minute with nobody speaking, so a forgotten session doesn't keep billing
const MAX_MS = 15 * 60_000;      // hard cap per session

export type VoiceStatus = 'listening' | 'thinking' | 'speaking' | 'executing';
export type EndReason = 'user' | 'idle' | 'limit' | 'done' | 'lost';

export type VoiceCallbacks = {
  onStatus(s: VoiceStatus): void;
  onUserText(text: string): void;
  onAssistantText(text: string): void;
  /** Runs one tool call; returns the text the model gets back as the function result. */
  onToolCall(name: string, argumentsJson: string): Promise<{output: string; leavesApp?: boolean}>;
  /** True while something on screen still needs the user (e.g. a payment card), so idle hang-up waits. */
  isBusy(): boolean;
  onEnded(reason: EndReason): void;
};

export class RealtimeVoiceSession {
  private responseActive = false;
  private toolsRunning = false;
  private queued: object[] = [];
  private endAfterReply = false;
  private ended = false;
  private idleTimer?: ReturnType<typeof setTimeout>;
  private maxTimer?: ReturnType<typeof setTimeout>;

  private constructor(private t: VoiceTransport, private cb: VoiceCallbacks) {}

  /** Throws with a user-facing message if the session can't start. ApiError 503 means realtime isn't configured on the server. */
  static async start(cb: VoiceCallbacks): Promise<RealtimeVoiceSession> {
    const key = await api.realtimeSession();
    const t = await openTransport();
    try {
      const offer = await t.createOffer();
      let res: Response;
      try {
        res = await fetch(CALLS_URL, {
          method: 'POST',
          headers: {Authorization: `Bearer ${key.clientSecret}`, 'Content-Type': 'application/sdp'},
          body: offer,
        });
      } catch {
        throw new Error("I can't reach the voice service. Check your internet connection.");
      }
      if (!res.ok) throw new Error('The voice service refused the connection. Please try again.');
      await t.acceptAnswer(await res.text());
      await t.ready;
    } catch (e) {
      t.close();
      throw e;
    }
    const s = new RealtimeVoiceSession(t, cb);
    t.onEvent(e => s.handle(e));
    t.onLost(() => s.finish('lost'));
    s.touch();
    s.maxTimer = setTimeout(() => s.end('limit'), MAX_MS);
    cb.onStatus('listening');
    return s;
  }

  /** Tells the model something that happened outside the conversation (e.g. a payment result) and has it tell the user. */
  announce(text: string) {
    this.t.send({
      type: 'conversation.item.create',
      item: {type: 'message', role: 'system', content: [{type: 'input_text', text}]},
    });
    this.requestResponse({instructions: 'Tell the user this now, briefly, in their language. Keep amounts and names exactly as given.'});
    this.touch();
  }

  end(reason: EndReason = 'user') {
    this.finish(reason);
  }

  private finish(reason: EndReason) {
    if (this.ended) return;
    this.ended = true;
    clearTimeout(this.idleTimer);
    clearTimeout(this.maxTimer);
    this.t.close();
    this.cb.onEnded(reason);
  }

  private touch() {
    clearTimeout(this.idleTimer);
    this.idleTimer = setTimeout(() => {
      if (this.cb.isBusy() || this.responseActive || this.toolsRunning) this.touch();
      else this.end('idle');
    }, IDLE_MS);
  }

  /** The model allows one response at a time; anything asked for meanwhile waits its turn. */
  private requestResponse(response?: object) {
    const event = response ? {type: 'response.create', response} : {type: 'response.create'};
    if (this.responseActive || this.toolsRunning) { this.queued.push(event); return; }
    this.responseActive = true;
    this.t.send(event);
  }

  private flush() {
    const next = this.queued.shift();
    if (!next) return;
    this.responseActive = true;
    this.t.send(next);
  }

  private async handle(e: any) {
    switch (e.type) {
      case 'input_audio_buffer.speech_started':
        this.touch();
        this.cb.onStatus('listening');
        break;
      case 'input_audio_buffer.speech_stopped':
        this.cb.onStatus('thinking');
        break;
      case 'conversation.item.input_audio_transcription.completed':
        if (e.transcript?.trim()) this.cb.onUserText(e.transcript.trim());
        break;
      case 'response.created':
        this.responseActive = true;
        break;
      case 'output_audio_buffer.started':
        this.cb.onStatus('speaking');
        break;
      case 'output_audio_buffer.stopped':
        this.cb.onStatus('listening');
        if (this.endAfterReply && !this.responseActive) this.end('done');
        break;
      case 'response.output_audio_transcript.done':
        if (e.transcript?.trim()) this.cb.onAssistantText(e.transcript.trim());
        break;
      case 'response.done':
        this.responseActive = false;
        this.touch();
        await this.runToolCalls(e.response?.output ?? []);
        break;
      case 'error':
        // Losing a race with the model's own auto-response is harmless; anything else is worth seeing in logs.
        if (e.error?.code !== 'conversation_already_has_active_response') console.warn('realtime error', e.error);
        this.responseActive = false;
        this.flush();
        break;
    }
  }

  private async runToolCalls(output: any[]) {
    const calls = output.filter(i => i?.type === 'function_call');
    if (!calls.length) { this.flush(); return; }

    this.toolsRunning = true;
    this.cb.onStatus('executing');
    for (const call of calls) {
      let result: string;
      try {
        const r = await this.cb.onToolCall(call.name, call.arguments ?? '{}');
        result = r.output;
        if (r.leavesApp) this.endAfterReply = true; // e.g. the dialler opens: say "Calling Mum" and hang up
      } catch (err: any) {
        result = JSON.stringify({error: err?.message ?? 'The tool failed.'});
      }
      if (this.ended) return;
      this.t.send({type: 'conversation.item.create', item: {type: 'function_call_output', call_id: call.call_id, output: result}});
    }
    this.toolsRunning = false;
    this.requestResponse();
  }
}
