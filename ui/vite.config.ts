import { defineConfig } from 'vite';
import preact from '@preact/preset-vite';

// WebView2가 https://app.local/ 가상 호스트로 dist 폴더를 읽는다 → 상대 경로
export default defineConfig({
  base: './',
  plugins: [preact()],
  build: { outDir: 'dist', emptyOutDir: true, sourcemap: false, target: 'es2020' },
});
