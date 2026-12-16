import { describe, expect, it } from 'vitest'
import { defaultEventForm, eventConfigFromForm, eventFormFromTrigger, eventTriggerPayload, triggerSource, triggerState } from './eventTriggers'

const form = (kind, values) => ({ ...defaultEventForm(kind), name: 'Watch', ...values })

describe('an event trigger form', () => {
  it('needs a name and a sane rate limit', () => {
    expect(eventTriggerPayload(form('Flow', { name: ' ', sourceId: 'j1' })).error).toBeTruthy()
    expect(eventTriggerPayload(form('Flow', { name: 'x'.repeat(101), sourceId: 'j1' })).error).toBeTruthy()
    expect(eventTriggerPayload(form('Flow', { sourceId: 'j1', rateLimitPerMinute: '0' })).error).toBeTruthy()
  })

  it('takes a template only when it is a JSON object, and a condition only when it is one expression', () => {
    expect(eventConfigFromForm(form('Flow', { sourceId: 'j1', inputTemplate: '[1]' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Flow', { sourceId: 'j1', inputTemplate: '{ nope' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Flow', { sourceId: 'j1', condition: 'input.ok' })).error).toBeTruthy()

    const value = eventConfigFromForm(form('Flow', { sourceId: 'j1', condition: ' {{ input.ok }} ', inputTemplate: '{ "id": "{{ input.id }}" }' })).value

    expect(value).toMatchObject({ condition: '{{ input.ok }}', inputTemplate: { id: '{{ input.id }}' } })
  })

  it('leaves out what is empty, so the server uses its defaults', () => {
    expect(eventTriggerPayload(form('Flow', { sourceId: 'j1' }))).toEqual({
      value: { name: 'Watch', kind: 'Flow', isEnabled: true, rateLimitPerMinute: 60, config: { sourceType: 'job', sourceId: 'j1', states: [] } },
    })
  })
})

describe('a flow trigger', () => {
  it('needs what it watches; only a workflow ends partially', () => {
    expect(eventConfigFromForm(form('Flow', {})).error).toBeTruthy()
    expect(eventConfigFromForm(form('Flow', { sourceId: 'j1', states: ['partial'] })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Flow', { sourceType: 'workflow', sourceId: 'w1', states: ['partial', 'failure'] })).value.states).toEqual(['partial', 'failure'])
  })
})

describe('a polling trigger', () => {
  const http = { url: 'https://api.example.com/x', headers: [{ key: 'Accept', value: 'application/json' }, { key: ' ', value: 'dropped' }] }

  it('sends the HTTP request as the API takes it', () => {
    expect(eventConfigFromForm(form('Polling', { ...http, secretHeaders: [{ key: 'Authorization', value: 'api-token' }] })).value).toEqual({
      intervalSeconds: 60,
      source: 'http',
      http: { url: 'https://api.example.com/x', method: 'GET', headers: { Accept: 'application/json' }, secretHeaders: { Authorization: 'api-token' }, timeoutSeconds: 30 },
    })
  })

  it('runs a job instead when asked, without HTTP settings', () => {
    expect(eventConfigFromForm(form('Polling', { source: 'job', jobId: 'j1', dedupeKey: '{{ input.result.id }}' })).value)
      .toEqual({ intervalSeconds: 60, source: 'job', jobId: 'j1', dedupeKey: '{{ input.result.id }}' })
    expect(eventConfigFromForm(form('Polling', { source: 'job' })).error).toBeTruthy()
  })

  it('watches a connector for new items', () => {
    expect(eventConfigFromForm(form('Polling', { source: 'connector', connection: ' mail ', connectorTrigger: 'newMessages', connectorAction: 'ignored', connectorInput: '{ "query": "is:unread" }' })).value)
      .toEqual({ intervalSeconds: 60, source: 'connector', connector: { connection: 'mail', trigger: 'newMessages', input: { query: 'is:unread' }, timeoutSeconds: 30 } })

    const custom = eventConfigFromForm(form('Polling', { source: 'connector', connection: 'shop', connectorAction: 'listOrders', itemsPath: 'data.orders', idPath: 'id' })).value
    expect(custom.connector).toMatchObject({ action: 'listOrders', itemsPath: 'data.orders', idPath: 'id' })

    expect(eventConfigFromForm(form('Polling', { source: 'connector', connectorTrigger: 't' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { source: 'connector', connection: 'c' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { source: 'connector', connection: 'c', connectorAction: 'a' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { source: 'connector', connection: 'c', connectorAction: 'a', idPath: 'a[0]' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { source: 'connector', connection: 'c', connectorTrigger: 't', connectorInput: '[1]' })).error).toBeTruthy()
  })

  it('names what is wrong', () => {
    expect(eventConfigFromForm(form('Polling', { ...http, intervalSeconds: '5' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { url: 'ftp://x' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { ...http, timeoutSeconds: '121' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { ...http, secretHeaders: [{ key: 'X-Key', value: ' ' }] })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Polling', { ...http, dedupeKey: 'input.id' })).error).toBeTruthy()
  })
})

describe('a mail trigger', () => {
  const mail = { host: 'imap.example.com', username: 'ops@example.com', passwordSecret: 'imap-password' }

  it('becomes what the API takes', () => {
    expect(eventConfigFromForm(form('Email', { ...mail, subjectContains: 'Invoice' })).value).toEqual({
      host: 'imap.example.com', port: 993, security: 'ssl', username: 'ops@example.com', passwordSecret: 'imap-password', folder: 'INBOX',
      subjectContains: 'Invoice', unseenOnly: true, afterProcessing: 'markRead', intervalSeconds: 60, maxMessagesPerCheck: 20, includeHtml: true,
    })
  })

  it('needs a folder to move to, and does not leave unread mail unread', () => {
    expect(eventConfigFromForm(form('Email', { ...mail, afterProcessing: 'move' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Email', { ...mail, afterProcessing: 'move', moveToFolder: 'Done' })).value.moveToFolder).toBe('Done')
    expect(eventConfigFromForm(form('Email', { ...mail, afterProcessing: 'none' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Email', { ...mail, afterProcessing: 'none', unseenOnly: false })).error).toBeUndefined()
    expect(eventConfigFromForm(form('Email', { ...mail, passwordSecret: '' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Email', { ...mail, maxMessagesPerCheck: '101' })).error).toBeTruthy()
  })
})

describe('a queue trigger', () => {
  it('sends only the settings of its broker', () => {
    const value = eventConfigFromForm(form('Queue', { broker: 'serviceBus', connectionSecret: 'sb', queue: 'orders', subscription: 'milvaion', region: 'stale' })).value

    expect(value).toEqual({ broker: 'serviceBus', connectionSecret: 'sb', queue: 'orders', subscription: 'milvaion', mode: 'perMessage', batchSize: 10, maxConcurrentRuns: 5, bodyFormat: 'json' })
  })

  it('checks what each broker needs', () => {
    expect(eventConfigFromForm(form('Queue', { queue: 'orders' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'kafka', queue: 'orders' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'kafka', queue: 'orders', bootstrapServers: 'k:9092' })).value).toMatchObject({ broker: 'kafka', bootstrapServers: 'k:9092' })
    expect(eventConfigFromForm(form('Queue', { broker: 'kafka', queue: 'orders', bootstrapServers: 'k:9092', username: 'u' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'sqs', queue: 'https://sqs/q', username: 'AKIA', connectionSecret: 'aws' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'sqs', queue: 'https://sqs/q', username: 'AKIA', connectionSecret: 'aws', region: 'eu-west-1', batchSize: '11' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'rabbitmq', connectionSecret: 'amqp', queue: 'q', batchSize: '100' })).value.batchSize).toBe(100)
  })
})

describe('a file trigger', () => {
  const sftp = { host: 'sftp.example.com', username: 'drop', privateKeySecret: 'sftp-key', path: '/incoming' }

  it('sends SFTP settings', () => {
    expect(eventConfigFromForm(form('File', { ...sftp, pattern: '*.csv' })).value).toEqual({
      protocol: 'sftp', pattern: '*.csv', recursive: false, intervalSeconds: 60, maxFilesPerCheck: 50, afterProcessing: 'none',
      host: 'sftp.example.com', port: 22, username: 'drop', privateKeySecret: 'sftp-key', path: '/incoming',
    })
  })

  it('sends S3 settings without the SFTP ones', () => {
    const value = eventConfigFromForm(form('File', { ...sftp, protocol: 's3', bucket: 'b', accessKeyId: 'AKIA', secretKeySecret: 's3', serviceUrl: 'http://minio:9000' })).value

    expect(value).toMatchObject({ protocol: 's3', bucket: 'b', serviceUrl: 'http://minio:9000', forcePathStyle: true })
    expect(value.host).toBeUndefined()
    expect(value.path).toBeUndefined()
  })

  it('names what is wrong', () => {
    expect(eventConfigFromForm(form('File', { ...sftp, path: 'incoming' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('File', { ...sftp, privateKeySecret: '' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('File', { ...sftp, afterProcessing: 'move' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('File', { ...sftp, maxFilesPerCheck: '1001' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('File', { protocol: 's3', bucket: 'b', accessKeyId: 'AKIA', secretKeySecret: 's3' })).error).toBeTruthy()
  })
})

describe('a saved trigger', () => {
  it('fills the form and comes back the same', () => {
    const trigger = {
      name: 'Orders', kind: 'Polling', isEnabled: false, rateLimitPerMinute: 30,
      config: {
        intervalSeconds: 120, source: 'http', condition: '{{ input.response.status == 200 }}', inputTemplate: { id: '{{ input.response.body.id }}' },
        http: { url: 'https://api.example.com/orders', method: 'POST', headers: { Accept: 'application/json' }, secretHeaders: { Authorization: 'token' }, body: '{}', timeoutSeconds: 10 },
      },
    }
    const filled = eventFormFromTrigger(trigger)

    expect(filled).toMatchObject({ name: 'Orders', isEnabled: false, rateLimitPerMinute: '30', intervalSeconds: '120', method: 'POST', headers: [{ key: 'Accept', value: 'application/json' }] })
    expect(eventTriggerPayload(filled).value).toEqual({ name: 'Orders', kind: 'Polling', isEnabled: false, rateLimitPerMinute: 30, config: trigger.config })
  })

  it('keeps the values of other kinds as their form holds them', () => {
    const filled = eventFormFromTrigger({ name: 'Drop', kind: 'File', isEnabled: true, rateLimitPerMinute: 60, config: { protocol: 'sftp', port: 2222, recursive: true, host: 'h' } })

    expect(filled).toMatchObject({ port: '2222', recursive: true, host: 'h', pattern: '*' })
  })
})

describe('the state of a trigger', () => {
  it('shows off, error, running or waiting', () => {
    expect(triggerState({ kind: 'Queue', isEnabled: false, lastError: 'x' }).tone).toBe('off')
    expect(triggerState({ kind: 'Queue', isEnabled: true, lastError: 'x' }).tone).toBe('error')
    expect(triggerState({ kind: 'Queue', isEnabled: true, isActive: true }).tone).toBe('active')
    expect(triggerState({ kind: 'Email', isEnabled: true }).tone).toBe('idle')
    expect(triggerState({ kind: 'Webhook', isEnabled: true })).toEqual({ tone: 'active', label: 'listening' })
    expect(triggerState({ kind: 'Webhook', isEnabled: false }).tone).toBe('off')
  })

  it('names its source in a few words', () => {
    expect(triggerSource({ kind: 'Queue', config: { broker: 'kafka', queue: 'orders' } })).toBe('kafka: orders')
    expect(triggerSource({ kind: 'Polling', config: { source: 'http', http: { url: 'https://x' } } })).toBe('GET https://x')
    expect(triggerSource({ kind: 'File', config: { protocol: 's3', bucket: 'b', prefix: 'in/', pattern: '*.csv' } })).toBe('s3://b/in/*.csv')
  })
})

describe('the new queue brokers', () => {
  it('needs an mqtt or nats address and keeps the fields of the broker only', () => {
    expect(eventConfigFromForm(form('Queue', { broker: 'mqtt', queue: 'sensors/#', url: 'http://x' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'mqtt', queue: 'sensors/#', url: 'mqtt://b:1883', qos: '3' })).error).toBeTruthy()

    const mqtt = eventConfigFromForm(form('Queue', { broker: 'mqtt', queue: 'sensors/#', url: 'mqtt://b:1883', qos: '2', region: 'ignored' })).value

    expect(mqtt).toMatchObject({ broker: 'mqtt', url: 'mqtt://b:1883', qos: 2, queue: 'sensors/#' })
    expect(mqtt.region).toBeUndefined()

    expect(eventConfigFromForm(form('Queue', { broker: 'nats', queue: 'orders.*', url: 'nats://n:4222', stream: 'bad name' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'nats', queue: 'orders.*', url: 'nats://n:4222', groupId: 'core.group' })).value).toMatchObject({ groupId: 'core.group' })
    expect(eventConfigFromForm(form('Queue', { broker: 'nats', queue: 'orders.*', url: 'nats://n:4222', stream: 'ORDERS' })).value).toMatchObject({ stream: 'ORDERS' })
  })

  it('needs a redis connection, and a pubsub project with a key or an emulator', () => {
    expect(eventConfigFromForm(form('Queue', { broker: 'redisStreams', queue: 'events' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'redisStreams', queue: 'events', connectionSecret: 'redis' })).value).toMatchObject({ connectionSecret: 'redis' })
    expect(eventConfigFromForm(form('Queue', { broker: 'pubsub', queue: 'sub' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'pubsub', queue: 'sub', projectId: 'p' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Queue', { broker: 'pubsub', queue: 'sub', projectId: 'p', serviceUrl: 'http://localhost:8085' })).value)
      .toMatchObject({ projectId: 'p', serviceUrl: 'http://localhost:8085' })
  })
})

describe('the cloud file sources', () => {
  it('names the container or bucket and the secret, and an emulator only for gcs', () => {
    expect(eventConfigFromForm(form('File', { protocol: 'azureBlob', connectionSecret: 's' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('File', { protocol: 'azureBlob', bucket: 'in' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('File', { protocol: 'azureBlob', bucket: 'in', connectionSecret: 's', serviceUrl: 'http://x' })).value)
      .toMatchObject({ protocol: 'azureBlob', bucket: 'in', connectionSecret: 's' })
    expect(eventConfigFromForm(form('File', { protocol: 'azureBlob', bucket: 'in', connectionSecret: 's', serviceUrl: 'http://x' })).value.serviceUrl).toBeUndefined()
    expect(eventConfigFromForm(form('File', { protocol: 'gcs', bucket: 'in', serviceUrl: 'http://localhost:4443' })).value).toMatchObject({ protocol: 'gcs', serviceUrl: 'http://localhost:4443' })
    expect(triggerSource({ kind: 'File', config: { protocol: 'gcs', bucket: 'b', prefix: 'in/', pattern: '*.csv' } })).toBe('gs://b/in/*.csv')
  })
})

describe('a database trigger', () => {
  it('needs the connection secret and valid tables', () => {
    expect(eventConfigFromForm(form('Database', { tables: ['orders'] })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Database', { connectionSecret: 'pg', tables: ['', ' '] })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Database', { connectionSecret: 'pg', tables: ['bad name'] })).error).toBeTruthy()
    expect(eventConfigFromForm(form('Database', { connectionSecret: 'pg', tables: ['orders'], slot: 'Bad' })).error).toBeTruthy()
  })

  it('sends the tables, the chosen operations and the stream settings', () => {
    const value = eventConfigFromForm(form('Database', { connectionSecret: 'pg', tables: ['public.orders', '', 'items '], operations: ['insert'], batchSize: '20' })).value

    expect(value).toEqual({ engine: 'postgres', connectionSecret: 'pg', tables: ['public.orders', 'items'], operations: ['insert'], mode: 'perMessage', batchSize: 20, maxConcurrentRuns: 5 })
    expect(eventConfigFromForm(form('Database', { connectionSecret: 'pg', tables: ['t'] })).value.operations).toBeUndefined()
    expect(triggerSource({ kind: 'Database', config: { tables: ['a', 'b'], operations: ['delete'] } })).toBe('postgres: a, b · delete')
  })
})

describe('a websocket trigger', () => {
  it('needs a ws address and sane reconnect waits', () => {
    expect(eventConfigFromForm(form('WebSocket', { url: 'https://x' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('WebSocket', { url: 'wss://x', reconnectMinSeconds: '10', reconnectMaxSeconds: '5' })).error).toBeTruthy()
    expect(eventConfigFromForm(form('WebSocket', { url: 'wss://x', secretHeaders: [{ key: 'Authorization', value: '' }] })).error).toBeTruthy()
  })

  it('sends headers, the messages to send on connect and the waits', () => {
    const value = eventConfigFromForm(form('WebSocket', {
      url: 'wss://stream.example.com', headers: [{ key: 'X-App', value: 'm' }], secretHeaders: [{ key: 'Authorization', value: 'token ' }],
      initialMessages: ['{"op":"sub"}', ' '], subprotocol: 'v1',
    })).value

    expect(value).toMatchObject({
      url: 'wss://stream.example.com', headers: { 'X-App': 'm' }, secretHeaders: { Authorization: 'token' }, initialMessages: ['{"op":"sub"}'],
      subprotocol: 'v1', reconnectMinSeconds: 1, reconnectMaxSeconds: 60, mode: 'perMessage', bodyFormat: 'json',
    })
  })

  it('reads its headers back as rows', () => {
    const back = eventFormFromTrigger({ kind: 'WebSocket', name: 'w', config: { url: 'wss://x', headers: { A: '1' }, secretHeaders: { B: 's' }, initialMessages: ['hi'] } })

    expect(back.headers).toEqual([{ key: 'A', value: '1' }])
    expect(back.secretHeaders).toEqual([{ key: 'B', value: 's' }])
    expect(back.initialMessages).toEqual(['hi'])
  })
})
