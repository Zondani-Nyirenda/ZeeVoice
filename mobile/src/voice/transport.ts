import {RTCPeerConnection, mediaDevices} from 'react-native-webrtc';
import {buildTransport} from './transportCore';

export type {VoiceTransport} from './transportCore';

/** Phone: react-native-webrtc. Remote audio plays automatically; routing is set by Zee.setVoiceCallAudio. */
export const openTransport = () =>
  buildTransport({
    RTCPeerConnection: RTCPeerConnection as any,
    getUserMedia: c => mediaDevices.getUserMedia(c as any),
  });
