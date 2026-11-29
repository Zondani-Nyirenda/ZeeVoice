// Web preview implementation of the native module, using the browser's Web Speech API.
// Phone-only actions (dialler, alarms, biometrics) are simulated with a visible notice.
import type {DeviceAction} from '../api/types';

type Listener = (payload: any) => void;
const listeners = new Map<string, Set<Listener>>();
const emit = (event: string, payload: any) => listeners.get(event)?.forEach(cb => cb(payload));

export type ZeeEvent = 'zee:listening' | 'zee:partial' | 'zee:result' | 'zee:error' | 'zee:level' | 'zee:speaking' | 'zee:wake';

let recognition: any = null;
let wakeWord = false;

function toast(text: string) {
  const el = document.createElement('div');
  el.textContent = text;
  Object.assign(el.style, {
    position: 'absolute', left: '16px', right: '16px', top: '16px', zIndex: '9999', padding: '12px 14px',
    background: '#1F242D', color: '#F2F4F7', border: '1px solid #2DD4A3', borderRadius: '12px',
    font: '14px system-ui, sans-serif', boxShadow: '0 8px 24px rgba(0,0,0,.4)',
  });
  (document.getElementById('phone') ?? document.body).appendChild(el);
  setTimeout(() => el.remove(), 3500);
}

const describe: Record<string, (p: Record<string, string>) => string> = {
  call: p => `Opening the dialler for ${p.contact}.`,
  sms_compose: p => `Opening a message to ${p.contact}.`,
  open_app: p => `Opening ${p.appName}.`,
  set_alarm: p => `Alarm set for ${p.time}.`,
  create_reminder: p => `Reminder set: ${p.text}.`,
  calendar_event: p => `Calendar event "${p.title}" ready to save.`,
  open_camera: () => 'Camera opened.',
  toggle_setting: p => `${p.setting} settings opened.`,
  web_search: p => `Searching for ${p.query}.`,
};

export const Zee = {
  on(event: ZeeEvent, cb: Listener) {
    if (!listeners.has(event)) listeners.set(event, new Set());
    listeners.get(event)!.add(cb);
    return () => listeners.get(event)?.delete(cb);
  },

  async startListening(lang = 'en-ZM') {
    const SR = (window as any).SpeechRecognition ?? (window as any).webkitSpeechRecognition;
    if (!SR) throw new Error('Speech recognition needs Chrome or Edge. You can still type below.');
    speechSynthesis.cancel();
    recognition?.abort();
    recognition = new SR();
    recognition.lang = lang;
    recognition.interimResults = true;
    recognition.maxAlternatives = 1;
    let final = '';
    recognition.onstart = () => emit('zee:listening', true);
    recognition.onresult = (e: any) => {
      let interim = '';
      for (let i = e.resultIndex; i < e.results.length; i++) {
        if (e.results[i].isFinal) final += e.results[i][0].transcript;
        else interim += e.results[i][0].transcript;
      }
      if (interim) emit('zee:partial', interim);
    };
    recognition.onerror = (e: any) => emit('zee:error', e.error === 'no-speech' ? 'no_match' : e.error === 'network' ? 'network' : e.error);
    recognition.onend = () => {
      emit('zee:listening', false);
      emit('zee:result', final);
    };
    recognition.start();
  },
  stopListening: () => recognition?.stop(),

  async speak(text: string, rate = 1) {
    speechSynthesis.cancel();
    const u = new SpeechSynthesisUtterance(text);
    u.rate = rate;
    u.lang = 'en-GB';
    u.onstart = () => emit('zee:speaking', true);
    u.onend = () => emit('zee:speaking', false);
    speechSynthesis.speak(u);
  },
  stopSpeaking: () => speechSynthesis.cancel(),

  async run(a: DeviceAction): Promise<{success: boolean; message: string}> {
    if (a.type === 'battery_status') {
      const b = await (navigator as any).getBattery?.().catch(() => null);
      return {success: true, message: b ? `Battery is at ${Math.round(b.level * 100)} percent${b.charging ? ' and charging' : ''}.` : 'Battery is at 80 percent.'};
    }
    if (a.type === 'read_notifications') return {success: true, message: 'You have no new notifications.'};
    if (a.type === 'web_search') window.open(`https://www.google.com/search?q=${encodeURIComponent(a.parameters.query ?? '')}`, '_blank');
    const message = describe[a.type]?.(a.parameters) ?? `Done: ${a.type}`;
    toast(`📱 On a phone: ${message}`);
    return {success: true, message};
  },

  async authenticate(title: string, subtitle: string): Promise<'biometric' | 'device_credential'> {
    // Stand-in for the Android fingerprint / screen-lock prompt.
    if (!window.confirm(`🔒 ${title}\n${subtitle}\n\n(On Android this is your fingerprint or screen lock.)`)) throw new Error('cancelled');
    return 'biometric';
  },

  async status() {
    return {
      permissions: {
        'android.permission.RECORD_AUDIO': true,
        'android.permission.READ_CONTACTS': true,
        'android.permission.POST_NOTIFICATIONS': true,
        notification_listener: false,
      } as Record<string, boolean>,
      isDefaultAssistant: false,
      wakeWordRunning: wakeWord,
      model: 'Web preview',
      osVersion: navigator.userAgent.includes('Chrome') ? 'Chrome' : 'Browser',
    };
  },
  openAssistantSettings: () => toast('📱 On a phone: opens Default apps → Digital assistant.'),
  openNotificationAccessSettings: () => toast('📱 On a phone: opens Notification access settings.'),
  async startWakeWord() { wakeWord = true; toast('📱 On a phone: "Hey Zee" listening starts with a visible notification.'); },
  stopWakeWord: () => { wakeWord = false; },
  resumeWakeWord: () => {},
  pauseWakeWord: () => {},
  setVoiceCallAudio: (_on: boolean) => {}, // the browser handles echo cancellation and output itself
  async requestCorePermissions() {},
};
