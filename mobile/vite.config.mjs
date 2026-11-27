// Browser preview of the app (React Native Web). Not the production target — the real app is the Android build.
import {defineConfig} from 'vite';
import react from '@vitejs/plugin-react';
import path from 'node:path';

const extensions = ['.web.tsx', '.web.ts', '.web.jsx', '.web.js', '.tsx', '.ts', '.jsx', '.js', '.json'];

export default defineConfig({
  root: path.resolve(__dirname, 'web'),
  plugins: [react()],
  define: {
    __DEV__: JSON.stringify(true),
    global: 'globalThis',
    'process.env.NODE_ENV': JSON.stringify('development'),
    'process.env.EXPO_OS': JSON.stringify('web'),
  },
  resolve: {
    extensions,
    alias: {
      'react-native': 'react-native-web',
      'react-native-keychain': path.resolve(__dirname, 'web/shims/keychain.ts'),
    },
  },
  optimizeDeps: {
    esbuildOptions: {resolveExtensions: extensions, loader: {'.js': 'jsx'}},
  },
  server: {port: 5173, fs: {allow: [path.resolve(__dirname)]}},
});
