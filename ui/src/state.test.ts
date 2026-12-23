import { describe, expect, it } from 'vitest'
import type { ActiveAlertDto, AlertDto, DashboardEvent, InsightsDto, Limits, MessageHandled, ServerState, StatsDto, StorageDto } from './events'
import { emptyHistory } from './operations/history'
import {
  ALERT_HISTORY,
  PRESSURE_HISTORY,
  initialState,
  isChannelFull,
  isSeverePressure,
  reduce,
  type Action,
  type ScreenState,
} from './state'

const limits: Limits = {
  pressure: 100,
  vibrationWarning: 2.8,
  vibrationCritical: 7.1,
  temperatureWarning: 80,
  temperatureCritical: 95,
  flowLow: 150,
}

const serverState: ServerState = {
  running: true,
  devices: [
    { deviceId: 'pump-1', name: 'Intake A' },
    { deviceId: 'pump-2', name: 'Intake B' },
    { deviceId: 'pump-3', name: 'Filter feed' },
    { deviceId: 'pump-4', name: 'High service' },
  ],
  pressureThreshold: 100,
  silenceTimeoutSeconds: 5,
  capacity: 50,
  consumerDelayMs: 0,
  consumerPaused: false,
  ingest: 'simulator',
  demo: false,
  activeAlerts: [],
  limits,
}

const zeroStats: StatsDto = { readingsProcessed: 0, alertsRaised: 0, readingsDropped: 0, messagesFailed: 0 }

function alert(detail: string): AlertDto {
  return { type: 'pressureHigh', severity: 'critical', deviceId: 'pump-1', timestamp: '2026-01-01T00:00:00+00:00', detail }
}

function reading(overrides: Partial<MessageHandled> & { pressure?: number; sequenceNumber?: number } = {}): MessageHandled {
  const { pressure = 70, sequenceNumber = 1, ...rest } = overrides
  return {
    type: 'message-handled',
    kind: 'reading',
    reading: { deviceId: 'pump-1', timestamp: '2026-01-01T00:00:00+00:00', pressure, temperature: 40, flow: 400, vibration: 1, motorCurrent: 42, sequenceNumber },
    waitedMs: 2,
    alerts: [],
    devices: [{ deviceId: 'pump-1', highestSequence: sequenceNumber, quietSeconds: 0, silenceAlerted: false }],
    activeAlerts: [],
    channelDepth: 3,
    stats: { ...zeroStats, readingsProcessed: sequenceNumber },
    ...rest,
  }
}

const loaded: ScreenState = reduce(initialState, { type: 'server-state', state: serverState })

/** A screen that has just connected to a running host. */
function connected(): ScreenState {
  return reduce(initialState, { type: 'server-state', state: serverState })
}

function deepFreeze<T>(value: T): T {
  if (value !== null && typeof value === 'object') {
    Object.values(value).forEach(deepFreeze)
    Object.freeze(value)
  }
  return value
}

