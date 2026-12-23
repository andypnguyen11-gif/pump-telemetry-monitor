import type { FaultKind } from '../api'

// Machine faults unfold over most of a minute, where the three buttons above them act on one reading.
export const machineFaults: { kind: FaultKind; label: string }[] = [
  { kind: 'bearing-wear', label: 'Bearing wear' },
  { kind: 'cavitation', label: 'Cavitation' },
  { kind: 'blocked-discharge', label: 'Blocked discharge' },
  { kind: 'dry-run', label: 'Dry run' },
]
