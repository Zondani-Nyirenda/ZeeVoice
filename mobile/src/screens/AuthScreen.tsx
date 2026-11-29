import React, {useState} from 'react';
import {ActivityIndicator, KeyboardAvoidingView, Pressable, ScrollView, StyleSheet, Text, TextInput, View} from 'react-native';
import {ApiError, api} from '../api/client';
import {useAuth} from '../store/authStore';
import {server} from '../api/server';
import {colors} from '../theme';

export function AuthScreen() {
  const {login, register} = useAuth();
  const [mode, setMode] = useState<'login' | 'register' | 'forgot' | 'reset'>('login');
  const [code, setCode] = useState('');
  const [notice, setNotice] = useState<string | null>(null);
  const [fullName, setFullName] = useState('');
  const [email, setEmail] = useState('');
  const [phone, setPhone] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [serverUrl, setServerUrl] = useState(server.url);
  const [editingServer, setEditingServer] = useState(false);

  const submit = async () => {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      if (serverUrl !== server.url) setServerUrl(await server.set(serverUrl));
      if (mode === 'login') await login(email.trim(), password);
      else if (mode === 'register') await register(fullName.trim(), email.trim(), phone.trim(), password);
      else if (mode === 'forgot') {
        const res = await api.forgotPassword(email.trim());
        setNotice(res.message);
        setMode('reset');
      } else {
        await api.resetPassword(email.trim(), code.trim(), password);
        setPassword('');
        setCode('');
        setMode('login');
        setNotice('Password changed. All your devices were signed out. Sign in with the new password.');
      }
    } catch (e) {
      setError(e instanceof ApiError || e instanceof Error ? e.message : 'Something went wrong.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <KeyboardAvoidingView style={styles.screen} behavior="height">
      <ScrollView contentContainerStyle={styles.content} keyboardShouldPersistTaps="handled">
        <Text style={styles.brand}>ZeeVoice AI</Text>
        <Text style={styles.tagline}>Your phone, money and day — by voice.</Text>

        {(mode === 'forgot' || mode === 'reset') && (
          <Text style={styles.heading}>{mode === 'forgot' ? 'Reset your password' : 'Enter the code'}</Text>
        )}
        {mode === 'register' && <Field label="Full name" value={fullName} onChangeText={setFullName} autoComplete="name" />}
        <Field label="Email" value={email} onChangeText={setEmail} keyboardType="email-address" autoCapitalize="none" autoComplete="email"
          editable={mode !== 'reset'} />
        {mode === 'register' && (
          <Field label="Mobile money number" value={phone} onChangeText={setPhone} keyboardType="phone-pad" placeholder="097 123 4567" />
        )}
        {mode === 'forgot' && <Text style={styles.hint}>We'll send a 6-digit code by SMS to the phone number on your account.</Text>}
        {mode === 'reset' && (
          <Field label="6-digit code from the SMS" value={code} onChangeText={setCode} keyboardType="number-pad" maxLength={6}
            autoComplete="sms-otp" textContentType="oneTimeCode" />
        )}
        {mode !== 'forgot' && (
          <Field label={mode === 'reset' ? 'New password' : 'Password'} value={password} onChangeText={setPassword} secureTextEntry
            autoComplete={mode === 'login' ? 'password' : 'new-password'} />
        )}
        {(mode === 'register' || mode === 'reset') && (
          <Text style={styles.hint}>At least 10 characters. This is your ZeeVoice password, not your mobile money PIN.</Text>
        )}

        {notice && <Text style={styles.notice} accessibilityLiveRegion="polite">{notice}</Text>}
        {error && <Text style={styles.error} accessibilityLiveRegion="assertive">{error}</Text>}

        <Pressable style={[styles.primary, busy && {opacity: 0.6}]} onPress={submit} disabled={busy} accessibilityRole="button">
          {busy ? <ActivityIndicator color={colors.primaryText} /> : (
            <Text style={styles.primaryText}>
              {{login: 'Sign in', register: 'Create account', forgot: 'Send code', reset: 'Set new password'}[mode]}
            </Text>
          )}
        </Pressable>
        {mode === 'login' && (
          <Pressable onPress={() => { setMode('forgot'); setError(null); setNotice(null); }} accessibilityRole="button">
            <Text style={styles.switch}>Forgot password?</Text>
          </Pressable>
        )}
        <Pressable onPress={() => { setMode(mode === 'login' ? 'register' : 'login'); setError(null); setNotice(null); }} accessibilityRole="button">
          <Text style={styles.switch}>{mode === 'login' ? 'New here? Create an account' : 'Back to sign in'}</Text>
        </Pressable>

        {editingServer ? (
          <>
            <Field label="Server address" value={serverUrl} onChangeText={setServerUrl} autoCapitalize="none" autoCorrect={false}
              keyboardType="url" placeholder="http://192.168.1.20:5080" />
            <Text style={styles.hint}>
              While testing, use your PC's Wi-Fi address and the port the ZeeVoice server runs on. The phone must be on the same Wi-Fi.
            </Text>
          </>
        ) : (
          <Pressable onPress={() => setEditingServer(true)} accessibilityRole="button" accessibilityLabel="Change server address">
            <Text style={styles.serverLine}>Server: {serverUrl} · Change</Text>
          </Pressable>
        )}
      </ScrollView>
    </KeyboardAvoidingView>
  );
}

function Field({label, ...props}: React.ComponentProps<typeof TextInput> & {label: string}) {
  return (
    <View style={{gap: 6}}>
      <Text style={styles.label}>{label}</Text>
      <TextInput {...props} accessibilityLabel={label} placeholderTextColor={colors.textMuted} style={styles.input} />
    </View>
  );
}

const styles = StyleSheet.create({
  screen: {flex: 1, backgroundColor: colors.bg},
  content: {padding: 24, gap: 16, paddingTop: 72},
  brand: {color: colors.primary, fontSize: 34, fontWeight: '800'},
  tagline: {color: colors.textMuted, fontSize: 16, marginBottom: 16},
  label: {color: colors.textMuted, fontSize: 14},
  input: {backgroundColor: colors.surface, borderColor: colors.border, borderWidth: 1, borderRadius: 12, padding: 14, color: colors.text, fontSize: 16},
  hint: {color: colors.textMuted, fontSize: 13},
  error: {color: colors.danger, fontSize: 14},
  notice: {color: colors.primary, fontSize: 14},
  heading: {color: colors.text, fontSize: 20, fontWeight: '700'},
  primary: {backgroundColor: colors.primary, borderRadius: 12, paddingVertical: 16, alignItems: 'center', marginTop: 8},
  primaryText: {color: colors.primaryText, fontWeight: '700', fontSize: 16},
  switch: {color: colors.primary, textAlign: 'center', padding: 12, fontSize: 15},
  serverLine: {color: colors.textMuted, textAlign: 'center', fontSize: 13, padding: 8},
});
