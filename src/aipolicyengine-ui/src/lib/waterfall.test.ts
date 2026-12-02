import { describe, it, expect } from 'vitest'
import { buildWaterfall } from './waterfall'
import type { TraceSpan } from '../api/tracing'

const span = (spanId: string, parentId: string | null, offsetMs: number, durationMs: number): TraceSpan => ({
  traceId: 't', spanId, parentId, name: spanId, kind: 'request',
  start: new Date(Date.UTC(2026, 0, 1) + offsetMs).toISOString(), durationMs, success: true, properties: {},
})

describe('buildWaterfall', () => {
  it('nests children depth-first and positions bars relative to the trace', () => {
    const { rows, totalMs } = buildWaterfall([
      span('backend', 'gateway', 20, 70),
      span('gateway', null, 0, 100),
      span('precheck', 'gateway', 5, 10),
    ])
    expect(totalMs).toBe(100)
    expect(rows.map((r) => [r.span.spanId, r.depth])).toEqual([['gateway', 0], ['precheck', 1], ['backend', 1]])
    expect(rows[2].offsetPct).toBe(20)
    expect(rows[2].widthPct).toBe(70)
  })

  it('keeps spans whose parent is missing or cyclic', () => {
    const { rows } = buildWaterfall([span('a', 'b', 0, 1), span('b', 'a', 1, 1), span('c', 'missing', 2, 1)])
    expect(rows.map((r) => r.span.spanId).sort()).toEqual(['a', 'b', 'c'])
  })
})
