import { useCallback, useEffect, useMemo, useState } from "react"
import { fetchConversation, fetchTrace, fetchTraces } from "../api/tracing"
import type { TraceSpan, TraceSummary } from "../api/tracing"
import { buildWaterfall } from "../lib/waterfall"
import { cn } from "../lib/utils"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "../components/ui/card"
import { Button } from "../components/ui/button"
import { Input } from "../components/ui/input"
import { Badge } from "../components/ui/badge"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "../components/ui/table"
import { Activity, ArrowLeft, MessagesSquare, RefreshCw, Search } from "lucide-react"

type View = { kind: "list" } | { kind: "trace"; id: string } | { kind: "conversation"; id: string }

const HOUR_OPTIONS = [1, 6, 24, 72, 168]

function formatMs(ms: number): string {
  return ms >= 1000 ? `${(ms / 1000).toFixed(2)} s` : `${Math.round(ms)} ms`
}

function barColor(span: TraceSpan): string {
  if (!span.success) return "bg-red-500"
  if (span.kind === "dependency") return "bg-amber-500"
  return "apim.span_id" in span.properties ? "bg-blue-600" : "bg-emerald-500"
}

function Waterfall({ spans }: { spans: TraceSpan[] }) {
  const { rows, totalMs } = useMemo(() => buildWaterfall(spans), [spans])
  const [selected, setSelected] = useState<TraceSpan | null>(null)
  const traceIds = useMemo(() => [...new Set(spans.map((s) => s.traceId))], [spans])

  if (rows.length === 0) return <p className="text-sm text-muted-foreground">No spans found.</p>

  return (
    <div className="space-y-4">
      <div className="flex justify-between text-xs text-muted-foreground">
        <span>{rows.length} spans{traceIds.length > 1 ? ` across ${traceIds.length} requests` : ""}</span>
        <span className="flex items-center gap-3">
          <span className="flex items-center gap-1"><span className="h-2 w-2 rounded-sm bg-blue-600" />gateway</span>
          <span className="flex items-center gap-1"><span className="h-2 w-2 rounded-sm bg-emerald-500" />policy engine</span>
          <span className="flex items-center gap-1"><span className="h-2 w-2 rounded-sm bg-amber-500" />dependency</span>
          <span className="flex items-center gap-1"><span className="h-2 w-2 rounded-sm bg-red-500" />error</span>
          <span>Total {formatMs(totalMs)}</span>
        </span>
      </div>
      <div className="rounded-lg border divide-y">
        {rows.map(({ span, depth, offsetPct, widthPct }) => (
          <button
            key={`${span.traceId}-${span.spanId}`}
            onClick={() => setSelected(span)}
            className={cn("grid w-full grid-cols-[minmax(0,2fr)_minmax(0,3fr)] items-center gap-3 px-3 py-1.5 text-left text-xs hover:bg-muted/50",
              selected?.spanId === span.spanId && "bg-muted")}
          >
            <span className="truncate" style={{ paddingLeft: depth * 14 }} title={span.name}>
              <span className="font-medium">{span.name}</span>
              {span.role && <span className="ml-2 text-muted-foreground">{span.role}</span>}
            </span>
            <span className="relative h-4 rounded bg-muted/40">
              <span className={cn("absolute top-0 h-4 rounded", barColor(span))} style={{ left: `${offsetPct}%`, width: `${widthPct}%` }} />
              <span className="absolute right-1 top-0 leading-4 text-[10px] text-muted-foreground">{formatMs(span.durationMs)}</span>
            </span>
          </button>
        ))}
      </div>
      {selected && (
        <Card>
          <CardHeader className="pb-2">
            <CardTitle className="text-base">{selected.name}</CardTitle>
            <CardDescription>
              {selected.kind} · {formatMs(selected.durationMs)} · {new Date(selected.start).toLocaleString()}
              {selected.resultCode ? ` · result ${selected.resultCode}` : ""}
              {selected.target ? ` · ${selected.target}` : ""}
            </CardDescription>
          </CardHeader>
          <CardContent>
            <dl className="grid grid-cols-[minmax(0,1fr)_minmax(0,3fr)] gap-x-4 gap-y-1 text-xs">
              <dt className="text-muted-foreground">trace / span</dt>
              <dd className="font-mono break-all">{selected.traceId} / {selected.spanId}</dd>
              {Object.entries(selected.properties).sort(([a], [b]) => a.localeCompare(b)).map(([key, value]) => (
                <div key={key} className="contents">
                  <dt className="text-muted-foreground break-all">{key}</dt>
                  <dd className="font-mono whitespace-pre-wrap break-all max-h-48 overflow-y-auto">{value}</dd>
                </div>
              ))}
            </dl>
          </CardContent>
        </Card>
      )}
    </div>
  )
}

