import React, {useCallback, useEffect, useState} from 'react';
import {Alert, AppState, Pressable, ScrollView, StyleSheet, Switch, Text, View} from 'react-native';
import {api} from '../api/client';
import type {Payee, Settings} from '../api/types';
import {Zee} from '../native/ZeeAssistant';
import {useAssistant} from '../store/assistantStore';
import {useAuth} from '../store/authStore';
import {colors} from '../theme';

type Status = Awaited<ReturnType<typeof Zee.status>>;

const languages = [
  {tag: 'en-ZM', label: 'English'},
  {tag: 'bem-ZM', label: 'Bemba'},
  {tag: 'ny-ZM', label: 'Nyanja'},
];

const permissionLabels: Record<string, string> = {
  'android.permission.RECORD_AUDIO': 'Microphone',
  'android.permission.READ_CONTACTS': 'Contacts (call by name)',
  'android.permission.POST_NOTIFICATIONS': 'Notifications & reminders',
  notification_listener: 'Read my notifications',
};

export function SettingsScreen() {
  const logout = useAuth(s => s.logout);
  const resetConversation = useAssistant(s => s.reset);
  const applySettings = useAssistant(s => s.applySettings);
  const [settings, setSettings] = useState<Settings | null>(null);
  const [status, setStatus] = useState<Status | null>(null);
  const [payees, setPayees] = useState<Payee[]>([]);

  const refreshStatus = useCallback(async () => {
    try {
      const s = await Zee.status();
      setStatus(s);
      await api.reportDeviceStatus(s.isDefaultAssistant,
        Object.entries(s.permissions).map(([permission, granted]) => ({permission, granted}))).catch(() => {});
    } catch {}
  }, []);

  useEffect(() => {
    api.settings().then(s => { setSettings(s); applySettings(s); }).catch(() => {});
    api.payees().then(setPayees).catch(() => {});
    refreshStatus();
    // Re-check after the user returns from system settings.
    const sub = AppState.addEventListener('change', s => { if (s === 'active') refreshStatus(); });
    return () => sub.remove();
  }, [refreshStatus, applySettings]);

  const save = async (patch: Partial<Settings>) => {
    if (!settings) return;
    const next = {...settings, ...patch};
    setSettings(next);
    try { const saved = await api.saveSettings(next); setSettings(saved); applySettings(saved); } catch (e: any) { Alert.alert('Not saved', e.message); setSettings(settings); }
  };

  const toggleWakeWord = async (on: boolean) => {
    try {
      if (on) await Zee.startWakeWord(); else Zee.stopWakeWord();
      await save({wakeWordEnabled: on});
      refreshStatus();
    } catch (e: any) {
      Alert.alert('Wake word', e.message);
    }
  };

  const removePayee = (p: Payee) => Alert.alert(`Forget ${p.name}?`, `Zee will no longer find ${p.recipientAccount} by name.`, [
    {text: 'Cancel', style: 'cancel'},
    {text: 'Forget', style: 'destructive', onPress: async () => {
      await api.deletePayee(p.id).catch(() => {});
      setPayees(list => list.filter(x => x.id !== p.id));
    }},
  ]);

  const deleteHistory = () => Alert.alert('Delete conversation history?', 'Transaction records are kept for your security.', [
    {text: 'Cancel', style: 'cancel'},
    {text: 'Delete', style: 'destructive', onPress: async () => { await api.deleteAllConversations().catch(() => {}); resetConversation(); }},
  ]);

  return (
    <ScrollView style={styles.screen} contentContainerStyle={{padding: 16, gap: 24}}>
      <Section title="Assistant">
        <Toggle label={`Listen for "${settings?.wakePhrase ?? 'Hey Zee'}"`} value={!!status?.wakeWordRunning} onChange={toggleWakeWord}
          hint="A notification stays visible while listening. Audio for the wake word is processed on this phone." />
        <Toggle label="Realtime voice (beta)" value={!!settings?.realtimeVoice} onChange={v => save({realtimeVoice: v})}
          hint="Talk naturally and interrupt Zee, like a phone call. Uses more mobile data (about 1 MB a minute). Hangs up after a minute of silence." />
        <Row label="Default digital assistant" value={status?.isDefaultAssistant ? 'Yes' : 'No'}
          action={status?.isDefaultAssistant ? undefined : {label: 'Set up', onPress: Zee.openAssistantSettings}} />
      </Section>

      <Section title="Language">
        <View style={styles.chips}>
          {languages.map(l => {
            const on = (settings?.language ?? 'en-ZM') === l.tag;
            return (
              <Pressable key={l.tag} onPress={() => save({language: l.tag})} style={[styles.chip, on && styles.chipOn]}
                accessibilityRole="radio" accessibilityState={{selected: on}}>
                <Text style={[styles.chipText, on && styles.chipTextOn]}>{l.label}</Text>
              </Pressable>
            );
          })}
        </View>
        <Text style={styles.hint}>Zee replies in this language. You can mix it with English when you speak. Phone commands like "open WhatsApp" work in any of them.</Text>
      </Section>

      <Section title="Permissions">
        {status && Object.entries(status.permissions).map(([k, granted]) => (
          <Row key={k} label={permissionLabels[k] ?? k} value={granted ? 'Allowed' : 'Off'}
            action={granted ? undefined : {
              label: 'Allow',
              onPress: k === 'notification_listener' ? Zee.openNotificationAccessSettings : () => Zee.requestCorePermissions().then(refreshStatus),
            }} />
        ))}
      </Section>

      <Section title="Payments & security">
        <Row label="Default provider" value={settings?.defaultPaymentProvider ?? 'Not set'} />
        <Row label="Per-payment limit" value={settings ? `K${settings.transactionLimit.toFixed(0)}` : '…'} />
        <Text style={styles.hint}>Every payment needs your fingerprint or screen lock, then your provider's own PIN prompt.</Text>
      </Section>

      <Section title="Saved recipients">
        {payees.length === 0
          ? <Text style={styles.hint}>People you pay successfully are saved here, so you can say "send K50 to Mary" next time.</Text>
          : payees.map(p => (
            <Row key={p.id} label={p.name} value={p.recipientAccount} action={{label: 'Forget', onPress: () => removePayee(p)}} />
          ))}
      </Section>

      <Section title="Privacy">
        <Toggle label="Save conversation history" value={!!settings?.saveConversationHistory}
          onChange={v => save({saveConversationHistory: v})} />
        <Pressable onPress={deleteHistory} accessibilityRole="button"><Text style={styles.danger}>Delete conversation history</Text></Pressable>
      </Section>

      <Pressable onPress={logout} style={styles.signOut} accessibilityRole="button"><Text style={styles.signOutText}>Sign out</Text></Pressable>
    </ScrollView>
  );
}