describe('reduce', () => {
  it('loading server state fills in the settings and one empty pump per device', () => {
    expect(loaded).toEqual({
      connected: true,
      running: true,
      pressureThreshold: 100,
      silenceTimeoutSeconds: 5,
      capacity: 50,
      consumerDelayMs: 0,
      consumerPaused: false,
      pumps: [
        { deviceId: 'pump-1', name: 'Intake A', pressures: [] },
        { deviceId: 'pump-2', name: 'Intake B', pressures: [] },
        { deviceId: 'pump-3', name: 'Filter feed', pressures: [] },
        { deviceId: 'pump-4', name: 'High service', pressures: [] },
      ],
      channelDepth: 0,
      handledCount: 0,
      detector: [],
      activeAlerts: [],
      alerts: [],
      stats: zeroStats,
      shutdownSteps: [],
      ingest: 'simulator',
      demo: false,
      limits,
      history: emptyHistory(5),
    })
  })

  it('loading server state clears everything from the previous run except the charts', () => {
    let state = reduce(loaded, reading({ alerts: [alert('a')] }))
    state = reduce(state, { type: 'shutdown-step', step: 'cancelRequested' })
    state = reduce(state, { type: 'run-stopped', stats: null, failure: 'it broke' })

    expect(reduce(state, { type: 'server-state', state: serverState })).toEqual({ ...loaded, history: state.history })
    expect(state.history.series['pump-1']).toHaveLength(1)
  })

  it('a reading updates its pump and appends its pressure', () => {
    const event = reading({ pressure: 72.5, sequenceNumber: 4 })

    const state = reduce(loaded, event)

    expect(state.pumps[0]).toEqual({ deviceId: 'pump-1', name: 'Intake A', lastReading: event.reading, pressures: [72.5] })
    expect(state.pumps[1]).toEqual({ deviceId: 'pump-2', name: 'Intake B', pressures: [] })
    expect(state.channelDepth).toBe(3)
    expect(state.detector).toEqual(event.devices)
    expect(state.stats).toEqual(event.stats)
    expect(state.lastHandled).toEqual({ kind: 'reading', deviceId: 'pump-1', waitedMs: 2 })
    expect(state.handledCount).toBe(1)
  })

  it('a pump keeps its name when its readings arrive', () => {
    const state = reduce(loaded, reading())

    expect(state.pumps[0]!.name).toBe('Intake A')
  })

  it('a reading from a device that was not listed adds a pump with no name', () => {
    const event = reading()
    event.reading!.deviceId = 'pump-9'

    const state = reduce(loaded, event)

    expect(state.pumps.map((p) => p.deviceId)).toEqual(['pump-1', 'pump-2', 'pump-3', 'pump-4', 'pump-9'])
    expect(state.pumps[4].name).toBe('')
    expect(state.pumps[4].pressures).toEqual([70])
  })

  it('pressure history keeps the newest 30', () => {
    let state = loaded
    for (let pressure = 1; pressure <= PRESSURE_HISTORY + 1; pressure++) {
      state = reduce(state, reading({ pressure }))
    }

    expect(state.pumps[0].pressures).toEqual(Array.from({ length: 30 }, (_, i) => i + 2))
  })

  it('alerts are newest first and capped at 100', () => {
    let state = loaded
    for (let n = 1; n <= ALERT_HISTORY + 1; n++) {
      state = reduce(state, reading({ alerts: [alert(`alert ${n}`)] }))
    }

    expect(state.alerts).toHaveLength(100)
    expect(state.alerts[0].detail).toBe('alert 101')
    expect(state.alerts[99].detail).toBe('alert 2')
  })

  it('alerts from one message keep their order ahead of older alerts', () => {
    let state = reduce(loaded, reading({ alerts: [alert('old')] }))
    state = reduce(state, reading({ alerts: [alert('first'), alert('second')] }))

    expect(state.alerts.map((a) => a.detail)).toEqual(['first', 'second', 'old'])
  })

  it('a pressure alert keeps the pressure of the reading that raised it', () => {
    const state = reduce(loaded, reading({ pressure: 130, alerts: [alert('high')] }))

    expect(state.alerts).toEqual([{ ...alert('high'), pressure: 130 }])
  })

  it('an alert of another type keeps no pressure', () => {
    const outOfOrder: AlertDto = { ...alert('late'), type: 'outOfOrder' }

    const state = reduce(loaded, reading({ pressure: 130, alerts: [outOfOrder] }))

    expect(state.alerts).toEqual([outOfOrder])
  })

  it('a tick updates the detector and depth but no pump', () => {
    const tick: MessageHandled = {
      type: 'message-handled',
      kind: 'tick',
      reading: null,
      waitedMs: 1,
      alerts: [],
      devices: [{ deviceId: 'pump-4', highestSequence: 25, quietSeconds: 5.6, silenceAlerted: true }],
      activeAlerts: [{ deviceId: 'pump-4', type: 'deviceSilent', severity: 'critical', acknowledged: false }],
      channelDepth: 7,
      stats: zeroStats,
    }

    const state = reduce(loaded, tick)

    expect(state.pumps).toEqual(loaded.pumps)
    expect(state.detector).toEqual(tick.devices)
    expect(state.activeAlerts).toEqual(tick.activeAlerts)
    expect(state.channelDepth).toBe(7)
    expect(state.lastHandled).toEqual({ kind: 'tick', waitedMs: 1 })
  })

  it('a dropped reading updates only the dropped total', () => {
    const state = reduce(loaded, { type: 'reading-dropped', deviceId: 'pump-1', sequenceNumber: 9, droppedTotal: 4 })

    expect(state).toEqual({ ...loaded, stats: { ...zeroStats, readingsDropped: 4 } })
  })

  it('a later handled message does not lower the dropped total', () => {
    let state = reduce(loaded, { type: 'reading-dropped', deviceId: 'pump-1', sequenceNumber: 9, droppedTotal: 4 })
    state = reduce(state, reading({ stats: { ...zeroStats, readingsProcessed: 1, readingsDropped: 3 } }))

    expect(state.stats.readingsDropped).toBe(4)
  })

  it('a consumer delay change is recorded', () => {
    expect(reduce(loaded, { type: 'consumer-delay-changed', milliseconds: 500 }).consumerDelayMs).toBe(500)
  })

  it('a consumer pause change is recorded', () => {
    expect(reduce(loaded, { type: 'consumer-pause-changed', paused: true }).consumerPaused).toBe(true)
  })

  it('a resume clears the paused flag', () => {
    const paused = reduce(loaded, { type: 'consumer-pause-changed', paused: true })

    expect(reduce(paused, { type: 'consumer-pause-changed', paused: false }).consumerPaused).toBe(false)
  })

  it('loading server state while paused shows it paused', () => {
    const state = reduce(initialState, { type: 'server-state', state: { ...serverState, consumerPaused: true } })

    expect(state.consumerPaused).toBe(true)
  })

  it('run started clears the paused flag', () => {
    const paused = reduce(loaded, { type: 'consumer-pause-changed', paused: true })

    const state = reduce(paused, {
      type: 'run-started',
      devices: [{ deviceId: 'pump-1', name: 'Intake A' }],
      pressureThreshold: 100,
      silenceTimeoutSeconds: 5,
      capacity: 50,
      consumerDelayMs: 0,
    })

    expect(state.consumerPaused).toBe(false)
  })

  it('shutdown steps accumulate in order', () => {
    let state = reduce(loaded, { type: 'shutdown-step', step: 'cancelRequested' })
    state = reduce(state, { type: 'shutdown-step', step: 'producersStopped' })

    expect(state.shutdownSteps).toEqual(['cancelRequested', 'producersStopped'])
  })

  it('run stopped records the final stats', () => {
    const stats: StatsDto = { readingsProcessed: 352, alertsRaised: 12, readingsDropped: 0, messagesFailed: 0 }

    const state = reduce(loaded, { type: 'run-stopped', stats, failure: null })

    expect(state).toEqual({ ...loaded, running: false, stats })
  })

  it('run stopped with a failure keeps the last stats and records the failure', () => {
    const before = reduce(loaded, reading({ sequenceNumber: 6 }))

    const state = reduce(before, { type: 'run-stopped', stats: null, failure: 'it broke' })

    expect(state).toEqual({ ...before, running: false, failure: 'it broke' })
  })

  it('run started resets the screen and marks it running', () => {
    const beforeRestart = reduce(loaded, reading({ alerts: [alert('a')] }))
    let state = reduce(beforeRestart, { type: 'run-stopped', stats: null, failure: 'it broke' })

    state = reduce(state, {
      type: 'run-started',
      devices: [{ deviceId: 'pump-1', name: 'Intake A' }],
      pressureThreshold: 90,
      silenceTimeoutSeconds: 3,
      capacity: 10,
      consumerDelayMs: 200,
    })

    expect(state).toEqual({
      ...loaded,
      pressureThreshold: 90,
      silenceTimeoutSeconds: 3,
      capacity: 10,
      consumerDelayMs: 200,
      pumps: [{ deviceId: 'pump-1', name: 'Intake A', pressures: [] }],
      // The charts span runs, so the reading and the alert from before the restart are still on them.
      history: beforeRestart.history,
    })
  })

  it('disconnected only clears the connected flag', () => {
    const before = reduce(loaded, reading())

    expect(reduce(before, { type: 'disconnected' })).toEqual({ ...before, connected: false })
  })

  it('each handled message replaces the active alerts', () => {
    const vibration: ActiveAlertDto = { deviceId: 'pump-1', type: 'vibrationHigh', severity: 'warning', acknowledged: false }
    let state = reduce(loaded, reading({ activeAlerts: [vibration] }))
    expect(state.activeAlerts).toEqual([vibration])

    state = reduce(state, reading({ sequenceNumber: 2 }))

    expect(state.activeAlerts).toEqual([])
  })

  it('an acknowledgement marks that pump and alert type only', () => {
    const vibration: ActiveAlertDto = { deviceId: 'pump-1', type: 'vibrationHigh', severity: 'warning', acknowledged: false }
    const heat: ActiveAlertDto = { deviceId: 'pump-1', type: 'temperatureHigh', severity: 'critical', acknowledged: false }
    const other: ActiveAlertDto = { deviceId: 'pump-2', type: 'vibrationHigh', severity: 'warning', acknowledged: false }
    const state = reduce(loaded, reading({ activeAlerts: [vibration, heat, other] }))

    const acknowledged = reduce(state, { type: 'alert-acknowledged', deviceId: 'pump-1', alertType: 'vibrationHigh' })

    expect(acknowledged.activeAlerts).toEqual([{ ...vibration, acknowledged: true }, heat, other])
  })

  it('a page that connects mid run starts with the alerts that are already active', () => {
    const flow: ActiveAlertDto = { deviceId: 'pump-3', type: 'flowLow', severity: 'critical', acknowledged: true }

    const state = reduce(initialState, { type: 'server-state', state: { ...serverState, activeAlerts: [flow] } })

    expect(state.activeAlerts).toEqual([flow])
  })

  it('a new run starts with nothing active', () => {
    const flow: ActiveAlertDto = { deviceId: 'pump-3', type: 'flowLow', severity: 'critical', acknowledged: false }
    const state = reduce(loaded, reading({ activeAlerts: [flow] }))

    const restarted = reduce(state, {
      type: 'run-started',
      devices: [{ deviceId: 'pump-1', name: 'Intake A' }],
      pressureThreshold: 100,
      silenceTimeoutSeconds: 5,
      capacity: 50,
      consumerDelayMs: 0,
    })

    expect(restarted.activeAlerts).toEqual([])
  })

  it('a fault request leaves the state as it was', () => {
    expect(reduce(loaded, { type: 'fault-requested', deviceId: 'pump-1', fault: 'pressureSpike' })).toBe(loaded)
  })

  it('the input state is not mutated', () => {
    const events: DashboardEvent[] = [
      reading({ alerts: [alert('a')] }),
      { type: 'reading-dropped', deviceId: 'pump-1', sequenceNumber: 1, droppedTotal: 1 },
      { type: 'fault-requested', deviceId: 'pump-1', fault: 'silence' },
      { type: 'consumer-delay-changed', milliseconds: 100 },
      { type: 'shutdown-step', step: 'writerCompleted' },
      { type: 'run-stopped', stats: zeroStats, failure: null },
      { type: 'run-started', devices: [{ deviceId: 'pump-1', name: 'Intake A' }], pressureThreshold: 100, silenceTimeoutSeconds: 5, capacity: 50, consumerDelayMs: 0 },
    ]
    const actions: Action[] = [...events, { type: 'disconnected' }, { type: 'server-state', state: serverState }]
    const frozen = deepFreeze(reduce(loaded, reading()))

    for (const action of actions) {
      expect(() => reduce(frozen, deepFreeze(action))).not.toThrow()
    }
  })
})

