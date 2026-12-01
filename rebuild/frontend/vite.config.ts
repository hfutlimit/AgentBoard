import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

export default defineConfig({
  plugins: [vue()],
  server: {
    host: '127.0.0.1',
    port: 5178,
    strictPort: true,
    proxy: {
      '/api': 'http://127.0.0.1:5128',
      '/hubs': { target: 'http://127.0.0.1:5128', ws: true }
    }
  }
})
