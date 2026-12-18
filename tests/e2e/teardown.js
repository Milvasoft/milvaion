import { stop } from './stack.js'

// E2E_KEEP=1 leaves the stack up, to look at it after a failure.
export default () => { if (!process.env.E2E_KEEP) stop() }
