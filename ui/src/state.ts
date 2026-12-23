import { sameAlert } from './alerts'
import type {
  ActiveAlertDto,
  AlertDto,
  DashboardEvent,
  DeviceDto,
  DeviceInfo,
  HistoryDto,
  InsightsDto,
  Limits,
  MessageHandled,
  ReadingDto,
  ServerState,
  ShutdownStep,
  StatsDto,
  StorageDto,
} from './events'
import { DEFAULT_RANGE, emptyHistory, withAlerts, withRange, withReading as historyWithReading, withStored, type History } from './operations/history'

export const PRESSURE_HISTORY = 30
export const ALERT_HISTORY = 100
/** A pressure alert at or above this many psi is drawn in red. */
export const SEVERE_PRESSURE = 130

/** An alert as the screen keeps it. A pressure alert also carries the pressure of the reading that raised it. */
export interface ScreenAlert extends AlertDto {
  pressure?: number
  /** True for an alert read back from the database: it was raised before this page connected. */
  earlier?: true
}

export interface PumpState {
  deviceId: string
  /** What the plant calls the pump. Empty for a device the host did not list. */
  name: string
  lastReading?: ReadingDto
  /** Oldest first, at most PRESSURE_HISTORY values. */
  pressures: number[]
}

/** Everything the page draws. It is rebuilt from events, so the page holds no other copy of the app's state. */
export interface ScreenState {
  connected: boolean
  running: boolean
  pressureThreshold: number
  silenceTimeoutSeconds: number
  capacity: number
  consumerDelayMs: number
  /** While true the consumer is held and reads nothing from the channel. */
  consumerPaused: boolean
  pumps: PumpState[]
  channelDepth: number
  lastHandled?: { kind: 'reading' | 'tick'; deviceId?: string; waitedMs: number }
  /** Goes up by one per handled message. Components use it to restart their animations. */
  handledCount: number
  detector: DeviceDto[]
  /** The conditions that hold right now, as of the last handled message. */
  activeAlerts: ActiveAlertDto[]
  /** Newest first, at most ALERT_HISTORY alerts. */
  alerts: ScreenAlert[]
  stats: StatsDto
  shutdownSteps: ShutdownStep[]
  failure?: string
  /** Where the host takes its readings from. It is fixed for as long as the host runs. */
  ingest: 'simulator' | 'mqtt'
  /** True when this is a shared public page. */
  demo: boolean
  /** What the host last said about its database. Undefined until the first answer. */
  storage?: StorageDto
  /** The limits the detector alerts on. All zero until the host has answered. */
  limits: Limits
  /** How the alerting has done since the host started. Undefined until the first answer. */
  insights?: InsightsDto
  /** What the trend charts draw. */
  history: History
}

export type Action =
  | { type: 'server-state'; state: ServerState }
  | { type: 'disconnected' }
  | { type: 'alert-history'; alerts: AlertDto[] }
  | { type: 'storage'; storage: StorageDto }
  | { type: 'insights'; insights: InsightsDto }
  | { type: 'history-range'; minutes: number }
  | { type: 'history-loaded'; minutes: number; history: HistoryDto }
  | DashboardEvent

const zeroStats: StatsDto = { readingsProcessed: 0, alertsRaised: 0, readingsDropped: 0, messagesFailed: 0 }

export const initialState: ScreenState = {
  connected: false,
  running: false,
  pressureThreshold: 0,
  silenceTimeoutSeconds: 0,
  capacity: 0,
  consumerDelayMs: 0,
  consumerPaused: false,
  pumps: [],
  channelDepth: 0,
  handledCount: 0,
  detector: [],
  activeAlerts: [],
  alerts: [],
  stats: zeroStats,
  shutdownSteps: [],
  ingest: 'simulator',
  demo: false,
  limits: {
    pressure: 0,
    vibrationWarning: 0,
    vibrationCritical: 0,
    temperatureWarning: 0,
    temperatureCritical: 0,
    flowLow: 0,
  },
  history: emptyHistory(DEFAULT_RANGE),
}

interface Settings {
  devices: DeviceInfo[]
  pressureThreshold: number
  silenceTimeoutSeconds: number
  capacity: number
  consumerDelayMs: number
}

/** A screen with the given settings and nothing left over from an earlier run. */
function freshScreen(connected: boolean, running: boolean, settings: Settings): ScreenState {
  return {
    ...initialState,
    connected,
    running,
    pressureThreshold: settings.pressureThreshold,
    silenceTimeoutSeconds: settings.silenceTimeoutSeconds,
    capacity: settings.capacity,
    consumerDelayMs: settings.consumerDelayMs,
    pumps: settings.devices.map(({ deviceId, name }) => ({ deviceId, name, pressures: [] })),
  }
}

/**
 * What carries over when the rest of the screen is reset for a new run. The database, the alerting's
 * record, and the charts' history all outlive a run, and the limits are fixed for as long as the host runs.
 */
function keepAcrossRuns(state: ScreenState): Partial<ScreenState> {
  return {
    limits: state.limits,
    history: state.history,
    ...(state.storage === undefined ? {} : { storage: state.storage }),
    ...(state.insights === undefined ? {} : { insights: state.insights }),
  }
}

