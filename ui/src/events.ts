// The shapes the dashboard host sends. They mirror src/PumpTelemetry.Dashboard/DashboardEvents.cs,
// which writes camelCase property names and enums as camelCase strings.

export type AlertType = 'pressureHigh' | 'outOfOrder' | 'deviceSilent'
export type ShutdownStep = 'cancelRequested' | 'producersStopped' | 'writerCompleted' | 'consumerDrained'
export type Fault = 'pressureSpike' | 'sequenceSwap' | 'silence'

export interface ReadingDto {
  deviceId: string
  timestamp: string
  pressure: number
  temperature: number
  sequenceNumber: number
}

export interface AlertDto {
  type: AlertType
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

export interface StatsDto {
  readingsProcessed: number
  alertsRaised: number
  readingsDropped: number
  messagesFailed: number
}

export interface RunStarted {
  type: 'run-started'
  devices: string[]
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
  | ConsumerDelayChanged
  | ConsumerPauseChanged
  | ShutdownStepEvent
  | RunStopped

/** The answer from GET /api/state. */
export interface ServerState {
  running: boolean
  devices: string[]
  pressureThreshold: number
  silenceTimeoutSeconds: number
  capacity: number
  consumerDelayMs: number
  consumerPaused: boolean
  /** Where readings come from: simulators inside the host, or a separate device process over MQTT. */
  ingest: 'simulator' | 'mqtt'
  /** True on a public page, where the host undoes a pause, a stop, or a slowed consumer after a while. */
  demo: boolean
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
