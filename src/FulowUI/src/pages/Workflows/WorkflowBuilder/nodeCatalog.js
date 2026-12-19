import { t } from '../../../i18n'
import { TRANSFORM_NODE_TYPE } from './transform'
import { KV_NODE_TYPE } from './kvNode'
import { FILE_DATA_NODE_TYPE, defaultReadConfig, defaultWriteConfig } from './fileDataNode'
import { KNOWLEDGE_NODE_TYPE } from './knowledgeNode'

/**
 * Every kind of node the builder can add. The palette and the step panel both read this, so a
 * new node type is described in one place.
 *
 * The descriptions say what the engine really does: a condition runs no job and only picks a
 * port, a merge runs nothing and waits.
 *
 * The texts are read in the language in use when they are shown (`label`, `category`,
 * `description` and `defaultName` are getters). `keywords` stay English and are searched together
 * with the translated texts. `keyBase` is the English default name new keys are made from, so
 * that keys stay readable in every language.
 */
const node = (id, value, categoryId, className, icon, keywords, keyBase) => ({
  id,
  value,
  categoryId,
  className,
  icon,
  keywords,
  keyBase,
  get category() { return t(`builder:catalog.categories.${categoryId}`) },
  get label() { return t(`builder:catalog.nodes.${id}.label`) },
  get description() { return t(`builder:catalog.nodes.${id}.description`) },
  // A Task starts without a name: it takes the name of its job.
  get defaultName() { return keyBase ? t(`builder:catalog.nodes.${id}.label`) : '' },
})

/**
 * A node whose texts live in their own namespace (`<ns>:catalog.label`, `.description`). `extra`
 * marks a variant of a type, such as an inline Task: the palette offers it, the type buttons of
 * the step panel do not.
 */
const ownNode = (ns, id, value, categoryId, className, icon, keywords, keyBase, extra = {}) => Object.defineProperties(
  { ...node(id, value, categoryId, className, icon, keywords, keyBase), ...extra },
  {
    category: { get: () => t(`builder:catalog.categories.${categoryId}`), enumerable: true },
    label: { get: () => t(`${ns}:${extra.catalogKey ?? 'catalog'}.label`), enumerable: true },
    description: { get: () => t(`${ns}:${extra.catalogKey ?? 'catalog'}.description`), enumerable: true },
    defaultName: { get: () => (keyBase ? t(`${ns}:${extra.catalogKey ?? 'catalog'}.label`) : ''), enumerable: true },
  })

