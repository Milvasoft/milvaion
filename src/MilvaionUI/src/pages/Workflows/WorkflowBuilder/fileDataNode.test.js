import { describe, expect, it } from 'vitest'
import {
  FILE_DATA_NODE_TYPE, defaultReadConfig, defaultWriteConfig, fileDataExpression, fileDataProblem,
  fileDataSummary, fileOperationOf, isDelimiter, switchFileOperation,
} from './fileDataNode'
import { NODE_TYPE, defaultConfig, portsOf } from './workflowDoc'
import { nodeCatalog, nodeTypeOf, paletteTypes, switchableTypes } from './nodeCatalog'

describe('fileDataNode', () => {
  it('is one node type with success and error ports, offered as a read card and a write card', () => {
    expect(NODE_TYPE.fileData).toBe(FILE_DATA_NODE_TYPE)
    expect(nodeTypeOf(FILE_DATA_NODE_TYPE).id).toBe('fileData')
    expect(defaultConfig(FILE_DATA_NODE_TYPE)).toEqual(defaultReadConfig())
    expect(portsOf({ nodeType: FILE_DATA_NODE_TYPE })).toEqual(['success', 'error'])

    const cards = paletteTypes().filter(type => type.value === FILE_DATA_NODE_TYPE).map(type => type.id)

    expect(cards).toEqual(['fileRead', 'fileWrite'])
    expect(switchableTypes().filter(type => type.value === FILE_DATA_NODE_TYPE).map(type => type.id)).toEqual(['fileData'])
    expect(nodeCatalog.find(type => type.id === 'fileWrite').config()).toEqual(defaultWriteConfig())
  })

  it('finds what is missing for a read and a write', () => {
    expect(fileDataProblem(defaultReadConfig())?.key).toBe('file')
    expect(fileDataProblem({ ...defaultReadConfig(), file: '{{ steps.dl.result.ref }}' })).toBeNull()
    expect(fileDataProblem({ ...defaultReadConfig(), file: 'x', maxRows: 50000 })?.key).toBe('maxRows')
    expect(fileDataProblem({ ...defaultReadConfig(), file: 'x', maxRows: '{{ input.n }}' })).toBeNull()
    expect(fileDataProblem({ ...defaultReadConfig(), file: 'x', delimiter: ';;' })?.key).toBe('delimiter')
    expect(fileDataProblem(defaultWriteConfig())?.key).toBe('rows')
    expect(fileDataProblem({ ...defaultWriteConfig(), rows: '{{ steps.read.result.rows }}', format: 'pdf' })?.key).toBe('format')
    expect(fileDataProblem({ operation: 'copy' })?.key).toBe('operation')
  })

  it('accepts one character or tab as a separator', () => {
    expect(['', ',', ';', 'tab', '\t', '\\t'].every(isDelimiter)).toBe(true)
    expect(['"', ',,'].some(isDelimiter)).toBe(false)
  })

  it('switches the operation and summarises the card by file name', () => {
    expect(fileOperationOf({})).toBe('read')
    expect(switchFileOperation({ operation: 'read', file: 'f' }, 'write')).toEqual(defaultWriteConfig())
    expect(switchFileOperation(defaultWriteConfig(), 'read').operation).toBe('read')

    expect(fileDataSummary({ operation: 'read', file: 'milvaion://default/runs/0190f6b0-0000-7000-8000-000000000001/Sales%20May.xlsx' })).toBe('read Sales May.xlsx')
    expect(fileDataSummary({ operation: 'write', rows: '{{ x }}', fileName: 'report.csv' })).toBe('write report.csv')
    expect(fileDataSummary(defaultReadConfig())).toBeNull()

    expect(fileDataExpression('orders', 'read')).toBe('{{ steps.orders.result.rows }}')
    expect(fileDataExpression('export', 'write')).toBe('{{ steps.export.result.ref }}')
  })
})
