import React, {useEffect} from 'react';
import {ActivityIndicator, StatusBar, View} from 'react-native';
import {DarkTheme, NavigationContainer} from '@react-navigation/native';
import {createNativeStackNavigator} from '@react-navigation/native-stack';
import {SafeAreaProvider} from 'react-native-safe-area-context';
import {Zee} from './src/native/ZeeAssistant';
import {AuthScreen} from './src/screens/AuthScreen';
import {HomeScreen} from './src/screens/HomeScreen';
import {SettingsScreen} from './src/screens/SettingsScreen';
import {TransactionsScreen} from './src/screens/TransactionsScreen';
import {useAuth} from './src/store/authStore';
import {colors} from './src/theme';

export type RootStack = {Auth: undefined; Home: undefined; Transactions: undefined; Settings: undefined};
const Stack = createNativeStackNavigator<RootStack>();

const theme = {...DarkTheme, colors: {...DarkTheme.colors, background: colors.bg, card: colors.bg, primary: colors.primary, text: colors.text}};

/** `startListening` is passed by MainActivity when opened from the wake word or the assistant gesture. */
export default function App({startListening}: {startListening?: boolean}) {
  const {status, restore} = useAuth();

  useEffect(() => {
    restore();
    Zee.requestCorePermissions().catch(() => {});
  }, [restore]);

  if (status === 'loading') {
    return (
      <View style={{flex: 1, backgroundColor: colors.bg, alignItems: 'center', justifyContent: 'center'}}>
        <ActivityIndicator color={colors.primary} size="large" />
      </View>
    );
  }

  return (
    <SafeAreaProvider>
      <StatusBar barStyle="light-content" />
      <NavigationContainer theme={theme}>
        <Stack.Navigator screenOptions={{headerTintColor: colors.text}}>
          {status === 'signedIn' ? (
            <>
              <Stack.Screen name="Home" options={{headerShown: false}}>
                {props => <HomeScreen {...props} startListening={startListening} />}
              </Stack.Screen>
              <Stack.Screen name="Transactions" component={TransactionsScreen} options={{title: 'Activity'}} />
              <Stack.Screen name="Settings" component={SettingsScreen} />
            </>
          ) : (
            <Stack.Screen name="Auth" component={AuthScreen} options={{headerShown: false}} />
          )}
        </Stack.Navigator>
      </NavigationContainer>
    </SafeAreaProvider>
  );
}
