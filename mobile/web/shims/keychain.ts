// Web preview stand-in for react-native-keychain. On Android the real Keystore-backed keychain is used.
type Opts = {service?: string; accessible?: string};
const key = (o?: Opts) => `keychain:${o?.service ?? 'default'}`;

export const ACCESSIBLE = {WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WhenUnlockedThisDeviceOnly'};

export async function setGenericPassword(username: string, password: string, o?: Opts) {
  sessionStorage.setItem(key(o), JSON.stringify({username, password}));
  return true;
}
export async function getGenericPassword(o?: Opts): Promise<false | {username: string; password: string}> {
  const v = sessionStorage.getItem(key(o));
  return v ? JSON.parse(v) : false;
}
export async function resetGenericPassword(o?: Opts) {
  sessionStorage.removeItem(key(o));
  return true;
}
