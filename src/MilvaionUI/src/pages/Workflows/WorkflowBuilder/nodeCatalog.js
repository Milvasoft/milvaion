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
    icon: 'work',
    label: 'Task',
    description: 'Runs a scheduled job.',
    keywords: 'job step run execute worker',
    defaultName: '',
  },
  {
    value: 1,
    category: 'Flow control',
    icon: 'alt_route',
    label: 'Condition',
    description: 'Runs no job. Checks the steps feeding into it and sends the flow out of its true or false port.',
    keywords: 'if else branch rule true false',
    defaultName: 'Condition',
  },
  {
    value: 2,
    category: 'Flow control',
    icon: 'call_merge',
    label: 'Merge',
    description: 'Runs no job. Waits for every incoming branch to finish, then continues as one.',
    keywords: 'join wait parallel branches',
    defaultName: 'Merge',
  },
]
