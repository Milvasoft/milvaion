import { describe, it, expect } from 'vitest'
import { readdirSync, readFileSync } from 'node:fs'
import { join, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'
import { LANGUAGES, DEFAULT_LANGUAGE, matchLanguage } from './languages'

/*
 * English is the source. Every other language has to have exactly its keys: nothing missing, nothing extra,
 * with the same placeholders. Plural keys are the one exception, as languages have different plural forms:
 * a plural key ("count_one", "count_other" in English) must have exactly the forms its language uses,
 * which Intl.PluralRules reports (one/other in Turkish, only other in Japanese and Chinese).
 */
const root = join(dirname(fileURLToPath(import.meta.url)), 'locales')
const PLURAL_SUFFIX = /_(zero|one|two|few|many|other)$/

const readLocale = (code) => Object.fromEntries(
  readdirSync(join(root, code)).filter(f => f.endsWith('.json')).sort()
    .map(f => [f.replace(/\.json$/, ''), JSON.parse(readFileSync(join(root, code, f), 'utf8'))])
)

function flatten(obj, prefix = '', out = {}) {
  for (const [key, value] of Object.entries(obj)) {
    const path = prefix ? `${prefix}.${key}` : key
    if (value && typeof value === 'object' && !Array.isArray(value)) flatten(value, path, out)
    else out[path] = value
  }
  return out
}

/** Splits flat keys into plain keys and plural groups (base key -> forms). */
function group(flat, knownPluralBases = new Set()) {
  const plain = {}
  const plurals = {}

  for (const [key, value] of Object.entries(flat)) {
    const match = PLURAL_SUFFIX.exec(key)
    const base = match ? key.slice(0, match.index) : null

    const hasSibling = match && Object.keys(flat).some(k => k !== key && k.startsWith(`${base}_`) && PLURAL_SUFFIX.test(k))

    if (match && (hasSibling || knownPluralBases.has(base))) {
      plurals[base] = { ...plurals[base], [match[1]]: value }
    } else {
      plain[key] = value
    }
  }

  return { plain, plurals }
}

const placeholders = (text) => [...String(text).matchAll(/\{\{\s*([\w.]+)\s*(?:,[^}]*)?\}\}|<(\/?\w+)\s*\/?>/g)]
  .map(m => m[1] ?? `<${m[2]}>`).sort()

const pluralPlaceholders = (forms) => [...new Set(Object.values(forms).flatMap(placeholders))].sort()

const english = readLocale(DEFAULT_LANGUAGE)
const others = LANGUAGES.filter(l => l.code !== DEFAULT_LANGUAGE)

describe('locale files', () => {
  it('English has at least the common namespace', () => {
    expect(Object.keys(english)).toContain('common')
  })

  for (const { code, intl } of others) {
    describe(code, () => {
      const locale = readLocale(code)
      const categories = new Intl.PluralRules(intl).resolvedOptions().pluralCategories.slice().sort()

      it('has the same namespaces as English', () => {
        expect(Object.keys(locale)).toEqual(Object.keys(english))
      })

      for (const ns of Object.keys(english)) {
        it(`${ns}: same keys and placeholders as English`, () => {
          const source = group(flatten(english[ns]))
          const target = group(flatten(locale[ns] ?? {}), new Set(Object.keys(source.plurals)))
          const problems = []

          for (const key of Object.keys(source.plain)) {
            if (!(key in target.plain)) { problems.push(`missing ${key}`); continue }
            if (typeof target.plain[key] !== 'string' || !target.plain[key].trim()) problems.push(`empty ${key}`)
            else if (placeholders(source.plain[key]).join() !== placeholders(target.plain[key]).join())
              problems.push(`placeholders differ in ${key}: ${placeholders(source.plain[key])} vs ${placeholders(target.plain[key])}`)
          }
          for (const key of Object.keys(target.plain)) if (!(key in source.plain)) problems.push(`extra ${key}`)

          for (const [base, forms] of Object.entries(source.plurals)) {
            const have = target.plurals[base]
            if (!have) { problems.push(`missing plural ${base}`); continue }
            const got = Object.keys(have).sort()
            if (got.join() !== categories.join()) problems.push(`plural ${base} has ${got} but ${code} needs ${categories}`)
            if (pluralPlaceholders(forms).join() !== pluralPlaceholders(have).join())
              problems.push(`placeholders differ in plural ${base}`)
          }
          for (const base of Object.keys(target.plurals)) if (!(base in source.plurals)) problems.push(`extra plural ${base}`)

          expect(problems).toEqual([])
        })
      }
    })
  }

  it('English plural keys have the forms English needs', () => {
    const categories = new Intl.PluralRules('en-US').resolvedOptions().pluralCategories.slice().sort()
    const problems = []
    for (const [ns, data] of Object.entries(english)) {
      for (const [base, forms] of Object.entries(group(flatten(data)).plurals)) {
        if (Object.keys(forms).sort().join() !== categories.join()) problems.push(`${ns}:${base}`)
      }
    }
    expect(problems).toEqual([])
  })
})

describe('matchLanguage', () => {
  it('maps browser and API tags to the panel languages', () => {
    expect(matchLanguage('tr')).toBe('tr')
    expect(matchLanguage('tr-TR')).toBe('tr')
    expect(matchLanguage('ja-JP')).toBe('ja')
    expect(matchLanguage('zh-Hans-CN')).toBe('zh-CN')
    expect(matchLanguage('zh-TW')).toBe('zh-CN')
    expect(matchLanguage('fr-CA')).toBe('fr')
    expect(matchLanguage('en-GB')).toBe('en')
    expect(matchLanguage('de-DE')).toBeNull()
    expect(matchLanguage('')).toBeNull()
  })
})
