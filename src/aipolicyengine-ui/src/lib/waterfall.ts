import type { TraceSpan } from "../api/tracing"

export interface WaterfallRow {
  span: TraceSpan
  depth: number
  offsetPct: number
  widthPct: number
}

/** Orders spans depth-first under their parents and positions each bar relative to the full time range. */
export function buildWaterfall(spans: TraceSpan[]): { rows: WaterfallRow[]; startMs: number; totalMs: number } {
  if (spans.length === 0) return { rows: [], startMs: 0, totalMs: 0 }

  const startOf = (span: TraceSpan) => Date.parse(span.start)
  const startMs = Math.min(...spans.map(startOf))
  const endMs = Math.max(...spans.map((span) => startOf(span) + span.durationMs))
  const totalMs = Math.max(endMs - startMs, 1)

  const ids = new Set(spans.map((span) => span.spanId))
  const children = new Map<string | null, TraceSpan[]>()
  for (const span of spans) {
    const parent = span.parentId && ids.has(span.parentId) && span.parentId !== span.spanId ? span.parentId : null
    children.set(parent, [...(children.get(parent) ?? []), span])
  }
  for (const list of children.values()) list.sort((a, b) => startOf(a) - startOf(b))

  const rows: WaterfallRow[] = []
  const visited = new Set<string>()
  const visit = (span: TraceSpan, depth: number) => {
    if (visited.has(span.spanId)) return
    visited.add(span.spanId)
    rows.push({
      span,
      depth,
      offsetPct: ((startOf(span) - startMs) / totalMs) * 100,
      widthPct: Math.max((span.durationMs / totalMs) * 100, 0.3),
    })
    for (const child of children.get(span.spanId) ?? []) visit(child, depth + 1)
  }
  for (const root of children.get(null) ?? []) visit(root, 0)
  // Cycles leave spans unreachable from a root; show them flat rather than dropping them.
  for (const span of spans) visit(span, 0)

  return { rows, startMs, totalMs }
}
