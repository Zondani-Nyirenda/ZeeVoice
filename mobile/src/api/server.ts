import * as Keychain from 'react-native-keychain';
import {API_BASE_URL} from '../config';

/**
 * Which ZeeVoice server the app talks to. Defaults to the build's API_BASE_URL; the sign-in screen can change it,
 * e.g. to a PC on the same Wi-Fi (http://192.168.1.20:5080) while the backend isn't hosted yet.
 */
const SERVICE = 'zeevoice.server';
let current = API_BASE_URL;

export const server = {
  get url() { return current; },

  async load(): Promise<string> {
    try {
      const c = await Keychain.getGenericPassword({service: SERVICE});
      if (c && c.password) current = c.password;
    } catch {}
    return current;
  },

  /** Returns the cleaned URL, or throws with a message the user can act on. */
  async set(input: string): Promise<string> {
    let url = input.trim().replace(/\/+$/, '');
    if (!/^https?:\/\//i.test(url)) url = `http://${url}`;
    if (!/^https?:\/\/[^\s/]+(:\d+)?(\/.*)?$/i.test(url)) throw new Error('That server address does not look right.');
    current = url;
    try { await Keychain.setGenericPassword('server', url, {service: SERVICE}); } catch {}
    return url;
  },
};