export const nodeCatalog = [
  node('task', 0, 'actions', 'step', 'work', 'job step run execute worker existing', ''),
  // A Task that picks its worker and job type itself; the server makes the job behind it.
  ownNode('inlineTasks', 'inlineTask', 0, 'actions', 'step', 'bolt', 'inline task new job worker type define without job', '', { inline: true }),
  // A ready inline Task: the Script worker's ScriptJob, in JavaScript; the step's panel changes the language.
  ownNode('inlineTasks', 'code', 0, 'actions', 'step', 'code', 'code script function run javascript js node nodejs typescript ts bun deno python py go golang rust csharp c# dotnet java groovy ruby php perl lua r julia elixir powershell nushell bash shell sh ansible playbook', 'Code', {
    inline: true,
    catalogKey: 'codeCatalog',
    preset: {
      jobType: 'ScriptJob',
      input: {
        Language: 'Node',
        Code: "// What a line starting with ::fulow-output:: holds becomes the step's result.\nconst total = [1, 2, 3].reduce((sum, n) => sum + n, 0)\n\nconsole.log('::fulow-output::' + JSON.stringify({ total }))\n",
      },
    },
  }),
  // A ready inline Task: the HTTP worker's WebScrapeJob with a starting input.
  ownNode('webScrape', 'webScrape', 0, 'actions', 'step', 'travel_explore', 'scrape scraping web page website crawl html css selector extract browser price product list', 'Web scrape', {
    inline: true,
    preset: { jobType: 'WebScrapeJob', input: { Url: 'https://example.com', Render: 'Auto', Fields: { title: 'h1' }, IncludeMetadata: true } },
  }),
  // A ready inline Task: the SQL worker's SqlExecutionJob. The worker owns the connections; the step names one.
  ownNode('inlineTasks', 'sqlQuery', 0, 'actions', 'step', 'database', 'sql database db postgres postgresql mssql sql server mysql query insert update delete select write table row', 'Database', {
    inline: true,
    catalogKey: 'sqlCatalog',
    preset: { jobType: 'SqlExecutionJob', input: { ConnectionName: '', Query: 'INSERT INTO orders (id, total) VALUES (@Id, @Total)', Parameters: { Id: '{{ input.id }}', Total: '{{ input.total }}' }, QueryType: 'NonQuery', UseTransaction: false } },
  }),
  node('subWorkflow', 8, 'actions', 'subworkflow', 'account_tree', 'child nested call workflow reuse run another', 'Sub-workflow'),
  node('forEach', 7, 'actions', 'foreach', 'repeat', 'loop each list items map batch iterate parallel workflow', 'For each'),
  // A ForEach that runs the steps inside its box for every item, instead of another workflow.
  ownNode('builder', 'forEachSteps', 7, 'actions', 'foreach', 'repeat_on', 'loop each list items map batch iterate parallel steps inside body box group inline', 'For each', {
    variant: true,
    catalogKey: 'catalog.nodes.forEachSteps',
    config: () => ({ items: '', concurrency: 5, body: {} }),
  }),
  // Runs the steps inside its box; when one fails, its error port (the catch branch) is taken.
  node('tryCatch', 60, 'flowControl', 'trycatch', 'shield', 'try catch error handle handling fallback recover exception group box failure', 'Try catch'),
  node('agent', 9, 'actions', 'agent', 'smart_toy', 'ai llm model assistant tools gpt claude agentic mcp', 'Agent'),
  ownNode('knowledge', 'knowledge', KNOWLEDGE_NODE_TYPE, 'actions', 'knowledge', 'menu_book', 'knowledge base rag vector embedding search semantic document retrieve context ai memory', 'Knowledge base'),
  node('condition', 1, 'flowControl', 'condition', 'alt_route', 'if else branch rule true false', 'Condition'),
  node('switch', 3, 'flowControl', 'switch', 'call_split', 'case branch route cases else if', 'Switch'),
  node('merge', 2, 'flowControl', 'merge', 'call_merge', 'join wait parallel branches', 'Merge'),
  node('delay', 4, 'flowControl', 'delay', 'hourglass_empty', 'wait sleep until time date pause', 'Delay'),
  node('waitForEvent', 5, 'flowControl', 'event', 'notifications_active', 'event webhook signal callback external wait message', 'Wait for event'),
  node('approval', 6, 'flowControl', 'approval', 'how_to_reg', 'approve reject human review sign off manager form decision', 'Approval'),
  ownNode('transform', 'transform', TRANSFORM_NODE_TYPE, 'flowControl', 'transform', 'data_object', 'transform jsonata map filter aggregate reshape convert group sum json data', 'Transform'),
  ownNode('kv', 'kvStore', KV_NODE_TYPE, 'actions', 'kv', 'database', 'kv key value store state watermark counter increment cache remember', 'KV store'),
  // One node type, offered in the palette as two cards that start as a read or a write. The type
  // itself is what the step panel and the cards show; the palette lists only the two cards.
  ownNode('fileData', 'fileData', FILE_DATA_NODE_TYPE, 'actions', 'filedata', 'table_view', 'file csv excel xlsx json spreadsheet table rows', 'File', { hidden: true }),
  ownNode('fileData', 'fileRead', FILE_DATA_NODE_TYPE, 'actions', 'filedata', 'upload_file', 'read file csv excel xlsx json spreadsheet table rows parse import open sheet', 'Read file', { variant: true, catalogKey: 'catalog.read', config: defaultReadConfig }),
  ownNode('fileData', 'fileWrite', FILE_DATA_NODE_TYPE, 'actions', 'filedata', 'save', 'write file csv excel xlsx json spreadsheet export report save create table rows', 'Write file', { variant: true, catalogKey: 'catalog.write', config: defaultWriteConfig }),
]

export const nodeTypeOf = (nodeType) => nodeCatalog.find(type => type.value === nodeType && !type.inline && !type.variant) ?? nodeCatalog[0]

/** The types the step panel offers to switch to: variants such as an inline Task are a setting of their type. */
export const switchableTypes = () => nodeCatalog.filter(type => !type.inline && !type.variant)

/** The cards the palettes offer: a type shown only through its variants is left out. */
export const paletteTypes = () => nodeCatalog.filter(type => !type.hidden)
