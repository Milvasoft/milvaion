/**
 * Every kind of node the builder can add. The palette and the step panel both read this, so a
 * new node type is described in one place.
 *
 * The descriptions say what the engine really does: a condition runs no job and only picks a
 * port, a merge runs nothing and waits.
 */
export const nodeCatalog = [
  {
    value: 0,
    category: 'Actions',
    className: 'step',
    icon: 'work',
    label: 'Task',
    description: 'Runs a scheduled job.',
    keywords: 'job step run execute worker',
    defaultName: '',
  },
  {
    value: 8,
    category: 'Actions',
    className: 'subworkflow',
    icon: 'account_tree',
    label: 'Sub-workflow',
    description: 'Runs another workflow of the project with an input, and goes on through success or error when that run ends.',
    keywords: 'child nested call workflow reuse run another',
    defaultName: 'Sub-workflow',
  },
  {
    value: 7,
    category: 'Actions',
    className: 'foreach',
    icon: 'repeat',
    label: 'For each',
    description: 'Runs another workflow once for every item of a list, some at a time; goes on through done, or error when an item failed.',
    keywords: 'loop each list items map batch iterate parallel workflow',
    defaultName: 'For each',
  },
  {
    value: 1,
    category: 'Flow control',
    className: 'condition',
    icon: 'alt_route',
    label: 'Condition',
    description: 'Runs no job. Sends the flow out of its true or false port.',
    keywords: 'if else branch rule true false',
    defaultName: 'Condition',
  },
  {
    value: 3,
    category: 'Flow control',
    className: 'switch',
    icon: 'call_split',
    label: 'Switch',
    description: 'Runs no job. Sends the flow out of the port of the first case that is true, or default.',
    keywords: 'case branch route cases else if',
    defaultName: 'Switch',
  },
  {
    value: 2,
    category: 'Flow control',
    className: 'merge',
    icon: 'call_merge',
    label: 'Merge',
    description: 'Runs no job. Joins branches: waits for all of them, for any, or for a number of them.',
    keywords: 'join wait parallel branches',
    defaultName: 'Merge',
  },
  {
    value: 4,
    category: 'Flow control',
    className: 'delay',
    icon: 'hourglass_empty',
    label: 'Delay',
    description: 'Runs no job. Waits for a number of seconds or until a date.',
    keywords: 'wait sleep until time date pause',
    defaultName: 'Delay',
  },
  {
    value: 5,
    category: 'Flow control',
    className: 'event',
    icon: 'notifications_active',
    label: 'Wait for event',
    description: 'Runs no job. Waits for an event sent to the API, then goes on through received, or through timeout.',
    keywords: 'event webhook signal callback external wait message',
    defaultName: 'Wait for event',
  },
  {
    value: 6,
    category: 'Flow control',
    className: 'approval',
    icon: 'how_to_reg',
    label: 'Approval',
    description: 'Runs no job. Asks people to approve or reject, in Milvaion or through notification channels; goes on through approved, rejected or timeout.',
    keywords: 'approve reject human review sign off manager form decision',
    defaultName: 'Approval',
  },
]

export const nodeTypeOf = (nodeType) => nodeCatalog.find(t => t.value === nodeType) ?? nodeCatalog[0]