function Section({title, children}: {title: string; children: React.ReactNode}) {
  return (
    <View style={{gap: 8}}>
      <Text style={styles.section}>{title}</Text>
      <View style={styles.card}>{children}</View>
    </View>
  );
}

function Toggle({label, value, onChange, hint}: {label: string; value: boolean; onChange: (v: boolean) => void; hint?: string}) {
  return (
    <View style={{gap: 4}}>
      <View style={styles.row}>
        <Text style={styles.label}>{label}</Text>
        <Switch value={value} onValueChange={onChange} accessibilityLabel={label} trackColor={{true: colors.primary}} />
      </View>
      {hint && <Text style={styles.hint}>{hint}</Text>}
    </View>
  );
}

function Row({label, value, action}: {label: string; value: string; action?: {label: string; onPress: () => void}}) {
  return (
    <View style={styles.row}>
      <Text style={styles.label}>{label}</Text>
      <View style={{flexDirection: 'row', gap: 12, alignItems: 'center'}}>
        <Text style={styles.value}>{value}</Text>
        {action && <Pressable onPress={action.onPress} accessibilityRole="button"><Text style={styles.link}>{action.label}</Text></Pressable>}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  screen: {flex: 1, backgroundColor: colors.bg},
  section: {color: colors.textMuted, fontSize: 13, textTransform: 'uppercase', letterSpacing: 0.5},
  card: {backgroundColor: colors.surface, borderRadius: 14, padding: 16, gap: 16},
  row: {flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center', gap: 12},
  label: {color: colors.text, fontSize: 15, flexShrink: 1},
  value: {color: colors.textMuted, fontSize: 15},
  link: {color: colors.primary, fontSize: 15, fontWeight: '600'},
  hint: {color: colors.textMuted, fontSize: 13, lineHeight: 18},
  danger: {color: colors.danger, fontSize: 15},
  chips: {flexDirection: 'row', gap: 8, flexWrap: 'wrap'},
  chip: {borderColor: colors.border, borderWidth: 1, borderRadius: 20, paddingVertical: 8, paddingHorizontal: 16},
  chipOn: {backgroundColor: colors.primary, borderColor: colors.primary},
  chipText: {color: colors.text, fontSize: 15},
  chipTextOn: {color: colors.primaryText, fontWeight: '700'},
  signOut: {padding: 16, alignItems: 'center'},
  signOutText: {color: colors.danger, fontSize: 16, fontWeight: '600'},
});
