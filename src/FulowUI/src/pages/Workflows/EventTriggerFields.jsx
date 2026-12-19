import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import SecretPicker from '../../components/SecretPicker'
import JobSelect from '../../components/JobSelect'
import JsonEditor from '../../components/JsonEditor'
import workflowService from '../../services/workflowService'
import connectorService from '../../services/connectorService'
import { BROKERS, DB_OPERATIONS, FILE_PROTOCOLS, FLOW_STATES, HTTP_METHODS } from './eventTriggers'

/* The fields of the form of each event trigger kind. The form is flat; eventTriggers.js turns it into settings. */

const CONDITION_EXAMPLE = '{{ input.response.status == 200 }}'

function Text({ id, label, value, onChange, placeholder, type = 'text', hint, min, max }) {
  return (
    <div className="wft-field">
      <label className="wft-label" htmlFor={id}><InfoTip text={hint} />{label}</label>
      <input id={id} className="form-input" type={type} min={min} max={max} value={value ?? ''} onChange={e => onChange(e.target.value)} placeholder={placeholder} autoComplete="off" />
    </div>
  )
}

Text.propTypes = {
  id: PropTypes.string.isRequired, label: PropTypes.string.isRequired, value: PropTypes.any, onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string, type: PropTypes.string, hint: PropTypes.string, min: PropTypes.number, max: PropTypes.number,
}

function Choice({ id, label, value, onChange, options, hint }) {
  return (
    <div className="wft-field">
      <label className="wft-label" htmlFor={id}><InfoTip text={hint} />{label}</label>
      <Select id={id} value={value} onChange={e => onChange(e.target.value)}>
        {options.map(([v, text]) => <option key={v} value={v}>{text}</option>)}
      </Select>
    </div>
  )
}

Choice.propTypes = { id: PropTypes.string.isRequired, label: PropTypes.string.isRequired, value: PropTypes.string, onChange: PropTypes.func.isRequired, options: PropTypes.array.isRequired, hint: PropTypes.string }

function Check({ label, checked, onChange }) {
  return <label className="wft-check mv-switch"><input type="checkbox" checked={!!checked} onChange={e => onChange(e.target.checked)} /> {label}</label>
}

Check.propTypes = { label: PropTypes.string.isRequired, checked: PropTypes.bool, onChange: PropTypes.func.isRequired }

/** A project secret by name: a list when the names can be read, typed otherwise. */
function Secret({ id, label, value, onChange, secretNames, hint, optional }) {
  const { t } = useTranslation('workflows')

  return (
    <div className="wft-field">
      <label className="wft-label" htmlFor={id}><InfoTip text={hint} />{label}</label>
      <SecretPicker id={id} value={value ?? ''} onChange={onChange} names={secretNames}
        emptyLabel={optional ? t('triggers.secretNone') : '—'} placeholder={t('triggers.secretPlaceholder')} />
    </div>
  )
}

Secret.propTypes = {
  id: PropTypes.string.isRequired, label: PropTypes.string.isRequired, value: PropTypes.string, onChange: PropTypes.func.isRequired,
  secretNames: PropTypes.array, hint: PropTypes.string, optional: PropTypes.bool,
}

/** Rows of name and value; with secretNames the value is a project secret. */
function Pairs({ label, rows, onChange, valueLabel, secretNames, secret, hint }) {
  const { t } = useTranslation('workflows')
  const setRow = (index, field, value) => onChange(rows.map((row, i) => (i === index ? { ...row, [field]: value } : row)))

  return (
    <div className="wft-pairs">
      <span className="wft-label"><InfoTip text={hint} />{label}</span>
      {rows.map((row, index) => (
        <div className="wft-pair" key={index}>
          <input className="form-input" value={row.key} onChange={e => setRow(index, 'key', e.target.value)} placeholder={t('triggers.fields.headerName')} aria-label={t('triggers.fields.headerName')} autoComplete="off" />
          {secret && secretNames ? (
            <SecretPicker value={row.value} onChange={v => setRow(index, 'value', v)} names={secretNames} emptyLabel="—" />
          ) : (
            <input className="form-input" value={row.value} onChange={e => setRow(index, 'value', e.target.value)} placeholder={secret ? t('triggers.secretPlaceholder') : valueLabel} aria-label={valueLabel} autoComplete="off" />
          )}
          <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => onChange(rows.filter((_, i) => i !== index))} title={t('triggers.fields.removeRow')} aria-label={t('triggers.fields.removeRow')}>
            <Icon name="close" size={14} />
          </button>
        </div>
      ))}
      <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm wft-pair-add" onClick={() => onChange([...rows, { key: '', value: '' }])}>
        <Icon name="add" size={14} /> {t('triggers.fields.addRow')}
      </button>
    </div>
  )
}

