import * as Keychain from 'react-native-keychain';

// Refresh tokens live in the Android Keystore-backed keychain, never in AsyncStorage.
const REFRESH = 'zeevoice.refresh';
const INSTALL = 'zeevoice.install';

export const secureStore = {
  async getRefreshToken(): Promise<string | null> {
    const c = await Keychain.getGenericPassword({service: REFRESH});
    return c ? c.password : null;
  },
  async setRefreshToken(token: string): Promise<void> {
    await Keychain.setGenericPassword('refresh', token, {
      service: REFRESH,
      accessible: Keychain.ACCESSIBLE.WHEN_UNLOCKED_THIS_DEVICE_ONLY,
    });
  },
  async clear(): Promise<void> {
    await Keychain.resetGenericPassword({service: REFRESH});
  },
  /** Random per-install id used to register the device (not a hardware identifier). */
  async installId(): Promise<string> {
    const c = await Keychain.getGenericPassword({service: INSTALL});
    if (c) return c.password;
    const id = Array.from({length: 32}, () => Math.floor(Math.random() * 16).toString(16)).join('');
    await Keychain.setGenericPassword('install', id, {service: INSTALL});
    return id;
  },
};
