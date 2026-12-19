/**
 * Language support for the code editor, one dynamic import per language so each lands in its own chunk and is only
 * downloaded when a field of that kind is shown.
 */

const SQL_DIALECTS = {
  postgresql: 'PostgreSQL',
  postgres: 'PostgreSQL',
  npgsql: 'PostgreSQL',
  mysql: 'MySQL',
  mariadb: 'MariaSQL',
  mssql: 'MSSQL',
  sqlserver: 'MSSQL',
  sqlite: 'SQLite',
  oracle: 'PLSQL',
  plsql: 'PLSQL',
  cassandra: 'Cassandra',
}

/**
 * @param {string} kind editor kind (see EDITOR_KINDS in utils/editorHints.js)
 * @param {string} [dialect] SQL dialect, ignored for other kinds
 * @returns {Promise<import('@codemirror/state').Extension>}
 */
export async function loadLanguage(kind, dialect) {
  switch (kind) {
    case 'sql': {
      const mod = await import('@codemirror/lang-sql')
      const dialectName = SQL_DIALECTS[dialect]
      // sql() brings keyword completion for the dialect; uppercase keywords match how SQL is usually written.
      return mod.sql({ dialect: dialectName ? mod[dialectName] : mod.StandardSQL, upperCaseKeywords: true })
    }
    case 'json': {
      const mod = await import('@codemirror/lang-json')
      return mod.json()
    }
    case 'javascript': {
      const mod = await import('@codemirror/lang-javascript')
      return mod.javascript()
    }
    case 'markdown': {
      const mod = await import('@codemirror/lang-markdown')
      return mod.markdown()
    }
    case 'html': {
      const mod = await import('@codemirror/lang-html')
      return mod.html()
    }
    case 'typescript': {
      const mod = await import('@codemirror/lang-javascript')
      return mod.javascript({ typescript: true })
    }
    case 'yaml': {
      const mod = await import('@codemirror/lang-yaml')
      return mod.yaml()
    }
    case 'python': {
      const mod = await import('@codemirror/lang-python')
      return mod.python()
    }
    case 'xml': {
      const mod = await import('@codemirror/lang-xml')
      return mod.xml()
    }
    case 'css': {
      const mod = await import('@codemirror/lang-css')
      return mod.css()
    }
    case 'java': {
      const mod = await import('@codemirror/lang-java')
      return mod.java()
    }
    case 'go': {
      const mod = await import('@codemirror/lang-go')
      return mod.go()
    }
    case 'shell':
      return legacy(import('@codemirror/legacy-modes/mode/shell'), m => m.shell)
    case 'powershell':
      return legacy(import('@codemirror/legacy-modes/mode/powershell'), m => m.powerShell)
    case 'toml':
      return legacy(import('@codemirror/legacy-modes/mode/toml'), m => m.toml)
    case 'ini':
      return legacy(import('@codemirror/legacy-modes/mode/properties'), m => m.properties)
    case 'dockerfile':
      return legacy(import('@codemirror/legacy-modes/mode/dockerfile'), m => m.dockerFile)
    case 'csharp':
      return legacy(import('@codemirror/legacy-modes/mode/clike'), m => m.csharp)
    case 'php': {
      const mod = await import('@codemirror/lang-php')
      return mod.php()
    }
    case 'rust':
      return legacy(import('@codemirror/legacy-modes/mode/rust'), m => m.rust)
    case 'ruby':
      return legacy(import('@codemirror/legacy-modes/mode/ruby'), m => m.ruby)
    case 'elixir':
      return legacy(import('@codemirror/legacy-modes/mode/ruby'), m => m.ruby)
    case 'perl':
      return legacy(import('@codemirror/legacy-modes/mode/perl'), m => m.perl)
    case 'lua':
      return legacy(import('@codemirror/legacy-modes/mode/lua'), m => m.lua)
    case 'r':
      return legacy(import('@codemirror/legacy-modes/mode/r'), m => m.r)
    case 'julia':
      return legacy(import('@codemirror/legacy-modes/mode/julia'), m => m.julia)
    case 'groovy':
      return legacy(import('@codemirror/legacy-modes/mode/groovy'), m => m.groovy)
    default:
      return []
  }
}

/** A CodeMirror 5 mode, for languages that have no CodeMirror 6 package. */
async function legacy(modePromise, pick) {
  const [{ StreamLanguage }, mode] = await Promise.all([import('@codemirror/language'), modePromise])

  return StreamLanguage.define(pick(mode))
}

/**
 * The language of a script from its first line (a shebang such as #!/usr/bin/env python3), or null.
 * @param {string} text
 */
export function sniffLanguage(text) {
  const first = (text ?? '').split('\n', 1)[0]
  if (!first.startsWith('#!')) return null
  if (/python/.test(first)) return 'python'
  if (/pwsh|powershell/.test(first)) return 'powershell'
  if (/deno|bun/.test(first)) return 'typescript'
  if (/\bnode\b/.test(first)) return 'javascript'
  if (/\b(ba|z|k|da)?sh\b/.test(first)) return 'shell'

  return null
}
