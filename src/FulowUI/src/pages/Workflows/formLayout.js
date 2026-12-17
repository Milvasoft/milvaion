/**
 * Helpers for the layout of a form trigger: steps, sections in a step, fields in a section. The shape is the one the
 * API keeps: `{ steps: [{ title, description, sections: [{ title, description, columns, fields: [{ name, span,
 * control, accept, maxSizeMb, showWhen: { field, op, value } }] }] }] }`.
 */

export const MAX_STEPS = 10
export const MAX_COLUMNS = 4
export const MAX_FILE_MB = 100
export const CONDITION_OPS = ['equals', 'notEquals', 'filled', 'empty']

/** A new section with the given fields. */
export const newSection = (names = [], columns = 1) => ({ title: '', description: '', columns, fields: names.map(name => ({ name, span: 1 })) })

/** A new step with one section. */
export const newStep = (names = []) => ({ title: '', description: '', sections: [newSection(names)] })

/** A layout with every field in one section, as the form looks without one. */
export const layoutFromFields = (names) => ({ steps: [newStep(names)] })

/** The names a layout places. */
export function placedNames(layout) {
  return (layout?.steps ?? []).flatMap(s => (s.sections ?? []).flatMap(section => (section.fields ?? []).map(f => f.name)))
}

/** Fields of the schema the layout does not place, in the schema's order; the form shows them at the end. */
export function unplacedFields(layout, names) {
  const placed = new Set(placedNames(layout))

  return names.filter(name => !placed.has(name))
}

const clone = (layout) => JSON.parse(JSON.stringify(layout ?? { steps: [] }))

/** Changes one step, section or field: `path` is `[step]`, `[step, section]` or `[step, section, field]`. */
export function update(layout, path, changes) {
  const next = clone(layout)
  const [s, sec, f] = path
  const step = next.steps[s]

  if (path.length === 1) Object.assign(step, changes)
  else if (path.length === 2) {
    Object.assign(step.sections[sec], changes)

    // Fields cannot span more columns than the section has.
    const columns = step.sections[sec].columns

    for (const field of step.sections[sec].fields) field.span = Math.min(field.span ?? 1, columns)
  } else Object.assign(step.sections[sec].fields[f], changes)

  return next
}

/** Removes a step, a section or a field. A removed field becomes unplaced; conditions on it are dropped. */
export function remove(layout, path) {
  const next = clone(layout)
  const [s, sec, f] = path

  if (path.length === 1) next.steps.splice(s, 1)
  else if (path.length === 2) next.steps[s].sections.splice(sec, 1)
  else next.steps[s].sections[sec].fields.splice(f, 1)

  return dropDanglingConditions(next)
}

/** Moves a step or a section one place up (-1) or down (+1). */
export function shift(layout, path, by) {
  const next = clone(layout)
  const [s, sec] = path
  const list = path.length === 1 ? next.steps : next.steps[s].sections
  const from = path.length === 1 ? s : sec
  const to = from + by

  if (to < 0 || to >= list.length) return layout

  const [item] = list.splice(from, 1)

  list.splice(to, 0, item)

  return next
}

/**
 * Puts a field in a section at an index: a placed field (`from` is its path) moves, an unplaced one (`from` is its
 * name) is added.
 */
export function placeField(layout, from, to) {
  const next = clone(layout)
  const [ts, tsec] = to
  let index = to[2]
  let entry

  if (typeof from === 'string') {
    entry = { name: from, span: 1 }
  } else {
    const [fs, fsec, ff] = from

    entry = next.steps[fs].sections[fsec].fields.splice(ff, 1)[0]

    // Later in the same section: the index moved up by one when the field was taken out.
    if (fs === ts && fsec === tsec && ff < index) index -= 1
  }

  const target = next.steps[ts].sections[tsec]

  entry.span = Math.min(entry.span ?? 1, target.columns ?? 1)
  target.fields.splice(Math.max(0, Math.min(index ?? target.fields.length, target.fields.length)), 0, entry)

  return next
}

/** Drops conditions that name a field the layout no longer places. */
function dropDanglingConditions(layout) {
  const placed = new Set(placedNames(layout))

  for (const step of layout.steps) {
    for (const section of step.sections) {
      for (const field of section.fields) {
        if (field.showWhen && !placed.has(field.showWhen.field)) delete field.showWhen
      }
    }
  }

  return layout
}

const text = (value) => (typeof value === 'string' ? value.trim() : '')

/**
 * The layout as the API takes it: empty texts left out, numbers checked, conditions on fields that are not placed
 * dropped. Null when it has no steps. `{ error }` names the first problem as a key of workflows:formDesigner.errors.
 */
export function cleanLayout(layout) {
  if (!layout?.steps?.length) return { value: null }
  if (layout.steps.length > MAX_STEPS) return { error: 'tooManySteps', values: { max: MAX_STEPS } }

  const placed = new Set(placedNames(layout))
  const steps = []

  for (const step of layout.steps) {
    if (!step.sections?.length) return { error: 'emptyStep' }

    const sections = []

    for (const section of step.sections) {
      const columns = Number(section.columns) || 1

      if (columns < 1 || columns > MAX_COLUMNS) return { error: 'columns', values: { max: MAX_COLUMNS } }

      const fields = []

      for (const field of section.fields ?? []) {
        const entry = { name: field.name, span: Math.min(Math.max(Number(field.span) || 1, 1), columns) }

        if (field.control === 'file') {
          entry.control = 'file'

          const accept = text(field.accept)

          if (accept) entry.accept = accept

          if (field.maxSizeMb !== '' && field.maxSizeMb !== undefined && field.maxSizeMb !== null) {
            const size = Number(field.maxSizeMb)

            if (!Number.isInteger(size) || size < 1 || size > MAX_FILE_MB) return { error: 'fileSize', values: { field: field.name, max: MAX_FILE_MB } }

            entry.maxSizeMb = size
          }
        }

        const condition = field.showWhen

        if (condition?.field && placed.has(condition.field) && condition.field !== field.name) {
          const op = CONDITION_OPS.includes(condition.op) ? condition.op : 'equals'

          entry.showWhen = { field: condition.field, op }

          if (op === 'equals' || op === 'notEquals') entry.showWhen.value = condition.value ?? ''
        }

        fields.push(entry)
      }

      const cleaned = { columns, fields }

      if (text(section.title)) cleaned.title = text(section.title)
      if (text(section.description)) cleaned.description = text(section.description)

      sections.push(cleaned)
    }

    const cleaned = { sections }

    if (text(step.title)) cleaned.title = text(step.title)
    if (text(step.description)) cleaned.description = text(step.description)

    steps.push(cleaned)
  }

  return { value: { steps } }
}

/** A few words on a layout for the settings: steps, sections and how many fields are placed. */
export function layoutSummary(layout) {
  const steps = layout?.steps?.length ?? 0
  const sections = (layout?.steps ?? []).reduce((n, s) => n + (s.sections?.length ?? 0), 0)

  return { steps, sections, fields: placedNames(layout).length }
}
