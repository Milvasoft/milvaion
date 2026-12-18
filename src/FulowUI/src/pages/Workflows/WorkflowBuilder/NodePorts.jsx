import { Handle, Position } from '@xyflow/react'
import { useTranslation } from 'react-i18next'
import AddNextButton from './AddNextButton'

const tones = { true: 'true', success: 'true', received: 'true', approved: 'true', false: 'false', rejected: 'false' }

/**
 * The outputs of a node. The usual outcome of a node that does not branch is the plain handle
 * at the middle of the card; every other port is a named row at its foot.
 *
 * The rows are inside the card: labels outside it covered the neighbours when zoomed out.
 *
 * `branches` (port -> { kind, code }) turns the rows of an If / else into its branches: each row
 * says if, else if or else and shows its expression, level with the handle it leaves from.
 */
function NodePorts({ stepId, ports, branching, readOnly, connected = [], onAddNext, branches }) {
  const { t } = useTranslation('builder')
  const main = branching ? null : ports[0]
  // The error port of every task would fill a read-only graph with rows that lead nowhere.
  // The way out when the step fails. Every task has it, so it says when it is taken instead of "error", and stays
  // grey until it leads somewhere: a red "error" on each card read as if the step had failed.
  const isFailure = port => port.id === 'error' && !branches?.[port.id]
  const nameOf = port => (isFailure(port) ? t('ports.onFailure') : port.id)
  const handleTone = port => (isFailure(port) ? (connected.includes(port.id) ? 'false' : 'idle') : tones[port.id])
  const rows = ports.filter(p => p !== main && (!readOnly || branching || connected.includes(p.id)))

  return (
    <>
      {rows.length > 0 && (
        <div className="wfb-node-ports">
          {rows.map(port => {
            const branch = branches?.[port.id]

            if (branch) {
              return (
                <span
                  key={port.id}
                  className={`wfb-node-port wfb-node-branch${branch.code ? '' : ' wfb-node-branch--empty'}`}
                  title={branch.code ? `${branch.code} → ${port.id}` : port.id}
                >
                  <span className="wfb-node-branch-kind">{t(`switch.${branch.kind}`)}</span>
                  {branch.kind !== 'else' && <code className="wfb-node-branch-code">{branch.code || t('flowNode.noExpression')}</code>}
                </span>
              )
            }

            return (
              <span
                key={port.id}
                className={`wfb-node-port wfb-node-port--${port.valid ? tones[port.id] ?? 'neutral' : 'missing'}`}
                title={port.valid ? undefined : t('ports.missing')}
              >
                {nameOf(port)}
              </span>
            )
          })}
        </div>
      )}

      {main && (
        <>
          <Handle type="source" position={Position.Right} id={main.id} isConnectable={!readOnly} />
          <AddNextButton stepId={stepId} handleId={main.id} connected={connected.includes(main.id)} onAddNext={onAddNext} />
        </>
      )}

      {rows.map((port, index) => {
        // Level with the row: the rows are 23px apart and end 13px above the foot.
        const style = { top: `calc(100% - ${13 + 23 * (rows.length - 1 - index)}px)` }

        return (
          <span key={port.id}>
            <Handle
              type="source"
              position={Position.Right}
              id={port.id}
              className={handleTone(port) ? `wfb-handle--${handleTone(port)}` : undefined}
              style={style}
              isConnectable={!readOnly && port.valid}
            />
            {port.valid && (
              <AddNextButton stepId={stepId} handleId={port.id} label={port.id} onFailure={isFailure(port)} connected={connected.includes(port.id)} onAddNext={onAddNext} style={style} />
            )}
          </span>
        )
      })}
    </>
  )
}

export default NodePorts
