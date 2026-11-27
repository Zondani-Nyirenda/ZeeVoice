export const colors = {
  bg: '#0E1116',
  surface: '#171B22',
  surfaceAlt: '#1F242D',
  border: '#2A303B',
  text: '#F2F4F7',
  textMuted: '#98A2B3',
  primary: '#2DD4A3',
  primaryText: '#04130E',
  warning: '#F5B544',
  danger: '#F2665C',
  listening: '#4C9AFF',
};

export const stateCopy: Record<string, {label: string; color: string}> = {
  idle: {label: 'Tap to talk, or say "Hey Zee"', color: colors.primary},
  listening: {label: 'Listening…', color: colors.listening},
  processing: {label: 'Thinking…', color: colors.warning},
  awaiting_confirmation: {label: 'Waiting for your confirmation', color: colors.warning},
  executing: {label: 'Working on it…', color: colors.primary},
};
