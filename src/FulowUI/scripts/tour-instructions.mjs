/*
 * Writes what the model is told before every step of a guided tour: Klavoz's rules, what Fulow is and the app's map
 * (klavoz.config.json, klavoz.map.json). The API embeds the file. Run after the map, the description or the Klavoz
 * version changed: npm run klavoz:sync. With --check it only says whether the file is up to date.
 */
import { readFileSync, writeFileSync } from 'node:fs'
import { parsePlaces, tourInstructions } from '@klavoz/protocol'

const at = (path) => new URL(path, import.meta.url)
const read = (path) => readFileSync(at(path), 'utf8')
const target = '../../Fulow.Application/Features/Ai/Assistant/tour-instructions.txt'

const { app } = JSON.parse(read('../klavoz.config.json'))
const places = parsePlaces(JSON.parse(read('../klavoz.map.json')))
// The whole map, whatever the goal: the text stays the same from step to step, so the provider's prompt cache keeps it.
const text = `${tourInstructions({ app, places }, '', Infinity)}\n`

if (process.argv.includes('--check')) {
  let current = ''
  try { current = read(target).replace(/\r\n/g, '\n') } catch { /* not written yet */ }
  if (current !== text) {
    console.error('tour-instructions.txt is out of date: run "npm run klavoz:sync"')
    process.exit(1)
  }
  console.log('tour-instructions.txt is up to date')
} else {
  writeFileSync(at(target), text)
  console.log(`tour-instructions.txt written: ${places.length} places, ${text.length} characters`)
}
