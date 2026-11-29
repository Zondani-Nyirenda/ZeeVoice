import React, {useEffect, useRef} from 'react';
import {Animated, Easing, Pressable, StyleSheet, Text, View} from 'react-native';
import type {AssistantState} from '../api/types';
import {colors, stateCopy} from '../theme';

/** The big mic. The pulse speed and colour show whether Zee is idle, listening, thinking, waiting or executing. */
/** live = a realtime voice session is open: the button ends it. */
export function MicButton({state, live = false, onPress}: {state: AssistantState; live?: boolean; onPress: () => void}) {
  const pulse = useRef(new Animated.Value(0)).current;
  const {color, label: stateLabel} = stateCopy[state];
  const label = live && state === 'listening' ? 'Talk to Zee · tap to end' : stateLabel;
  const stoppable = live || state === 'listening';
  const active = state !== 'idle';

  useEffect(() => {
    pulse.setValue(0);
    if (!active) return;
    const loop = Animated.loop(Animated.timing(pulse, {
      toValue: 1,
      duration: state === 'listening' ? 900 : 1600,
      easing: Easing.out(Easing.quad),
      useNativeDriver: true,
    }));
    loop.start();
    return () => loop.stop();
  }, [active, state, pulse]);

  const ring = {
    transform: [{scale: pulse.interpolate({inputRange: [0, 1], outputRange: [1, 1.6]})}],
    opacity: pulse.interpolate({inputRange: [0, 1], outputRange: [0.5, 0]}),
  };

  return (
    <View style={styles.wrap}>
      <View style={styles.center}>
        <Animated.View style={[styles.ring, {borderColor: color}, ring]} />
        <Pressable
          accessibilityRole="button"
          accessibilityLabel={live ? 'End voice conversation' : state === 'listening' ? 'Stop listening' : 'Start talking to Zee'}
          onPress={onPress}
          style={({pressed}) => [styles.button, {backgroundColor: color, opacity: pressed ? 0.85 : 1}]}>
          <Text style={styles.icon}>{stoppable ? '■' : '🎙'}</Text>
        </Pressable>
      </View>
      <Text style={[styles.label, {color}]} accessibilityLiveRegion="polite">{label}</Text>
    </View>
  );
}

const SIZE = 132;
const styles = StyleSheet.create({
  wrap: {alignItems: 'center', gap: 20},
  center: {width: SIZE * 1.7, height: SIZE * 1.7, alignItems: 'center', justifyContent: 'center'},
  ring: {position: 'absolute', width: SIZE, height: SIZE, borderRadius: SIZE / 2, borderWidth: 3},
  button: {width: SIZE, height: SIZE, borderRadius: SIZE / 2, alignItems: 'center', justifyContent: 'center', elevation: 8},
  icon: {fontSize: 48, color: colors.primaryText},
  label: {fontSize: 16, fontWeight: '600'},
});
