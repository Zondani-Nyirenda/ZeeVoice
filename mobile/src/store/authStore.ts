import {Platform} from 'react-native';
import {create} from 'zustand';
import {api, session} from '../api/client';
import {realtime} from '../api/realtime';
import type {AuthResponse, DeviceInfo} from '../api/types';
import {server} from '../api/server';
import {secureStore} from '../auth/secureStore';
import {Zee} from '../native/ZeeAssistant';
import {useAssistant} from './assistantStore';

/** Voice settings (realtime voice, speech rate) apply as soon as the user is signed in, not only after opening Settings. */
const loadAssistantSettings = () => api.settings().then(s => useAssistant.getState().applySettings(s)).catch(() => {});

type AuthState = {
  status: 'loading' | 'signedOut' | 'signedIn';
  fullName: string | null;
  restore(): Promise<void>;
  login(email: string, password: string): Promise<void>;
  register(fullName: string, email: string, phoneNumber: string, password: string): Promise<void>;
  logout(): Promise<void>;
};

async function deviceInfo(): Promise<DeviceInfo> {
  const id = await secureStore.installId();
  try {
    const s = await Zee.status();
    return {deviceIdentifier: id, model: s.model, osVersion: s.osVersion};
  } catch {
    return {deviceIdentifier: id, model: Platform.OS, osVersion: String(Platform.Version)};
  }
}

export const useAuth = create<AuthState>((set, get) => {
  const signedIn = async (a: AuthResponse) => {
    session.setAccessToken(a.accessToken);
    await secureStore.setRefreshToken(a.refreshToken);
    set({status: 'signedIn', fullName: a.fullName});
    realtime.start();
    loadAssistantSettings();
  };
  session.onExpired(() => { get().logout(); });

  return {
    status: 'loading',
    fullName: null,
    async restore() {
      await server.load();
      const ok = await api.tryRestore().catch(() => false);
      set({status: ok ? 'signedIn' : 'signedOut'});
      if (ok) { realtime.start(); loadAssistantSettings(); }
    },
    async login(email, password) {
      await signedIn(await api.login({email, password, device: await deviceInfo()}));
    },
    async register(fullName, email, phoneNumber, password) {
      await signedIn(await api.register({fullName, email, phoneNumber, password, device: await deviceInfo()}));
    },
    async logout() {
      const token = await secureStore.getRefreshToken();
      if (token) await api.logout(token).catch(() => {});
      Zee.stopWakeWord();
      await realtime.stop();
      await secureStore.clear();
      session.setAccessToken(null);
      set({status: 'signedOut', fullName: null});
    },
  };
});
