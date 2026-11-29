import {NativeEventEmitter, NativeModules, PermissionsAndroid, Platform} from 'react-native';
import type {Permission} from 'react-native';
import type {DeviceAction} from '../api/types';

type DeviceStatus = {
  permissions: Record<string, boolean>;
  isDefaultAssistant: boolean;
  wakeWordRunning: boolean;
  model: string;
  osVersion: string;
};

type Native = {
  startListening(languageTag: string): Promise<void>;
  stopListening(): void;
  speak(text: string, rate: number): Promise<void>;
  stopSpeaking(): void;
  executeDeviceAction(type: string, params: Record<string, string>): Promise<{success: boolean; message: string}>;
  authenticate(title: string, subtitle: string): Promise<'biometric' | 'device_credential'>;
  getDeviceStatus(): Promise<DeviceStatus>;
  openAssistantSettings(): void;
  openNotificationAccessSettings(): void;
  startWakeWord(): Promise<void>;
  stopWakeWord(): void;
  resumeWakeWord(): void;
  pauseWakeWord(): void;
  setVoiceCallAudio(on: boolean): void;
};

const native: Native | undefined = Platform.OS === 'android' ? NativeModules.ZeeAssistant : undefined;
const emitter = native ? new NativeEventEmitter(NativeModules.ZeeAssistant) : undefined;

function requireNative(): Native {
  if (!native) throw new Error('ZeeAssistant native module is only available on Android.');
  return native;
}

/** zee:wake = "Hey Zee" was heard (or the assistant gesture used) while the app is open. */
export type ZeeEvent = 'zee:listening' | 'zee:partial' | 'zee:result' | 'zee:error' | 'zee:level' | 'zee:speaking' | 'zee:wake';

export const Zee = {
  on(event: ZeeEvent, cb: (payload: any) => void) {
    const sub = emitter?.addListener(event, cb);
    return () => sub?.remove();
  },
  startListening: (lang = 'en-ZM') => requireNative().startListening(lang),
  stopListening: () => native?.stopListening(),
  speak: (text: string, rate = 1) => requireNative().speak(text, rate),
  stopSpeaking: () => native?.stopSpeaking(),
  run: (a: DeviceAction) => requireNative().executeDeviceAction(a.type, a.parameters),
  authenticate: (title: string, subtitle: string) => requireNative().authenticate(title, subtitle),
  status: () => requireNative().getDeviceStatus(),
  openAssistantSettings: () => native?.openAssistantSettings(),
  openNotificationAccessSettings: () => native?.openNotificationAccessSettings(),
  startWakeWord: () => requireNative().startWakeWord(),
  stopWakeWord: () => native?.stopWakeWord(),
  resumeWakeWord: () => native?.resumeWakeWord(),
  pauseWakeWord: () => native?.pauseWakeWord(),
  setVoiceCallAudio: (on: boolean) => native?.setVoiceCallAudio(on),

  async requestCorePermissions(): Promise<void> {
    if (Platform.OS !== 'android') return;
    const wanted: Permission[] = [PermissionsAndroid.PERMISSIONS.RECORD_AUDIO, PermissionsAndroid.PERMISSIONS.READ_CONTACTS];
    if ((Platform.Version as number) >= 33) wanted.push(PermissionsAndroid.PERMISSIONS.POST_NOTIFICATIONS);
    await PermissionsAndroid.requestMultiple(wanted);
  },
};
