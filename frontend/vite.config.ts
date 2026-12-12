import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

const vendorChunkRules: ReadonlyArray<readonly [string, (packageName: string) => boolean]> = [
  ['vendor-react', (name) => ['react', 'react-dom', 'react-router', 'react-router-dom', 'scheduler'].includes(name)],
  ['vendor-antd', (name) => name === 'antd' || name.startsWith('@ant-design/') || name.startsWith('rc-') || name.startsWith('@rc-component/')],
  ['vendor-charts', (name) => name === 'recharts' || name.startsWith('d3-') || name === 'victory-vendor'],
  ['vendor-data', (name) => name.startsWith('@tanstack/') || name === 'axios' || name === 'dayjs'],
];

function packageNameOf(moduleId: string): string | undefined {
  const marker = '/node_modules/';
  const index = moduleId.lastIndexOf(marker);
  if (index < 0) {
    return undefined;
  }
  const segments = moduleId.slice(index + marker.length).split('/');
  return segments[0].startsWith('@') ? `${segments[0]}/${segments[1]}` : segments[0];
}

function vendorChunk(moduleId: string): string | undefined {
  const packageName = packageNameOf(moduleId);
  return packageName ? vendorChunkRules.find(([, matches]) => matches(packageName))?.[0] : undefined;
}

export default defineConfig({
  plugins: [react()],
  build: {
    rollupOptions: {
      output: {
        manualChunks: vendorChunk,
      },
    },
  },
  server: {
    port: 3000,
    proxy: {
      '/api': {
        target: 'http://localhost:5000',
        changeOrigin: true,
      },
    },
  },
});