function withReading(pumps: PumpState[], reading: ReadingDto): PumpState[] {
  const known = pumps.some((pump) => pump.deviceId === reading.deviceId)
  const all = known ? pumps : [...pumps, { deviceId: reading.deviceId, name: '', pressures: [] }]

  return all.map((pump) =>
    pump.deviceId === reading.deviceId
      ? {
          deviceId: pump.deviceId,
          name: pump.name,
          lastReading: reading,
          pressures: [...pump.pressures, reading.pressure].slice(-PRESSURE_HISTORY),
        }
      : pump,
  )
}

function handled(state: ScreenState, event: MessageHandled): ScreenState {
  return {
    ...state,
    channelDepth: event.channelDepth,
    detector: event.devices,
    activeAlerts: event.activeAlerts,
    // A drop is reported from a producer thread and can arrive before or after the handled message that
    // already counts it, so the dropped total never goes down.
    stats: { ...event.stats, readingsDropped: Math.max(event.stats.readingsDropped, state.stats.readingsDropped) },
    lastHandled:
      event.reading === null
        ? { kind: event.kind, waitedMs: event.waitedMs }
        : { kind: event.kind, deviceId: event.reading.deviceId, waitedMs: event.waitedMs },
    handledCount: state.handledCount + 1,
    alerts: [...event.alerts.map((alert) => withPressure(alert, event.reading)), ...state.alerts].slice(
      0,
      ALERT_HISTORY,
    ),
    pumps: event.reading === null ? state.pumps : withReading(state.pumps, event.reading),
    history: withAlerts(
      event.reading === null ? state.history : historyWithReading(state.history, event.reading),
      event.alerts,
    ),
  }
}

function withPressure(alert: AlertDto, reading: ReadingDto | null): ScreenAlert {
  return alert.type === 'pressureHigh' && reading !== null ? { ...alert, pressure: reading.pressure } : alert
}

/** The pressure a pressure alert's text reports, such as 130 in "pressure 130.0 psi is above 100.0". */
function pressureIn(detail: string): number | undefined {
  const match = /^pressure (\d+(?:\.\d+)?) psi/.exec(detail)
  return match === null ? undefined : Number(match[1])
}

/**
 * Adds stored alerts below the live ones. A stored alert that is already on screen is skipped, because
 * an alert raised while the page was connecting arrives both ways.
 */
function withHistory(state: ScreenState, history: AlertDto[]): ScreenState {
  const earlier: ScreenAlert[] = history
    .filter((stored) => !state.alerts.some((live) => sameAlert(live, stored)))
    .map((stored) => {
      const pressure = stored.type === 'pressureHigh' ? pressureIn(stored.detail) : undefined
      return pressure === undefined ? { ...stored, earlier: true } : { ...stored, earlier: true, pressure }
    })

  return { ...state, alerts: [...state.alerts, ...earlier].slice(0, ALERT_HISTORY) }
}

/** Whether an alert is a pressure alert at or above SEVERE_PRESSURE. Alerts of other types carry no pressure. */
export function isSeverePressure(alert: ScreenAlert): boolean {
  return alert.pressure !== undefined && alert.pressure >= SEVERE_PRESSURE
}

/**
 * Whether the channel has no room left. The depth is counted just after the consumer has taken a message
 * out, so a channel that is full for the producers reports one less than its capacity.
 */
export function isChannelFull(depth: number, capacity: number): boolean {
  return depth > 0 && depth >= capacity - 1
}

/** Folds one event into the screen state. Pure: it never changes the state it is given. */
export function reduce(state: ScreenState, action: Action): ScreenState {
  switch (action.type) {
    case 'server-state':
      return {
        ...freshScreen(true, action.state.running, action.state),
        consumerPaused: action.state.consumerPaused,
        activeAlerts: action.state.activeAlerts,
        ingest: action.state.ingest,
        demo: action.state.demo,
        ...keepAcrossRuns(state),
        limits: action.state.limits,
      }
    case 'disconnected':
      return { ...state, connected: false }
    case 'alert-history':
      return withHistory(state, action.alerts)
    case 'storage':
      return { ...state, storage: action.storage }
    case 'insights':
      return { ...state, insights: action.insights }
    case 'history-range':
      return { ...state, history: withRange(state.history, action.minutes) }
    case 'history-loaded':
      return { ...state, history: withStored(state.history, action.minutes, action.history) }
    case 'run-started':
      return { ...freshScreen(state.connected, true, action), ingest: state.ingest, demo: state.demo, ...keepAcrossRuns(state) }
    case 'message-handled':
      return handled(state, action)
    case 'reading-dropped':
      return { ...state, stats: { ...state.stats, readingsDropped: action.droppedTotal } }
    case 'alert-acknowledged':
      return {
        ...state,
        activeAlerts: state.activeAlerts.map((active) =>
          active.deviceId === action.deviceId && active.type === action.alertType
            ? { ...active, acknowledged: true }
            : active,
        ),
      }
    case 'consumer-delay-changed':
      return { ...state, consumerDelayMs: action.milliseconds }
    case 'consumer-pause-changed':
      return { ...state, consumerPaused: action.paused }
    case 'shutdown-step':
      return { ...state, shutdownSteps: [...state.shutdownSteps, action.step] }
    case 'run-stopped':
      return {
        ...state,
        running: false,
        stats: action.stats ?? state.stats,
        ...(action.failure === null ? {} : { failure: action.failure }),
      }
    case 'fault-requested':
      return state
  }
}
