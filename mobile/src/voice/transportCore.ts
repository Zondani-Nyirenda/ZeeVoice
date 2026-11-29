/**
 * WebRTC link to the OpenAI Realtime model: the microphone goes up as an audio track, Zee's voice comes back as one,
 * and JSON events travel over the "oai-events" data channel. Platform files supply the WebRTC implementation
 * (react-native-webrtc on the phone, the browser's own in the web preview).
 */
export type VoiceTransport = {
  createOffer(): Promise<string>;
  acceptAnswer(sdp: string): Promise<void>;
  /** Resolves when the data channel is open and events can be sent. */
  ready: Promise<void>;
  send(event: object): void;
  onEvent(cb: (event: any) => void): void;
  /** The connection dropped (network loss, remote hang-up). Not called after close(). */
  onLost(cb: () => void): void;
  close(): void;
};

export type WebRtcDeps = {
  RTCPeerConnection: new (config: object) => any;
  getUserMedia(constraints: object): Promise<any>;
  /** Plays Zee's voice. react-native-webrtc plays remote audio by itself; the browser needs an <audio> element. */
  playRemote?(stream: any): () => void;
};

const MIC = {audio: {echoCancellation: true, noiseSuppression: true, autoGainControl: true}, video: false};

export async function buildTransport(deps: WebRtcDeps): Promise<VoiceTransport> {
  let mic: any;
  try {
    mic = await deps.getUserMedia(MIC);
  } catch {
    throw new Error('Zee needs the microphone for voice. Allow it in Settings.');
  }

  const pc = new deps.RTCPeerConnection({});
  for (const track of mic.getAudioTracks()) pc.addTrack(track, mic);
  let stopPlayback: (() => void) | undefined;
  pc.addEventListener('track', (e: any) => {
    if (e.streams?.[0] && deps.playRemote) stopPlayback = deps.playRemote(e.streams[0]);
  });

  const dc = pc.createDataChannel('oai-events');
  let closed = false;
  let eventCb: (e: any) => void = () => {};
  let lostCb: () => void = () => {};

  const ready = new Promise<void>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('Voice connection timed out.')), 15_000);
    dc.addEventListener('open', () => { clearTimeout(timer); resolve(); });
  });
  ready.catch(() => {}); // the caller awaits it; avoid an unhandled rejection if they bail out first

  dc.addEventListener('message', (e: any) => {
    try { eventCb(JSON.parse(e.data)); } catch {}
  });
  const lost = () => { if (!closed) { closed = true; lostCb(); } };
  dc.addEventListener('close', lost);
  pc.addEventListener('connectionstatechange', () => {
    if (pc.connectionState === 'failed' || pc.connectionState === 'closed') lost();
  });

  return {
    async createOffer() {
      const offer = await pc.createOffer({});
      await pc.setLocalDescription(offer);
      return offer.sdp as string;
    },
    acceptAnswer: sdp => pc.setRemoteDescription({type: 'answer', sdp}),
    ready,
    send(event) {
      if (!closed && dc.readyState === 'open') dc.send(JSON.stringify(event));
    },
    onEvent: cb => { eventCb = cb; },
    onLost: cb => { lostCb = cb; },
    close() {
      closed = true;
      try { dc.close(); } catch {}
      for (const t of mic.getTracks()) { try { t.stop(); } catch {} }
      try { pc.close(); } catch {}
      stopPlayback?.();
    },
  };
}
