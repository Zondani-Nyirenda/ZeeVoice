import React, {useEffect, useRef, useState} from 'react';
import {Pressable, ScrollView, StyleSheet, Text, TextInput, View} from 'react-native';
import type {NativeStackScreenProps} from '@react-navigation/native-stack';
import {MicButton} from '../components/MicButton';
import {TransactionConfirmCard} from '../components/TransactionConfirmCard';
import {useAssistant} from '../store/assistantStore';
import {colors} from '../theme';
import type {RootStack} from '../../App';

export function HomeScreen({navigation, startListening}: NativeStackScreenProps<RootStack, 'Home'> & {startListening?: boolean}) {
  const {state, partial, lines, pending, live, listen, stop, send, confirm, cancel} = useAssistant();
  const scroll = useRef<React.ComponentRef<typeof ScrollView>>(null);

  // Opened by the wake word / assistant gesture: go straight into listening.
  useEffect(() => { if (startListening) listen(); }, [startListening, listen]);

  return (
    <View style={styles.screen}>
      <View style={styles.header}>
        <Text style={styles.title}>Zee</Text>
        <View style={styles.nav}>
          <NavLink label="Activity" onPress={() => navigation.navigate('Transactions')} />
          <NavLink label="Settings" onPress={() => navigation.navigate('Settings')} />
        </View>
      </View>

      <ScrollView ref={scroll} style={styles.log} contentContainerStyle={{gap: 10, paddingBottom: 12}}
        onContentSizeChange={() => scroll.current?.scrollToEnd({animated: true})}>
        {lines.length === 0 && (
          <Text style={styles.empty}>
            Try "Call Mum", "Set an alarm for 6:30", "Buy K20 airtime" or "Send K200 to 0977 123 456".
          </Text>
        )}
        {lines.map((l, i) => (
          <View key={i} style={[styles.bubble, l.role === 'user' ? styles.user : styles.assistant]}>
            <Text style={l.role === 'user' ? styles.userText : styles.assistantText}>{l.text}</Text>
          </View>
        ))}
        {partial ? <Text style={styles.partial}>{partial}…</Text> : null}
      </ScrollView>

      {pending ? (
        <TransactionConfirmCard tx={pending} busy={state === 'executing'} onConfirm={confirm} onCancel={cancel} />
      ) : (
        <>
          <MicButton state={state} live={live} onPress={() => (live || state === 'listening' ? stop() : listen())} />
          <TypeInstead disabled={state === 'processing' || state === 'executing'} onSend={send} />
        </>
      )}
    </View>
  );
}

/** Typing fallback for quiet places, noisy places, or when speech recognition is unavailable. */
function TypeInstead({disabled, onSend}: {disabled: boolean; onSend: (t: string) => void}) {
  const [text, setText] = useState('');
  const submit = () => {
    const t = text.trim();
    if (!t || disabled) return;
    setText('');
    onSend(t);
  };
  return (
    <View style={styles.typeRow}>
      <TextInput value={text} onChangeText={setText} onSubmitEditing={submit} placeholder="Or type a command…"
        placeholderTextColor={colors.textMuted} style={styles.typeInput} returnKeyType="send" accessibilityLabel="Type a command" />
      <Pressable onPress={submit} disabled={disabled} style={styles.sendBtn} accessibilityRole="button" accessibilityLabel="Send">
        <Text style={styles.sendText}>Send</Text>
      </Pressable>
    </View>
  );
}

function NavLink({label, onPress}: {label: string; onPress: () => void}) {
  return (
    <Pressable onPress={onPress} accessibilityRole="link" hitSlop={8}>
      <Text style={styles.navText}>{label}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  screen: {flex: 1, backgroundColor: colors.bg, padding: 20, paddingTop: 48, gap: 16},
  header: {flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center'},
  title: {color: colors.text, fontSize: 28, fontWeight: '800'},
  nav: {flexDirection: 'row', gap: 20},
  navText: {color: colors.primary, fontSize: 15, fontWeight: '600'},
  log: {flex: 1},
  empty: {color: colors.textMuted, fontSize: 15, lineHeight: 22, textAlign: 'center', marginTop: 40, paddingHorizontal: 12},
  bubble: {maxWidth: '85%', padding: 12, borderRadius: 14},
  user: {alignSelf: 'flex-end', backgroundColor: colors.primary},
  assistant: {alignSelf: 'flex-start', backgroundColor: colors.surface},
  userText: {color: colors.primaryText, fontSize: 15},
  assistantText: {color: colors.text, fontSize: 15, lineHeight: 21},
  partial: {alignSelf: 'flex-end', color: colors.textMuted, fontStyle: 'italic'},
  typeRow: {flexDirection: 'row', gap: 8},
  typeInput: {flex: 1, backgroundColor: colors.surface, borderColor: colors.border, borderWidth: 1, borderRadius: 12,
    paddingHorizontal: 14, paddingVertical: 12, color: colors.text, fontSize: 15},
  sendBtn: {backgroundColor: colors.surfaceAlt, borderRadius: 12, paddingHorizontal: 16, justifyContent: 'center'},
  sendText: {color: colors.primary, fontWeight: '700'},
});
