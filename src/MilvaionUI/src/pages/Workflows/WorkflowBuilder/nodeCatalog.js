import { t } from '../../../i18n'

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

export const nodeCatalog = [
  node('task', 0, 'actions', 'step', 'work', 'job step run execute worker', ''),
  node('subWorkflow', 8, 'actions', 'subworkflow', 'account_tree', 'child nested call workflow reuse run another', 'Sub-workflow'),
  node('forEach', 7, 'actions', 'foreach', 'repeat', 'loop each list items map batch iterate parallel workflow', 'For each'),
  node('agent', 9, 'actions', 'agent', 'smart_toy', 'ai llm model assistant tools gpt claude agentic mcp', 'Agent'),
  node('condition', 1, 'flowControl', 'condition', 'alt_route', 'if else branch rule true false', 'Condition'),
  node('switch', 3, 'flowControl', 'switch', 'call_split', 'case branch route cases else if', 'Switch'),
  node('merge', 2, 'flowControl', 'merge', 'call_merge', 'join wait parallel branches', 'Merge'),
  node('delay', 4, 'flowControl', 'delay', 'hourglass_empty', 'wait sleep until time date pause', 'Delay'),
  node('waitForEvent', 5, 'flowControl', 'event', 'notifications_active', 'event webhook signal callback external wait message', 'Wait for event'),
  node('approval', 6, 'flowControl', 'approval', 'how_to_reg', 'approve reject human review sign off manager form decision', 'Approval'),
]

export const nodeTypeOf = (nodeType) => nodeCatalog.find(type => type.value === nodeType) ?? nodeCatalog[0]
