import React from 'react';
import {Pressable, StyleSheet, Text, View} from 'react-native';
import type {Transaction} from '../api/types';
import {colors} from '../theme';

const typeLabel: Record<Transaction['type'], string> = {
  Transfer: 'Send money',
  Airtime: 'Buy airtime',
  BillPayment: 'Pay bill',
  MerchantPayment: 'Pay merchant',
};

/**
 * Server-generated preview of a payment. Values come from the backend, never from the AI's wording.
 * Confirm → biometric check → provider prompt where the user enters their PIN with the provider directly.
 */
export function TransactionConfirmCard({tx, busy, onConfirm, onCancel}: {
  tx: Transaction; busy: boolean; onConfirm: () => void; onCancel: () => void;
}) {
  return (
    <View style={styles.card} accessibilityRole="summary">
      <Text style={styles.kicker}>{typeLabel[tx.type]} · {tx.providerCode}</Text>
      <Text style={styles.amount}>K{tx.amount.toFixed(2)}</Text>
      <Row k="To" v={tx.recipientName ? `${tx.recipientName}\n${tx.recipientAccount}` : tx.recipientAccount} />
      <Row k="Fee" v={`K${tx.fee.toFixed(2)}`} />
      <Row k="Total" v={`K${tx.total.toFixed(2)}`} strong />
      <Text style={styles.note}>
        Check the name and number. After you confirm, your provider will ask for your PIN on its own secure prompt.
        Zee never sees your PIN.
      </Text>
      <View style={styles.actions}>
        <Pressable disabled={busy} onPress={onCancel} style={[styles.btn, styles.cancel]} accessibilityRole="button">
          <Text style={styles.cancelText}>Cancel</Text>
        </Pressable>
        <Pressable disabled={busy} onPress={onConfirm} style={[styles.btn, styles.confirm, busy && {opacity: 0.6}]} accessibilityRole="button">
          <Text style={styles.confirmText}>{busy ? 'Processing…' : 'Confirm'}</Text>
        </Pressable>
      </View>
    </View>
  );
}

function Row({k, v, strong}: {k: string; v: string; strong?: boolean}) {
  return (
    <View style={styles.row}>
      <Text style={styles.k}>{k}</Text>
      <Text style={[styles.v, strong && {fontWeight: '700'}]}>{v}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  card: {backgroundColor: colors.surface, borderRadius: 16, padding: 20, borderWidth: 1, borderColor: colors.warning, gap: 10},
  kicker: {color: colors.textMuted, fontSize: 13, textTransform: 'uppercase', letterSpacing: 0.5},
  amount: {color: colors.text, fontSize: 36, fontWeight: '700', fontVariant: ['tabular-nums']},
  row: {flexDirection: 'row', justifyContent: 'space-between', gap: 16},
  k: {color: colors.textMuted, fontSize: 15},
  v: {color: colors.text, fontSize: 15, textAlign: 'right', flexShrink: 1, fontVariant: ['tabular-nums']},
  note: {color: colors.textMuted, fontSize: 13, lineHeight: 18, marginTop: 4},
  actions: {flexDirection: 'row', gap: 12, marginTop: 6},
  btn: {flex: 1, paddingVertical: 14, borderRadius: 12, alignItems: 'center'},
  cancel: {backgroundColor: colors.surfaceAlt},
  confirm: {backgroundColor: colors.primary},
  cancelText: {color: colors.text, fontWeight: '600', fontSize: 16},
  confirmText: {color: colors.primaryText, fontWeight: '700', fontSize: 16},
});