Pairs.propTypes = {
  label: PropTypes.string.isRequired, rows: PropTypes.array.isRequired, onChange: PropTypes.func.isRequired, valueLabel: PropTypes.string.isRequired,
  secretNames: PropTypes.array, secret: PropTypes.bool, hint: PropTypes.string,
}

/** A list of texts, each in a box of its own (such as the messages sent once connected). */
function Messages({ label, items, onChange, hint, placeholder }) {
  const { t } = useTranslation('workflows')
  const setItem = (index, value) => onChange(items.map((item, i) => (i === index ? value : item)))

  return (
    <div className="wft-pairs">
      <span className="wft-label"><InfoTip text={hint} />{label}</span>
      {items.map((item, index) => (
        <div className="wft-pair" key={index}>
          <textarea className="form-input wft-code" rows={2} value={item} onChange={e => setItem(index, e.target.value)} placeholder={placeholder} aria-label={label} />
          <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => onChange(items.filter((_, i) => i !== index))} title={t('triggers.fields.removeRow')} aria-label={t('triggers.fields.removeRow')}>
            <Icon name="close" size={14} />
          </button>
        </div>
      ))}
      <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm wft-pair-add" onClick={() => onChange([...items, ''])}>
        <Icon name="add" size={14} /> {t('triggers.fields.addRow')}
      </button>
    </div>
  )
}

Messages.propTypes = { label: PropTypes.string.isRequired, items: PropTypes.array.isRequired, onChange: PropTypes.func.isRequired, hint: PropTypes.string, placeholder: PropTypes.string }

/** How a queue, a database or a WebSocket hands on what arrives: one run each or in batches, and how many at once. */
function StreamSettings({ form, set, maxBatch = 100, bodyFormat = true }) {
  const { t } = useTranslation('workflows')
  const o = (group, keys) => keys.map(k => [k, t(`triggers.options.${group}.${k}`)])

  return (
    <>
      <div className="wft-row">
        <Choice id="wftMode" label={t('triggers.fields.mode')} value={form.mode} onChange={v => set('mode', v)} options={o('mode', ['perMessage', 'batch'])} />
        {bodyFormat
          ? <Choice id="wftBodyFormat" label={t('triggers.fields.bodyFormat')} value={form.bodyFormat} onChange={v => set('bodyFormat', v)} options={o('bodyFormat', ['json', 'text'])} />
          : <div />}
      </div>
      <div className="wft-row">
        <Text id="wftBatch" type="number" min={1} max={maxBatch} label={t('triggers.fields.batchSize')} value={form.batchSize} onChange={v => set('batchSize', v)} />
        <Text id="wftConcurrency" type="number" min={1} max={100} label={t('triggers.fields.maxConcurrentRuns')} value={form.maxConcurrentRuns} onChange={v => set('maxConcurrentRuns', v)} />
      </div>
    </>
  )
}

StreamSettings.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, maxBatch: PropTypes.number, bodyFormat: PropTypes.bool }

