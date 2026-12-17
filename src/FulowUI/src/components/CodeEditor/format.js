/**
 * Formatting of code editor text. Prettier and its plugins are dynamic imports, so they are downloaded only when someone
 * formats. JSON is formatted without Prettier.
 */

/** The kinds that can be formatted. */
export const FORMATTABLE = ['json', 'javascript', 'typescript', 'html', 'css', 'yaml', 'markdown']

export const canFormat = (kind) => FORMATTABLE.includes(kind)

async function prettierFor(kind) {
  const [prettier, estree] = await Promise.all([import('prettier/standalone'), import('prettier/plugins/estree')])

  switch (kind) {
    case 'javascript': return { prettier, parser: 'babel', plugins: [estree, await import('prettier/plugins/babel')] }
    case 'typescript': return { prettier, parser: 'typescript', plugins: [estree, await import('prettier/plugins/typescript')] }
    case 'html': {
      // A page's <script> and <style> are formatted with it.
      const [html, babel, postcss] = await Promise.all([import('prettier/plugins/html'), import('prettier/plugins/babel'), import('prettier/plugins/postcss')])

      return { prettier, parser: 'html', plugins: [estree, html, babel, postcss] }
    }
    case 'css': return { prettier, parser: 'css', plugins: [await import('prettier/plugins/postcss')] }
    case 'yaml': return { prettier, parser: 'yaml', plugins: [await import('prettier/plugins/yaml')] }
    case 'markdown': return { prettier, parser: 'markdown', plugins: [await import('prettier/plugins/markdown')] }
    default: return null
  }
}

/**
 * The text formatted for its kind. Rejects with the parser's message when the text does not parse, so the editor can
 * say where.
 */
export async function formatCode(text, kind) {
  if (!text?.trim()) return text

  if (kind === 'json') return JSON.stringify(JSON.parse(text), null, 2)

  const setup = await prettierFor(kind)

  if (!setup) return text

  const formatted = await setup.prettier.format(text, { parser: setup.parser, plugins: setup.plugins, printWidth: 100 })

  return formatted
}
