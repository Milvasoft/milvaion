import { defineConfig } from 'vitest/config'

// Separate from vite.config.js: the tests cover plain modules and need none of its plugins.
export default defineConfig({
  test: {
    include: ['src/**/*.test.js'],
    environment: 'node',
    // Modules that format text for the user read it from i18next; start it in English.
    setupFiles: ['src/i18n/testSetup.js'],
  },
})