describe('alert history and storage', () => {
  const storage: StorageDto = {
    enabled: true,
    readingsWritten: 12,
    alertsWritten: 1,
    rowsDropped: 0,
    failedWrites: 0,
    lastError: null,
  }

  it('adds stored alerts below the live ones and marks them as earlier', () => {
    const live = reduce(connected(), reading({ alerts: [alert('live')] }))

    const state = reduce(live, { type: 'alert-history', alerts: [alert('stored')] })

    expect(state.alerts.map((a) => [a.detail, a.earlier])).toEqual([
      ['live', undefined],
      ['stored', true],
    ])
  })

  it('skips a stored alert that is already on screen, whatever precision its time was written with', () => {
    const liveAlert: AlertDto = { ...alert('same'), timestamp: '2026-01-01T00:00:00.1234567+00:00' }
    const storedAlert: AlertDto = { ...alert('same'), timestamp: '2026-01-01T00:00:00.123456+00:00' }
    const live = reduce(connected(), reading({ alerts: [liveAlert] }))

    const state = reduce(live, { type: 'alert-history', alerts: [storedAlert] })

    expect(state.alerts).toHaveLength(1)
    expect(state.alerts[0].earlier).toBeUndefined()
  })

  it('reads the pressure of a stored pressure alert from its text, so a severe one is still drawn in red', () => {
    const stored: AlertDto = { ...alert('pressure 130.0 psi is above 100.0') }

    const state = reduce(connected(), { type: 'alert-history', alerts: [stored] })

    expect(state.alerts[0].pressure).toBe(130)
    expect(isSeverePressure(state.alerts[0])).toBe(true)
  })

  it('remembers where readings come from, and that the page is public, when a new run resets the rest of the screen', () => {
    const overMqtt = reduce(initialState, {
      type: 'server-state',
      state: { ...serverState, ingest: 'mqtt', demo: true },
    })

    const state = reduce(overMqtt, {
      type: 'run-started',
      devices: [{ deviceId: 'pump-1', name: 'Intake A' }],
      pressureThreshold: 100,
      silenceTimeoutSeconds: 5,
      capacity: 50,
      consumerDelayMs: 0,
    })

    expect(state.ingest).toBe('mqtt')
    expect(state.demo).toBe(true)
  })

  it('keeps what is known about storage when a new run resets the rest of the screen', () => {
    const withStorage = reduce(connected(), { type: 'storage', storage })

    const state = reduce(withStorage, {
      type: 'run-started',
      devices: [{ deviceId: 'pump-1', name: 'Intake A' }],
      pressureThreshold: 100,
      silenceTimeoutSeconds: 5,
      capacity: 50,
      consumerDelayMs: 0,
    })

    expect(state.storage).toEqual(storage)
  })
})

