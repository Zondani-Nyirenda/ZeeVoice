import {buildTransport} from './transportCore';

export type {VoiceTransport} from './transportCore';

/** Web preview: the browser's own WebRTC, so realtime voice can be tried on a PC with a headset. */
export const openTransport = () =>
  buildTransport({
    RTCPeerConnection: (globalThis as any).RTCPeerConnection,
    getUserMedia: c => navigator.mediaDevices.getUserMedia(c as MediaStreamConstraints),
    playRemote(stream) {
      const audio = new Audio();
      audio.autoplay = true;
      audio.srcObject = stream;
      audio.play().catch(() => {});
      return () => { audio.pause(); audio.srcObject = null; };
    },
  });
