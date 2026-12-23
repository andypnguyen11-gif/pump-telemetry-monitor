// The shapes the dashboard host sends. They mirror src/PumpTelemetry.Dashboard/DashboardEvents.cs,
// which writes camelCase property names and enums as camelCase strings.

export type AlertType =
  | 'pressureHigh'
  | 'outOfOrder'
  | 'deviceSilent'
  | 'vibrationHigh'
  | 'temperatureHigh'
  | 'flowLow'
  | 'trendWarning'
/** Critical needs someone now. A warning is worth a look. */
export type AlertSeverity = 'warning' | 'critical'
export type ShutdownStep = 'cancelRequested' | 'producersStopped' | 'writerCompleted' | 'consumerDrained'
export type Fault =
  | 'pressureSpike'
  | 'sequenceSwap'
  | 'silence'
  | 'bearingWear'
  | 'cavitation'
  | 'blockedDischarge'
  | 'dryRun'

/** A device's id, which is its plant tag, and the name the plant knows it by. The name can be empty. */
export interface DeviceInfo {
  deviceId: string
  name: string
}

/** One set of measurements from one pump. */
export interface ReadingDto {
  deviceId: string
  timestamp: string
  /** Discharge pressure, psi. */
  pressure: number
  /** Bearing temperature, °C. */
  temperature: number
  /** Gallons a minute. */
  flow: number
  /** mm/s RMS at the bearing housing. */
  vibration: number
  /** Amps. */
  motorCurrent: number
  sequenceNumber: number
}

export interface AlertDto {
  type: AlertType
  severity: AlertSeverity
  deviceId: string
  timestamp: string
  detail: string
}

/** What the detector knows about one device straight after a message was handled. */
export interface DeviceDto {
  deviceId: string
  highestSequence: number
  quietSeconds: number
  silenceAlerted: boolean
}

/** A condition that holds right now, as opposed to the moment its alert was raised. */
export interface ActiveAlertDto {
  deviceId: string
  type: AlertType
  severity: AlertSeverity
  /** True once someone has pressed Acknowledge. It lasts until the condition clears. */
  acknowledged: boolean
}

export interface StatsDto {
  readingsProcessed: number
  alertsRaised: number
  readingsDropped: number
  messagesFailed: number
}

export interface RunStarted {
  type: 'run-started'
  devices: DeviceInfo[]
  pressureThreshold: number
  silenceTimeoutSeconds: number
  capacity: number
  consumerDelayMs: number
}

export interface MessageHandled {
  type: 'message-handled'
  kind: 'reading' | 'tick'
  reading: ReadingDto | null
  waitedMs: number
  alerts: AlertDto[]
  devices: DeviceDto[]
  activeAlerts: ActiveAlertDto[]
  channelDepth: number
  stats: StatsDto
}

export interface ReadingDropped {
  type: 'reading-dropped'
  deviceId: string
  sequenceNumber: number
  droppedTotal: number
}

export interface FaultRequested {
  type: 'fault-requested'
  deviceId: string
  fault: Fault
}

export interface AlertAcknowledged {
  type: 'alert-acknowledged'
  deviceId: string
  alertType: AlertType
}

export interface ConsumerDelayChanged {
  type: 'consumer-delay-changed'
  milliseconds: number
}

export interface ConsumerPauseChanged {
  type: 'consumer-pause-changed'
  paused: boolean
}

export interface ShutdownStepEvent {
  type: 'shutdown-step'
  step: ShutdownStep
}

export interface RunStopped {
  type: 'run-stopped'
  stats: StatsDto | null
  failure: string | null
}

export type DashboardEvent =
  | RunStarted
  | MessageHandled
  | ReadingDropped
  | FaultRequested
  | AlertAcknowledged
  | ConsumerDelayChanged
  | ConsumerPauseChanged
  | ShutdownStepEvent
  | RunStopped

/** The limits the detector alerts on. A value must stay under each of them, except flow, which must stay over. */
export interface Limits {
  pressure: number
  vibrationWarning: number
  vibrationCritical: number
  temperatureWarning: number
  temperatureCritical: number
  flowLow: number
}

/** The answer from GET /api/insights: how the alerting has done since the host started. An average is null until there is something to average. */
export interface InsightsDto {
  trendHits: number
  trendMisses: number
  trendPending: number
  averageLeadSeconds: number | null
  lastLeadSeconds: number | null
  acknowledged: number
  averageAcknowledgeSeconds: number | null
  unacknowledgedCritical: number
  unacknowledgedWarning: number
  conditionsEnded: number
  averageConditionSeconds: number | null
}

/** One pump's worst values over one stretch of time. T is the start of the stretch, in milliseconds since 1970. */
export interface HistoryPoint {
  t: number
  pressure: number
  temperature: number
  flow: number
  vibration: number
}

/** The answer from GET /api/history. Stored is false when the host has no database. Alerts are newest first. */
export interface HistoryDto {
  stored: boolean
  bucketSeconds: number
  series: { deviceId: string; points: HistoryPoint[] }[]
  alerts: AlertDto[]
}

/** The answer from GET /api/state. */
export interface ServerState {
  running: boolean
  devices: DeviceInfo[]
  pressureThreshold: number
  silenceTimeoutSeconds: number
  capacity: number
  consumerDelayMs: number
  consumerPaused: boolean
  /** Where readings come from: simulators inside the host, or a separate device process over MQTT. */
  ingest: 'simulator' | 'mqtt'
  /** True on a public page, where the host undoes a pause, a stop, or a slowed consumer after a while. */
  demo: boolean
  activeAlerts: ActiveAlertDto[]
  limits: Limits
}

/** The answer from GET /api/storage. Enabled is false when the host runs without a database. */
export interface StorageDto {
  enabled: boolean
  readingsWritten: number
  alertsWritten: number
  rowsDropped: number
  failedWrites: number
  lastError: string | null
}
