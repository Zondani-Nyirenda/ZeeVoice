// 10.0.2.2 is the host machine from the Android emulator. Use your PC's LAN IP for a physical phone,
// and an HTTPS URL for anything beyond local development.
export const API_BASE_URL = __DEV__ ? 'http://10.0.2.2:5080' : 'https://api.zeevoice.example';
