import { defineConfig } from 'vitest/config'

// Separate from vite.config.js: the tests cover plain modules and need none of its plugins.
export default defineConfig({
  test: {
    include: ['src/**/*.test.js'],
    environment: 'node',
  },
})