function FlowFields({ form, set, workflowId }) {
  const { t } = useTranslation('workflows')
  const [workflows, setWorkflows] = useState(null)

  useEffect(() => {
    if (form.sourceType !== 'workflow' || workflows) return undefined

    let active = true

    workflowService.getAll({ rowCount: 1000 })
      .then(r => { if (active) setWorkflows((r?.data?.data ?? r?.data ?? []).filter(w => w.id !== workflowId).sort((a, b) => a.name.localeCompare(b.name))) })
      .catch(() => { if (active) setWorkflows([]) })

    return () => { active = false }
  }, [form.sourceType, workflows, workflowId])

  const toggleState = (state) => set('states', form.states.includes(state) ? form.states.filter(s => s !== state) : [...form.states, state])

  return (
    <>
      <Choice id="wftSourceType" label={t('triggers.fields.sourceType')} value={form.sourceType}
        onChange={v => { set('sourceType', v); set('sourceId', ''); if (v === 'job') set('states', form.states.filter(s => s !== 'partial')) }}
        options={[['job', t('triggers.fields.sourceJob')], ['workflow', t('triggers.fields.sourceWorkflow')]]} />
      {form.sourceType === 'job' ? (
        <div>
          <span className="wft-label">{t('triggers.fields.job')}</span>
          <JobSelect value={form.sourceId} onChange={id => set('sourceId', id ?? '')} />
        </div>
      ) : (
        <div>
          <label className="wft-label" htmlFor="wftSourceWorkflow">{t('triggers.fields.workflow')}</label>
          <Select id="wftSourceWorkflow" value={form.sourceId} onChange={e => set('sourceId', e.target.value)}>
            <option value="">{t('triggers.fields.chooseWorkflow')}</option>
            {(workflows ?? []).map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
          </Select>
        </div>
      )}
      <span className="wft-label"><InfoTip text={t('triggers.fields.statesHint')} />{t('triggers.fields.states')}</span>
      <div className="wft-chips" role="group" aria-label={t('triggers.fields.states')}>
        {FLOW_STATES.filter(s => form.sourceType === 'workflow' || s !== 'partial').map(state => (
          <button key={state} type="button" className={'wft-chip' + (form.states.includes(state) ? ' is-on' : '')} aria-pressed={form.states.includes(state)} onClick={() => toggleState(state)}>
            {t(`triggers.options.states.${state}`)}
          </button>
        ))}
      </div>
    </>
  )
}

FlowFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, workflowId: PropTypes.string.isRequired }

function PollingFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')

  return (
    <>
      <div className="wft-row">
        <Choice id="wftPollSource" label={t('triggers.fields.source')} value={form.source} onChange={v => set('source', v)}
          options={[['http', t('triggers.fields.sourceHttp')], ['job', t('triggers.fields.sourceJobRun')], ['connector', t('triggers.fields.sourceConnector')]]} />
        <Text id="wftInterval" type="number" min={10} max={86400} label={t('triggers.fields.interval')} value={form.intervalSeconds} onChange={v => set('intervalSeconds', v)} />
      </div>
      {form.source === 'connector' ? (
        <ConnectorPollFields form={form} set={set} />
      ) : form.source === 'job' ? (
        <div>
          <span className="wft-label"><InfoTip text={t('triggers.fields.jobProbeHint')} />{t('triggers.fields.job')}</span>
          <JobSelect value={form.jobId} onChange={id => set('jobId', id ?? '')} />
        </div>
      ) : (
        <>
          <div className="wft-row wft-row--wide">
            <Choice id="wftMethod" label={t('triggers.fields.method')} value={form.method} onChange={v => set('method', v)} options={HTTP_METHODS.map(m => [m, m])} />
            <Text id="wftUrl" label={t('triggers.fields.url')} value={form.url} onChange={v => set('url', v)} placeholder="https://api.example.com/orders" />
          </div>
          <Pairs label={t('triggers.fields.headers')} rows={form.headers} onChange={v => set('headers', v)} valueLabel={t('triggers.fields.headerValue')} />
          <Pairs label={t('triggers.fields.secretHeaders')} rows={form.secretHeaders} onChange={v => set('secretHeaders', v)} valueLabel={t('triggers.fields.secretName')}
            secret secretNames={secretNames} hint={t('triggers.fields.secretHeadersHint')} />
          {!['GET', 'HEAD'].includes(form.method) && (
            <div className="wft-field">
              <label className="wft-label" htmlFor="wftBody">{t('triggers.fields.body')}</label>
              <textarea id="wftBody" className="form-input wft-code" rows={4} value={form.body} onChange={e => set('body', e.target.value)} />
            </div>
          )}
          <Text id="wftTimeout" type="number" min={1} max={120} label={t('triggers.fields.timeout')} value={form.timeoutSeconds} onChange={v => set('timeoutSeconds', v)} />
        </>
      )}
      {form.source !== 'connector' && <Text id="wftDedupe" label={t('triggers.fields.dedupeKey')} value={form.dedupeKey} onChange={v => set('dedupeKey', v)} placeholder="{{ input.response.body.lastId }}" hint={t('triggers.fields.dedupeKeyHint')} />}
    </>
  )
}

const dataOf = (response) => response?.data?.data ?? response?.data ?? response