describe('isChannelFull', () => {
  // The depth is counted just after the consumer has taken a message, so a full channel reports one less than its capacity.
  it.each([
    [49, 50, true],
    [50, 50, true],
    [48, 50, false],
    [0, 50, false],
    [0, 1, false],
    [0, 0, false],
  ])('depth %i of capacity %i is full: %s', (depth, capacity, expected) => {
    expect(isChannelFull(depth, capacity)).toBe(expected)
  })
})

describe('isSeverePressure', () => {
  it.each([
    [130, true],
    [130.1, true],
    [129.9, false],
    [100.1, false],
  ])('a pressure alert at %f psi is severe: %s', (pressure, expected) => {
    expect(isSeverePressure({ ...alert('high'), pressure })).toBe(expected)
  })

  it('an alert with no pressure is not severe', () => {
    expect(isSeverePressure({ ...alert('late'), type: 'outOfOrder' })).toBe(false)
  })
})

describe('insights and chart history', () => {
  const insights: InsightsDto = {
    trendHits: 1,
    trendMisses: 0,
    trendPending: 0,
    averageLeadSeconds: 8,
    lastLeadSeconds: 8,
    acknowledged: 0,
    averageAcknowledgeSeconds: null,
    unacknowledgedCritical: 1,
    unacknowledgedWarning: 0,
    conditionsEnded: 0,
    averageConditionSeconds: null,
  }

  it('keeps the last answer about the alerting, and keeps it when a new run resets the screen', () => {
    let state = reduce(connected(), { type: 'insights', insights })
    state = reduce(state, {
      type: 'run-started',
      devices: [{ deviceId: 'pump-1', name: 'Intake A' }],
      pressureThreshold: 100,
      silenceTimeoutSeconds: 5,
      capacity: 50,
      consumerDelayMs: 0,
    })

    expect(state.insights).toEqual(insights)
    expect(state.limits).toEqual(limits)
  })

  it('a handled reading and its alerts are added to the charts', () => {
    const raised = alert('pressure 130.0 psi is above 100.0')

    const state = reduce(connected(), reading({ pressure: 130, alerts: [raised] }))

    expect(state.history.series).toEqual({
      'pump-1': [{ t: Date.parse('2026-01-01T00:00:00Z'), pressure: 130, temperature: 40, flow: 400, vibration: 1 }],
    })
    expect(state.history.alerts).toEqual([raised])
  })

  it('a tick adds nothing to the charts', () => {
    const before = connected()

    const state = reduce(before, { ...reading(), kind: 'tick', reading: null })

    expect(state.history).toBe(before.history)
  })

  it('choosing a time span changes the span and the size of a point', () => {
    const state = reduce(connected(), { type: 'history-range', minutes: 120 })

    expect([state.history.minutes, state.history.bucketSeconds]).toEqual([120, 30])
  })

  it('stored history is merged in when it arrives', () => {
    const t = Date.parse('2026-01-01T00:00:00Z')

    const state = reduce(connected(), {
      type: 'history-loaded',
      minutes: 5,
      history: {
        stored: true,
        bucketSeconds: 2,
        series: [{ deviceId: 'pump-1', points: [{ t, pressure: 71, temperature: 40, flow: 400, vibration: 1 }] }],
        alerts: [],
      },
    })

    expect(state.history.series['pump-1']).toEqual([{ t, pressure: 71, temperature: 40, flow: 400, vibration: 1 }])
  })
})
