import React, {useCallback, useEffect, useState} from 'react';
import {FlatList, Pressable, RefreshControl, StyleSheet, Text, View} from 'react-native';
import {api} from '../api/client';
import type {Transaction} from '../api/types';
import {colors} from '../theme';

const statusColor = (s: Transaction['status']) =>
  s === 'Succeeded' ? colors.primary : s === 'Failed' ? colors.danger : s === 'Cancelled' ? colors.textMuted : colors.warning;

export function TransactionsScreen() {
  const [items, setItems] = useState<Transaction[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setItems(await api.transactions());
      setError(null);
    } catch (e: any) {
      setError(e.message);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { load(); }, [load]);

  const recheck = async (id: string) => {
    const tx = await api.refreshTransaction(id).catch(() => null);
    if (tx) setItems(xs => xs.map(x => (x.id === id ? tx : x)));
  };

  return (
    <FlatList
      style={styles.screen}
      contentContainerStyle={{padding: 16, gap: 10}}
      data={items}
      keyExtractor={t => t.id}
      refreshControl={<RefreshControl refreshing={loading} onRefresh={load} tintColor={colors.primary} />}
      ListEmptyComponent={!loading ? <Text style={styles.empty}>{error ?? 'No transactions yet.'}</Text> : undefined}
      renderItem={({item: t}) => (
        <View style={styles.row}>
          <View style={{flex: 1, gap: 4}}>
            <Text style={styles.who}>{t.recipientName ?? t.recipientAccount}</Text>
            <Text style={styles.meta}>{t.type} · {t.providerCode} · {new Date(t.createdAt).toLocaleString()}</Text>
            {t.failureReason && t.status !== 'Succeeded' ? <Text style={styles.meta}>{t.failureReason}</Text> : null}
          </View>
          <View style={{alignItems: 'flex-end', gap: 4}}>
            <Text style={styles.amount}>K{t.total.toFixed(2)}</Text>
            <Text style={[styles.status, {color: statusColor(t.status)}]}>{t.status}</Text>
            {(t.status === 'Submitted' || t.status === 'Uncertain') && (
              <Pressable onPress={() => recheck(t.id)} accessibilityRole="button"><Text style={styles.link}>Check now</Text></Pressable>
            )}
          </View>
        </View>
      )}
    />
  );
}

const styles = StyleSheet.create({
  screen: {flex: 1, backgroundColor: colors.bg},
  empty: {color: colors.textMuted, textAlign: 'center', marginTop: 40},
  row: {flexDirection: 'row', backgroundColor: colors.surface, borderRadius: 12, padding: 14, gap: 12},
  who: {color: colors.text, fontSize: 16, fontWeight: '600'},
  meta: {color: colors.textMuted, fontSize: 12},
  amount: {color: colors.text, fontSize: 16, fontWeight: '700', fontVariant: ['tabular-nums']},
  status: {fontSize: 13, fontWeight: '600'},
  link: {color: colors.primary, fontSize: 13},
});