/** A connection of the project and what of it to watch: a trigger its connector describes, or any action. */
function ConnectorPollFields({ form, set }) {
  const { t } = useTranslation('workflows')
  const [connections, setConnections] = useState(null)
  const [catalog, setCatalog] = useState([])

  useEffect(() => {
    let active = true
    Promise.all([connectorService.getConnections(), connectorService.getCatalog()])
      .then(([connectionResponse, catalogResponse]) => {
        if (!active) return
        setConnections(dataOf(connectionResponse) || [])
        setCatalog(dataOf(catalogResponse) || [])
      })
      .catch(() => { if (active) setConnections([]) })
    return () => { active = false }
  }, [])

  const connection = (connections || []).find(c => c.name === form.connection)
  const definition = catalog.find(c => c.definition.key === connection?.connectorKey)?.definition
  const triggers = definition?.triggers || []
  const chosen = triggers.find(tr => tr.name === form.connectorTrigger)

  return (
    <>
      <div className="wft-row">
        <div>
          <label className="wft-label" htmlFor="wftConnection">{t('triggers.fields.connection')}</label>
          {connections && connections.length > 0 ? (
            <Select id="wftConnection" value={form.connection} onChange={e => set('connection', e.target.value)}>
              <option value="">—</option>
              {connections.map(c => <option key={c.id} value={c.name}>{c.name}</option>)}
            </Select>
          ) : (
            <input id="wftConnection" className="form-input" value={form.connection} onChange={e => set('connection', e.target.value)} autoComplete="off" />
          )}
        </div>
        <Choice id="wftConnectorTrigger" label={t('triggers.fields.connectorTrigger')} value={form.connectorTrigger}
          onChange={v => set('connectorTrigger', v)} hint={chosen?.description}
          options={[...triggers.map(tr => [tr.name, tr.label || tr.name]), ['', t('triggers.fields.connectorCustom')]]} />
      </div>
      {!form.connectorTrigger && (
        <>
          <Choice id="wftConnectorAction" label={t('triggers.fields.connectorAction')} value={form.connectorAction} onChange={v => set('connectorAction', v)}
            options={[['', '—'], ...(definition?.actions || []).map(a => [a.name, a.label || a.name])]} />
          <div className="wft-row">
            <Text id="wftItemsPath" label={t('triggers.fields.itemsPath')} value={form.itemsPath} onChange={v => set('itemsPath', v)} placeholder="data" />
            <Text id="wftIdPath" label={t('triggers.fields.idPath')} value={form.idPath} onChange={v => set('idPath', v)} placeholder="id" />
          </div>
        </>
      )}
      <div className="wft-field">
        <label className="wft-label" htmlFor="wftConnectorInput"><InfoTip text={t('triggers.fields.connectorHint')} />{t('triggers.fields.connectorInput')}</label>
        <textarea id="wftConnectorInput" className="form-input wft-code" rows={4} value={form.connectorInput} onChange={e => set('connectorInput', e.target.value)}
          placeholder={chosen?.input ? JSON.stringify(chosen.input) : '{}'} />
      </div>
      <Text id="wftTimeout" type="number" min={1} max={120} label={t('triggers.fields.timeout')} value={form.timeoutSeconds} onChange={v => set('timeoutSeconds', v)} />
    </>
  )
}

ConnectorPollFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired }

PollingFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

function EmailFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')
  const o = (group, keys) => keys.map(k => [k, t(`triggers.options.${group}.${k}`)])

  return (
    <>
      <div className="wft-row">
        <Text id="wftHost" label={t('triggers.fields.host')} value={form.host} onChange={v => set('host', v)} placeholder="imap.example.com" />
        <Text id="wftPort" type="number" min={1} max={65535} label={t('triggers.fields.port')} value={form.port} onChange={v => set('port', v)} />
      </div>
      <div className="wft-row">
        <Choice id="wftSecurity" label={t('triggers.fields.security')} value={form.security} onChange={v => set('security', v)} options={o('security', ['ssl', 'starttls', 'none'])} />
        <Text id="wftFolder" label={t('triggers.fields.folder')} value={form.folder} onChange={v => set('folder', v)} />
      </div>
      <div className="wft-row">
        <Text id="wftUser" label={t('triggers.fields.username')} value={form.username} onChange={v => set('username', v)} />
        <Secret id="wftPassword" label={t('triggers.fields.passwordSecret')} value={form.passwordSecret} onChange={v => set('passwordSecret', v)} secretNames={secretNames} />
      </div>
      <div className="wft-row">
        <Text id="wftFrom" label={t('triggers.fields.fromContains')} value={form.fromContains} onChange={v => set('fromContains', v)} />
        <Text id="wftSubject" label={t('triggers.fields.subjectContains')} value={form.subjectContains} onChange={v => set('subjectContains', v)} />
      </div>
      <Check label={t('triggers.fields.unseenOnly')} checked={form.unseenOnly} onChange={v => set('unseenOnly', v)} />
      <div className="wft-row">
        <Choice id="wftAfterMail" label={t('triggers.fields.afterProcessing')} value={form.afterProcessing} onChange={v => set('afterProcessing', v)} options={o('afterMail', ['markRead', 'move', 'delete', 'none'])} />
        {form.afterProcessing === 'move'
          ? <Text id="wftMoveFolder" label={t('triggers.fields.moveToFolder')} value={form.moveToFolder} onChange={v => set('moveToFolder', v)} />
          : <div />}
      </div>
      <div className="wft-row">
        <Text id="wftInterval" type="number" min={10} max={86400} label={t('triggers.fields.interval')} value={form.intervalSeconds} onChange={v => set('intervalSeconds', v)} />
        <Text id="wftMaxMail" type="number" min={1} max={100} label={t('triggers.fields.maxMessages')} value={form.maxMessagesPerCheck} onChange={v => set('maxMessagesPerCheck', v)} />
      </div>
      <Check label={t('triggers.fields.includeHtml')} checked={form.includeHtml} onChange={v => set('includeHtml', v)} />
    </>
  )
}

EmailFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

function QueueFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')
  const o = (group, keys) => keys.map(k => [k, t(`triggers.options.${group}.${k}`)])
  const broker = form.broker

  return (
    <>
      <div className="wft-row">
        <Choice id="wftBroker" label={t('triggers.fields.broker')} value={broker} onChange={v => set('broker', v)} options={o('brokers', BROKERS)} />
        <Text id="wftQueue" label={t(`triggers.fields.queue.${broker}`)} value={form.queue} onChange={v => set('queue', v)} />
      </div>
      {broker === 'kafka' && (
        <div className="wft-row">
          <Text id="wftBootstrap" label={t('triggers.fields.bootstrapServers')} value={form.bootstrapServers} onChange={v => set('bootstrapServers', v)} placeholder="kafka-1:9092,kafka-2:9092" />
          <Text id="wftGroup" label={t('triggers.fields.groupId')} value={form.groupId} onChange={v => set('groupId', v)} placeholder={t('triggers.fields.groupIdPlaceholder')} />
        </div>
      )}
      {broker === 'kafka' && (
        <div className="wft-row">
          <Text id="wftSaslUser" label={t('triggers.fields.saslUser')} value={form.username} onChange={v => set('username', v)} />
          <Choice id="wftSasl" label={t('triggers.fields.saslMechanism')} value={form.saslMechanism} onChange={v => set('saslMechanism', v)}
            options={[['', t('triggers.options.sasl.none')], ...o('sasl', ['plain', 'scramSha256', 'scramSha512'])]} />
        </div>
      )}
      {broker === 'sqs' && (
        <>
          <div className="wft-row">
            <Text id="wftAccessKey" label={t('triggers.fields.accessKeyId')} value={form.username} onChange={v => set('username', v)} />
            <Text id="wftRegion" label={t('triggers.fields.region')} value={form.region} onChange={v => set('region', v)} placeholder="eu-central-1" />
          </div>
          <Text id="wftServiceUrl" label={t('triggers.fields.serviceUrl')} value={form.serviceUrl} onChange={v => set('serviceUrl', v)} placeholder={t('triggers.fields.serviceUrlPlaceholder')} />
        </>
      )}
      {broker === 'serviceBus' && (
        <Text id="wftSubscription" label={t('triggers.fields.subscription')} value={form.subscription} onChange={v => set('subscription', v)} />
      )}
      {(broker === 'mqtt' || broker === 'nats') && (
        <div className="wft-row">
          <Text id="wftBrokerUrl" label={t('triggers.fields.brokerUrl')} value={form.url} onChange={v => set('url', v)}
            placeholder={broker === 'mqtt' ? 'mqtts://broker.example.com:8883' : 'nats://nats.example.com:4222'} hint={t(`triggers.fields.brokerUrlHint.${broker}`)} />
          <Text id="wftBrokerUser" label={t('triggers.fields.username')} value={form.username} onChange={v => set('username', v)} />
        </div>
      )}
      {broker === 'mqtt' && (
        <div className="wft-row">
          <Choice id="wftQos" label={t('triggers.fields.qos')} value={String(form.qos)} onChange={v => set('qos', v)} options={o('qos', ['0', '1', '2'])} hint={t('triggers.fields.qosHint')} />
          <Text id="wftMqttClient" label={t('triggers.fields.clientId')} value={form.groupId} onChange={v => set('groupId', v)} placeholder={t('triggers.fields.groupIdPlaceholder')} hint={t('triggers.fields.clientIdHint')} />
        </div>
      )}
      {broker === 'nats' && (
        <div className="wft-row">
          <Text id="wftNatsStream" label={t('triggers.fields.natsStream')} value={form.stream} onChange={v => set('stream', v)} hint={t('triggers.fields.natsStreamHint')} />
          <Text id="wftNatsGroup" label={t('triggers.fields.natsConsumer')} value={form.groupId} onChange={v => set('groupId', v)} placeholder={t('triggers.fields.groupIdPlaceholder')} hint={t('triggers.fields.natsConsumerHint')} />
        </div>
      )}
      {broker === 'redisStreams' && (
        <Text id="wftRedisGroup" label={t('triggers.fields.consumerGroup')} value={form.groupId} onChange={v => set('groupId', v)} placeholder={t('triggers.fields.groupIdPlaceholder')} hint={t('triggers.fields.consumerGroupHint')} />
      )}
      {broker === 'pubsub' && (
        <div className="wft-row">
          <Text id="wftProjectId" label={t('triggers.fields.projectId')} value={form.projectId} onChange={v => set('projectId', v)} placeholder="my-gcp-project" />
          <Text id="wftServiceUrl" label={t('triggers.fields.emulatorUrl')} value={form.serviceUrl} onChange={v => set('serviceUrl', v)} placeholder="http://localhost:8085" hint={t('triggers.fields.emulatorUrlHint')} />
        </div>
      )}
      <Secret id="wftConnSecret" label={t('triggers.fields.connectionSecret')} value={form.connectionSecret} onChange={v => set('connectionSecret', v)}
        secretNames={secretNames} hint={t(`triggers.fields.connectionSecretHint.${broker}`)} optional={['kafka', 'mqtt', 'nats', 'pubsub'].includes(broker)} />
      <StreamSettings form={form} set={set} maxBatch={broker === 'sqs' ? 10 : 100} />
    </>
  )
}

QueueFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

function FileFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')
  const o = (group, keys) => keys.map(k => [k, t(`triggers.options.${group}.${k}`)])
  const s3 = form.protocol === 's3'
  const cloud = form.protocol === 'azureBlob' || form.protocol === 'gcs'

  return (
    <>
      <Choice id="wftProtocol" label={t('triggers.fields.protocol')} value={form.protocol} onChange={v => set('protocol', v)} options={o('protocols', FILE_PROTOCOLS)} />
      {cloud ? (
        <>
          <div className="wft-row">
            <Text id="wftBucket" label={t(form.protocol === 'azureBlob' ? 'triggers.fields.container' : 'triggers.fields.bucket')} value={form.bucket} onChange={v => set('bucket', v)} />
            <Text id="wftPrefix" label={t('triggers.fields.prefix')} value={form.prefix} onChange={v => set('prefix', v)} placeholder="incoming/" />
          </div>
          <Secret id="wftCloudSecret" label={t('triggers.fields.connectionSecret')} value={form.connectionSecret} onChange={v => set('connectionSecret', v)}
            secretNames={secretNames} hint={t(`triggers.fields.fileSecretHint.${form.protocol}`)} optional={form.protocol === 'gcs'} />
          {form.protocol === 'gcs' && (
            <Text id="wftServiceUrl" label={t('triggers.fields.emulatorUrl')} value={form.serviceUrl} onChange={v => set('serviceUrl', v)} placeholder="http://localhost:4443" hint={t('triggers.fields.emulatorUrlHint')} />
          )}
        </>
      ) : s3 ? (
        <>
          <div className="wft-row">
            <Text id="wftBucket" label={t('triggers.fields.bucket')} value={form.bucket} onChange={v => set('bucket', v)} />
            <Text id="wftPrefix" label={t('triggers.fields.prefix')} value={form.prefix} onChange={v => set('prefix', v)} placeholder="incoming/" />
          </div>
          <div className="wft-row">
            <Text id="wftRegion" label={t('triggers.fields.region')} value={form.region} onChange={v => set('region', v)} placeholder="eu-central-1" />
            <Text id="wftServiceUrl" label={t('triggers.fields.serviceUrl')} value={form.serviceUrl} onChange={v => set('serviceUrl', v)} placeholder={t('triggers.fields.serviceUrlPlaceholder')} />
          </div>
          <div className="wft-row">
            <Text id="wftAccessKey" label={t('triggers.fields.accessKeyId')} value={form.accessKeyId} onChange={v => set('accessKeyId', v)} />
            <Secret id="wftSecretKey" label={t('triggers.fields.secretKeySecret')} value={form.secretKeySecret} onChange={v => set('secretKeySecret', v)} secretNames={secretNames} />
          </div>
          <Check label={t('triggers.fields.forcePathStyle')} checked={form.forcePathStyle} onChange={v => set('forcePathStyle', v)} />
        </>
      ) : (
        <>
          <div className="wft-row">
            <Text id="wftHost" label={t('triggers.fields.host')} value={form.host} onChange={v => set('host', v)} placeholder="sftp.example.com" />
            <Text id="wftPort" type="number" min={1} max={65535} label={t('triggers.fields.port')} value={form.port} onChange={v => set('port', v)} />
          </div>
          <div className="wft-row">
            <Text id="wftUser" label={t('triggers.fields.username')} value={form.username} onChange={v => set('username', v)} />
            <Text id="wftPath" label={t('triggers.fields.path')} value={form.path} onChange={v => set('path', v)} placeholder="/incoming" />
          </div>
          <div className="wft-row">
            <Secret id="wftPassword" label={t('triggers.fields.passwordSecret')} value={form.passwordSecret} onChange={v => set('passwordSecret', v)} secretNames={secretNames} optional />
            <Secret id="wftPrivateKey" label={t('triggers.fields.privateKeySecret')} value={form.privateKeySecret} onChange={v => set('privateKeySecret', v)} secretNames={secretNames} optional />
          </div>
        </>
      )}
      <Text id="wftPattern" label={t('triggers.fields.pattern')} value={form.pattern} onChange={v => set('pattern', v)} placeholder="*.csv" hint={t('triggers.fields.patternHint')} />
      <Check label={t('triggers.fields.recursive')} checked={form.recursive} onChange={v => set('recursive', v)} />
      <div className="wft-row">
        <Choice id="wftAfterFile" label={t('triggers.fields.afterProcessing')} value={form.afterProcessing} onChange={v => set('afterProcessing', v)} options={o('afterFile', ['none', 'delete', 'move'])} />
        {form.afterProcessing === 'move'
          ? <Text id="wftMoveTo" label={t('triggers.fields.moveTo')} value={form.moveTo} onChange={v => set('moveTo', v)} placeholder={s3 || cloud ? 'processed/' : '/processed'} />
          : <div />}
      </div>
      <div className="wft-row">
        <Text id="wftInterval" type="number" min={10} max={86400} label={t('triggers.fields.interval')} value={form.intervalSeconds} onChange={v => set('intervalSeconds', v)} />
        <Text id="wftMaxFiles" type="number" min={1} max={1000} label={t('triggers.fields.maxFiles')} value={form.maxFilesPerCheck} onChange={v => set('maxFilesPerCheck', v)} />
      </div>
    </>
  )
}

FileFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

function DatabaseFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')
  const toggle = (operation) => set('operations', form.operations.includes(operation) ? form.operations.filter(x => x !== operation) : [...form.operations, operation])

  return (
    <>
      <Secret id="wftDbSecret" label={t('triggers.fields.dbConnectionSecret')} value={form.connectionSecret} onChange={v => set('connectionSecret', v)}
        secretNames={secretNames} hint={t('triggers.fields.dbConnectionSecretHint')} />
      <div className="wft-field">
        <label className="wft-label" htmlFor="wftTables"><InfoTip text={t('triggers.fields.tablesHint')} />{t('triggers.fields.tables')}</label>
        <textarea id="wftTables" className="form-input wft-code" rows={3} value={form.tables.join('\n')} onChange={e => set('tables', e.target.value.split('\n'))} placeholder={'public.orders\npublic.customers'} />
      </div>
      <span className="wft-label"><InfoTip text={t('triggers.fields.operationsHint')} />{t('triggers.fields.operations')}</span>
      <div className="wft-chips" role="group" aria-label={t('triggers.fields.operations')}>
        {DB_OPERATIONS.map(operation => (
          <button key={operation} type="button" className={'wft-chip' + (form.operations.includes(operation) ? ' is-on' : '')} aria-pressed={form.operations.includes(operation)} onClick={() => toggle(operation)}>
            {t(`triggers.options.operations.${operation}`)}
          </button>
        ))}
      </div>
      <div className="wft-row">
        <Text id="wftPublication" label={t('triggers.fields.publication')} value={form.publication} onChange={v => set('publication', v)} placeholder={t('triggers.fields.madeForYou')} hint={t('triggers.fields.publicationHint')} />
        <Text id="wftSlot" label={t('triggers.fields.slot')} value={form.slot} onChange={v => set('slot', v)} placeholder={t('triggers.fields.madeForYou')} hint={t('triggers.fields.slotHint')} />
      </div>
      <StreamSettings form={form} set={set} bodyFormat={false} />
    </>
  )
}

DatabaseFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

function WebSocketFields({ form, set, secretNames }) {
  const { t } = useTranslation('workflows')

  return (
    <>
      <div className="wft-row wft-row--wide">
        <Text id="wftSubprotocol" label={t('triggers.fields.subprotocol')} value={form.subprotocol} onChange={v => set('subprotocol', v)} hint={t('triggers.fields.subprotocolHint')} />
        <Text id="wftWsUrl" label={t('triggers.fields.url')} value={form.url} onChange={v => set('url', v)} placeholder="wss://stream.example.com/events" />
      </div>
      <Pairs label={t('triggers.fields.headers')} rows={form.headers} onChange={v => set('headers', v)} valueLabel={t('triggers.fields.headerValue')} />
      <Pairs label={t('triggers.fields.secretHeaders')} rows={form.secretHeaders} onChange={v => set('secretHeaders', v)} valueLabel={t('triggers.fields.secretName')}
        secret secretNames={secretNames} hint={t('triggers.fields.secretHeadersHint')} />
      <Messages label={t('triggers.fields.initialMessages')} items={form.initialMessages} onChange={v => set('initialMessages', v)}
        hint={t('triggers.fields.initialMessagesHint')} placeholder={'{ "op": "subscribe", "channel": "orders" }'} />
      <div className="wft-row">
        <Text id="wftReconnectMin" type="number" min={1} max={300} label={t('triggers.fields.reconnectMin')} value={form.reconnectMinSeconds} onChange={v => set('reconnectMinSeconds', v)} hint={t('triggers.fields.reconnectHint')} />
        <Text id="wftReconnectMax" type="number" min={1} max={3600} label={t('triggers.fields.reconnectMax')} value={form.reconnectMaxSeconds} onChange={v => set('reconnectMaxSeconds', v)} />
      </div>
      <StreamSettings form={form} set={set} />
    </>
  )
}

WebSocketFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array }

/** The fields of an event trigger: its kind's own, then the condition, the input template and the rate limit. */
function EventTriggerFields({ form, set, secretNames, workflowId }) {
  const { t } = useTranslation('workflows')
  const Kind = { Flow: FlowFields, Polling: PollingFields, Email: EmailFields, Queue: QueueFields, File: FileFields, Database: DatabaseFields, WebSocket: WebSocketFields }[form.kind]

  return (
    <>
      {Kind && <Kind form={form} set={set} secretNames={secretNames} workflowId={workflowId} />}
      <Text id="wftCondition" label={t('triggers.fields.condition')} value={form.condition} onChange={v => set('condition', v)} placeholder={CONDITION_EXAMPLE} hint={t('triggers.fields.conditionHint')} />
      <JsonEditor label={t('triggers.fields.inputTemplate')} name="wftInputTemplate" rows={4} value={form.inputTemplate}
        onChange={e => set('inputTemplate', e.target.value)} placeholder={'{ "orderId": "{{ input.body.id }}" }'} hint={t('triggers.fields.inputTemplateHint')} />
      <Text id="wftRunRate" type="number" min={1} max={10000} label={t('triggers.fields.runRate')} value={form.rateLimitPerMinute} onChange={v => set('rateLimitPerMinute', v)} />
    </>
  )
}

EventTriggerFields.propTypes = { form: PropTypes.object.isRequired, set: PropTypes.func.isRequired, secretNames: PropTypes.array, workflowId: PropTypes.string.isRequired }

export default EventTriggerFields
