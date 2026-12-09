import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  base: './',
  plugins: [vue()],
  build: { chunkSizeWarningLimit: 800 },
  test: { environment: 'node' },
})
