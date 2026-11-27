import React, {useState} from 'react';
import {ActivityIndicator, KeyboardAvoidingView, Pressable, ScrollView, StyleSheet, Text, TextInput, View} from 'react-native';
import {ApiError} from '../api/client';
import {useAuth} from '../store/authStore';
import {colors} from '../theme';

export function AuthScreen() {
  const {login, register} = useAuth();
  const [mode, setMode] = useState<'login' | 'register'>('login');
  const [fullName, setFullName] = useState('');
  const [email, setEmail] = useState('');
  const [phone, setPhone] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      if (mode === 'login') await login(email.trim(), password);
      else await register(fullName.trim(), email.trim(), phone.trim(), password);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Something went wrong.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <KeyboardAvoidingView style={styles.screen} behavior="height">
      <ScrollView contentContainerStyle={styles.content} keyboardShouldPersistTaps="handled">
        <Text style={styles.brand}>ZeeVoice AI</Text>
        <Text style={styles.tagline}>Your phone, money and day — by voice.</Text>

        {mode === 'register' && <Field label="Full name" value={fullName} onChangeText={setFullName} autoComplete="name" />}
        <Field label="Email" value={email} onChangeText={setEmail} keyboardType="email-address" autoCapitalize="none" autoComplete="email" />
        {mode === 'register' && (
          <Field label="Mobile money number" value={phone} onChangeText={setPhone} keyboardType="phone-pad" placeholder="097 123 4567" />
        )}
        <Field label="Password" value={password} onChangeText={setPassword} secureTextEntry
          autoComplete={mode === 'login' ? 'password' : 'new-password'} />
        {mode === 'register' && <Text style={styles.hint}>At least 10 characters. This is your ZeeVoice password, not your mobile money PIN.</Text>}

        {error && <Text style={styles.error} accessibilityLiveRegion="assertive">{error}</Text>}

        <Pressable style={[styles.primary, busy && {opacity: 0.6}]} onPress={submit} disabled={busy} accessibilityRole="button">
          {busy ? <ActivityIndicator color={colors.primaryText} /> : <Text style={styles.primaryText}>{mode === 'login' ? 'Sign in' : 'Create account'}</Text>}
        </Pressable>
        <Pressable onPress={() => { setMode(mode === 'login' ? 'register' : 'login'); setError(null); }} accessibilityRole="button">
          <Text style={styles.switch}>{mode === 'login' ? 'New here? Create an account' : 'Already have an account? Sign in'}</Text>
        </Pressable>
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
  primary: {backgroundColor: colors.primary, borderRadius: 12, paddingVertical: 16, alignItems: 'center', marginTop: 8},
  primaryText: {color: colors.primaryText, fontWeight: '700', fontSize: 16},
  switch: {color: colors.primary, textAlign: 'center', padding: 12, fontSize: 15},
});