export function Traces() {
  const [view, setView] = useState<View>({ kind: "list" })
  const [clientAppId, setClientAppId] = useState("")
  const [conversationId, setConversationId] = useState("")
  const [hours, setHours] = useState(24)
  const [traceSearch, setTraceSearch] = useState("")
  const [traces, setTraces] = useState<TraceSummary[]>([])
  const [spans, setSpans] = useState<TraceSpan[]>([])
  const [notConfigured, setNotConfigured] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const loadList = useCallback(async () => {
    setLoading(true)
    setError(null)
    try {
      const res = await fetchTraces({ clientAppId: clientAppId.trim(), conversationId: conversationId.trim(), hours })
      if (res.configured) setTraces(res.traces)
      else setNotConfigured(res.message)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to load traces")
    } finally {
      setLoading(false)
    }
  }, [clientAppId, conversationId, hours])

  useEffect(() => {
    if (view.kind === "list") {
      void loadList()
      return
    }
    let cancelled = false
    setLoading(true)
    setError(null)
    setSpans([])
    const request = view.kind === "trace" ? fetchTrace(view.id) : fetchConversation(view.id)
    request
      .then((res) => {
        if (cancelled) return
        if (res.configured) setSpans(res.spans)
        else setNotConfigured(res.message)
      })
      .catch((e) => !cancelled && setError(e instanceof Error ? e.message : "Failed to load trace"))
      .finally(() => !cancelled && setLoading(false))
    return () => { cancelled = true }
    // Reload the list only on explicit refresh, not on every filter keystroke.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [view])

  if (notConfigured) {
    return (
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2"><Activity className="h-5 w-5" /> Request traces</CardTitle>
          <CardDescription>{notConfigured}</CardDescription>
        </CardHeader>
        <CardContent className="text-sm text-muted-foreground">
          Set <code>Tracing__LogAnalyticsWorkspaceId</code> to the Application Insights workspace and grant the API identity
          the Log Analytics Reader role. During local development, use the Aspire dashboard to view traces.
        </CardContent>
      </Card>
    )
  }

  if (view.kind !== "list") {
    return (
      <div className="space-y-4">
        <div className="flex items-center gap-3">
          <Button variant="outline" size="sm" onClick={() => setView({ kind: "list" })}>
            <ArrowLeft className="h-4 w-4 mr-1" /> Back
          </Button>
          <h2 className="text-lg font-semibold flex items-center gap-2">
            {view.kind === "trace" ? <Activity className="h-5 w-5" /> : <MessagesSquare className="h-5 w-5" />}
            {view.kind === "trace" ? "Trace" : "Conversation"} <span className="font-mono text-sm text-muted-foreground">{view.id}</span>
          </h2>
        </div>
        {error && <p className="text-sm text-red-600">{error}</p>}
        {loading ? <p className="text-sm text-muted-foreground">Loading…</p> : <Waterfall spans={spans} />}
      </div>
    )
  }

  const openTrace = () => {
    const id = traceSearch.trim().toLowerCase()
    if (/^[0-9a-f]{32}$/.test(id)) setView({ kind: "trace", id })
    else setError("Trace IDs are 32 hexadecimal characters (see the x-aipolicy-trace-id response header).")
  }

  return (
    <div className="space-y-4">
      <Card>
        <CardHeader className="pb-3">
          <CardTitle className="flex items-center gap-2"><Activity className="h-5 w-5" /> Request traces</CardTitle>
          <CardDescription>Gateway requests from Application Insights. Send an X-Conversation-Id header to group requests into a conversation.</CardDescription>
        </CardHeader>
        <CardContent className="flex flex-wrap items-end gap-3">
          <Input className="w-64" placeholder="Client app ID" value={clientAppId} onChange={(e) => setClientAppId(e.target.value)} />
          <Input className="w-64" placeholder="Conversation ID" value={conversationId} onChange={(e) => setConversationId(e.target.value)} />
          <select className="h-9 rounded-md border bg-background px-2 text-sm" value={hours} onChange={(e) => setHours(Number(e.target.value))}>
            {HOUR_OPTIONS.map((h) => <option key={h} value={h}>Last {h < 24 ? `${h}h` : `${h / 24}d`}</option>)}
          </select>
          <Button size="sm" onClick={() => void loadList()} disabled={loading}>
            <RefreshCw className={cn("h-4 w-4 mr-1", loading && "animate-spin")} /> Refresh
          </Button>
          <div className="ml-auto flex gap-2">
            <Input className="w-72 font-mono" placeholder="Trace ID (x-aipolicy-trace-id)" value={traceSearch}
              onChange={(e) => setTraceSearch(e.target.value)} onKeyDown={(e) => e.key === "Enter" && openTrace()} />
            <Button size="sm" variant="outline" onClick={openTrace}><Search className="h-4 w-4" /></Button>
          </div>
        </CardContent>
      </Card>
      {error && <p className="text-sm text-red-600">{error}</p>}
      <Card>
        <CardContent className="pt-6">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Time</TableHead>
                <TableHead>Operation</TableHead>
                <TableHead>Client</TableHead>
                <TableHead>Conversation</TableHead>
                <TableHead className="text-right">Duration</TableHead>
                <TableHead className="text-right">Tokens</TableHead>
                <TableHead className="text-right">Cost</TableHead>
                <TableHead>Status</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {traces.length === 0 && (
                <TableRow><TableCell colSpan={8} className="text-center text-muted-foreground">{loading ? "Loading…" : "No traces in this time range."}</TableCell></TableRow>
              )}
              {traces.map((t) => (
                <TableRow key={t.traceId} className="cursor-pointer" onClick={() => setView({ kind: "trace", id: t.traceId })}>
                  <TableCell className="whitespace-nowrap text-xs">{new Date(t.start).toLocaleString()}</TableCell>
                  <TableCell className="max-w-64 truncate" title={t.name}>{t.name}</TableCell>
                  <TableCell className="font-mono text-xs">{t.clientAppId ?? "—"}</TableCell>
                  <TableCell>
                    {t.conversationId ? (
                      <button className="font-mono text-xs text-blue-600 hover:underline"
                        onClick={(e) => { e.stopPropagation(); setView({ kind: "conversation", id: t.conversationId! }) }}>
                        {t.conversationId}
                      </button>
                    ) : "—"}
                  </TableCell>
                  <TableCell className="text-right">{formatMs(t.durationMs)}</TableCell>
                  <TableCell className="text-right">{t.totalTokens.toLocaleString()}</TableCell>
                  <TableCell className="text-right">${t.costToUs.toFixed(4)}</TableCell>
                  <TableCell>
                    <Badge variant={t.errors > 0 ? "destructive" : "secondary"}>{t.resultCode ?? (t.errors > 0 ? "error" : "ok")}</Badge>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </CardContent>
      </Card>
    </div>
  )
}
