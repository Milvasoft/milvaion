import { describe, expect, it } from 'vitest'
import { cleanLayout, layoutFromFields, placeField, remove, shift, unplacedFields, update } from './formLayout'

describe('formLayout', () => {
  it('starts with every field in one section', () => {
    const layout = layoutFromFields(['a', 'b'])

    expect(layout.steps).toHaveLength(1)
    expect(layout.steps[0].sections[0].fields.map(f => f.name)).toEqual(['a', 'b'])
    expect(unplacedFields(layout, ['a', 'b', 'c'])).toEqual(['c'])
  })

  it('moves a field later in the same section', () => {
    const layout = layoutFromFields(['a', 'b', 'c'])
    const moved = placeField(layout, [0, 0, 0], [0, 0, 3])

    expect(moved.steps[0].sections[0].fields.map(f => f.name)).toEqual(['b', 'c', 'a'])
  })

  it('adds an unplaced field and fits its width to the section', () => {
    let layout = layoutFromFields(['a'])
    layout = update(layout, [0, 0], { columns: 2 })
    layout = placeField(layout, 'b', [0, 0, 0])

    expect(layout.steps[0].sections[0].fields.map(f => f.name)).toEqual(['b', 'a'])

    layout = update(layout, [0, 0, 0], { span: 2 })
    layout = update(layout, [0, 0], { columns: 1 })

    expect(layout.steps[0].sections[0].fields[0].span).toBe(1)
  })

  it('drops conditions on a removed field', () => {
    let layout = layoutFromFields(['kind', 'company'])
    layout = update(layout, [0, 0, 1], { showWhen: { field: 'kind', op: 'equals', value: 'business' } })
    layout = remove(layout, [0, 0, 0])

    expect(layout.steps[0].sections[0].fields[0].showWhen).toBeUndefined()
  })

  it('reorders steps', () => {
    let layout = layoutFromFields(['a'])
    layout = { steps: [...layout.steps, { title: 'Two', sections: [{ columns: 1, fields: [] }] }] }

    expect(shift(layout, [1], -1).steps[0].title).toBe('Two')
    expect(shift(layout, [0], -1)).toBe(layout)
  })

  it('cleans the layout as the API takes it', () => {
    const layout = {
      steps: [{
        title: ' Contact ',
        description: '',
        sections: [{
          title: '',
          columns: 2,
          fields: [
            { name: 'kind', span: 3 },
            { name: 'cv', control: 'file', accept: ' .pdf ', maxSizeMb: 5 },
            { name: 'company', showWhen: { field: 'kind', op: 'notEquals', value: 'person' } },
            { name: 'note', showWhen: { field: 'gone', op: 'equals', value: 'x' } },
            { name: 'extra', showWhen: { field: 'kind', op: 'filled', value: 'ignored' } },
          ],
        }],
      }],
    }

    expect(cleanLayout(layout)).toEqual({
      value: {
        steps: [{
          title: 'Contact',
          sections: [{
            columns: 2,
            fields: [
              { name: 'kind', span: 2 },
              { name: 'cv', span: 1, control: 'file', accept: '.pdf', maxSizeMb: 5 },
              { name: 'company', span: 1, showWhen: { field: 'kind', op: 'notEquals', value: 'person' } },
              { name: 'note', span: 1 },
              { name: 'extra', span: 1, showWhen: { field: 'kind', op: 'filled' } },
            ],
          }],
        }],
      },
    })
  })

  it('refuses a file size out of range and an empty step', () => {
    expect(cleanLayout({ steps: [{ sections: [{ columns: 1, fields: [{ name: 'f', control: 'file', maxSizeMb: 500 }] }] }] }).error).toBe('fileSize')
    expect(cleanLayout({ steps: [{ sections: [] }] }).error).toBe('emptyStep')
    expect(cleanLayout(null)).toEqual({ value: null })
  })
})
