import { useCallback, useEffect, useState } from "react"
import type { ReactNode } from "react"
import { assignClient, fetchDeployments, fetchPlans } from "../api"
import {
  deleteGatewayConnection, fetchFoundryProjects, fetchGatewayConnections, fetchGatewayDefaults, upsertGatewayConnection,
} from "../api/tracing"
import type { FoundryProject, GatewayConnection, GatewayConnectionRequest } from "../api/tracing"
import type { DeploymentInfo, PlanData } from "../types"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "../components/ui/card"
import { Button } from "../components/ui/button"
import { Input } from "../components/ui/input"
import { Badge } from "../components/ui/badge"
import { Dialog, DialogClose, DialogHeader, DialogTitle } from "../components/ui/dialog"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "../components/ui/table"
import { Cable, Plus, Trash2 } from "lucide-react"

interface FormState {
  name: string
  target: string
  authType: "OAuth2" | "ApiKey"
  apiKey: string
  clientId: string
  clientSecret: string
  tokenUrl: string
  scopes: string
  inferenceApiVersion: string
  deploymentInPath: boolean
  isSharedToAll: boolean
  models: string[]
  planId: string
  tenantId: string
}

const blankForm: FormState = {
  name: "ai-policy-gateway", target: "", authType: "OAuth2", apiKey: "", clientId: "", clientSecret: "", tokenUrl: "",
  scopes: "", inferenceApiVersion: "2024-10-21", deploymentInPath: true, isSharedToAll: true,
  models: [], planId: "", tenantId: "",
}

function describeModels(metadata: Record<string, string>): string {
  if (metadata.modelDiscovery) return "discovery"
  try {
    const models = JSON.parse(metadata.models ?? "[]") as { name: string }[]
    return models.length ? models.map((m) => m.name).join(", ") : "—"
  } catch {
    return "—"
  }
}

function tenantFromTokenUrl(tokenUrl: string): string {
  return /login\.microsoftonline\.com\/([^/]+)\//i.exec(tokenUrl)?.[1] ?? ""
}

function Field({ label, children, hint }: { label: string; children: ReactNode; hint?: string }) {
  return (
    <label className="block space-y-1 text-sm">
      <span className="font-medium">{label}</span>
      {children}
      {hint && <span className="block text-xs text-muted-foreground">{hint}</span>}
    </label>
  )
}

export function FoundryConnections() {
  const [projects, setProjects] = useState<FoundryProject[]>([])
  const [projectId, setProjectId] = useState("")
  const [connections, setConnections] = useState<GatewayConnection[]>([])
  const [deployments, setDeployments] = useState<DeploymentInfo[]>([])
  const [plans, setPlans] = useState<PlanData[]>([])
  const [form, setForm] = useState<FormState>(blankForm)
  const [defaults, setDefaults] = useState<FormState>(blankForm)
  const [dialogOpen, setDialogOpen] = useState(false)
  const [saving, setSaving] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)

  useEffect(() => {
    Promise.all([fetchFoundryProjects(), fetchGatewayDefaults(), fetchDeployments(), fetchPlans()])
      .then(([projectList, gateway, deploymentList, planList]) => {
        setProjects(projectList)
        setProjectId((current) => current || projectList[0]?.id || "")
        setDeployments(deploymentList.deployments ?? [])
        setPlans(planList.plans ?? [])
        setDefaults({
          ...blankForm,
          target: gateway.target,
          tokenUrl: gateway.tokenUrl,
          scopes: gateway.scopes.join(" "),
          inferenceApiVersion: gateway.inferenceApiVersion,
          deploymentInPath: gateway.deploymentInPath,
          planId: planList.plans?.[0]?.id ?? "",
          tenantId: tenantFromTokenUrl(gateway.tokenUrl),
        })
      })
      .catch((e) => setError(e instanceof Error ? e.message : "Failed to load Foundry projects"))
      .finally(() => setLoading(false))
  }, [])

  const loadConnections = useCallback(async () => {
    if (!projectId) return
    try {
      setConnections(await fetchGatewayConnections(projectId))
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to load connections")
    }
  }, [projectId])

  useEffect(() => { void loadConnections() }, [loadConnections])

  const update = <K extends keyof FormState>(key: K, value: FormState[K]) => setForm((f) => ({ ...f, [key]: value }))

  const save = async () => {
    setSaving(true)
    setError(null)
    setNotice(null)
    try {
      const request: GatewayConnectionRequest = {
        name: form.name.trim(),
        target: form.target.trim(),
        authType: form.authType,
        scopes: form.authType === "OAuth2" ? form.scopes.split(/[\s,]+/).filter(Boolean) : [],
        isSharedToAll: form.isSharedToAll,
        deploymentInPath: form.deploymentInPath,
        inferenceApiVersion: form.inferenceApiVersion.trim(),
        models: deployments.filter((d) => form.models.includes(d.id))
          .map((d) => ({ name: d.name, model: d.model, version: d.modelVersion, format: "OpenAI" })),
        ...(form.authType === "ApiKey"
          ? { apiKey: form.apiKey }
          : { clientId: form.clientId.trim(), clientSecret: form.clientSecret, tokenUrl: form.tokenUrl.trim() }),
      }
      await upsertGatewayConnection(projectId, request)

      let message = `Connection '${request.name}' saved.`
      if (form.authType === "OAuth2") {
        await assignClient(form.clientId.trim(), form.tenantId.trim(), { planId: form.planId, displayName: `Foundry: ${request.name}` })
        message += " Plan assigned to the connection's client."
      }
      setNotice(message)
      setDialogOpen(false)
      await loadConnections()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to save connection")
    } finally {
      setSaving(false)
    }
  }

  const remove = async (name: string) => {
    if (!window.confirm(`Delete connection '${name}'? Agents using it will stop working.`)) return
    try {
      await deleteGatewayConnection(projectId, name)
      await loadConnections()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to delete connection")
    }
  }

  const project = projects.find((p) => p.id === projectId)

  return (
    <div className="space-y-4">
      <Card>
        <CardHeader className="pb-3">
          <CardTitle className="flex items-center gap-2"><Cable className="h-5 w-5" /> Foundry model gateway</CardTitle>
          <CardDescription>
            Connect Microsoft Foundry projects to this gateway (bring-your-own ModelGateway connection) so agents send model
            traffic through the policy engine.
          </CardDescription>
        </CardHeader>
        <CardContent className="flex flex-wrap items-center gap-3">
          <select className="h-9 min-w-80 rounded-md border bg-background px-2 text-sm" value={projectId}
            onChange={(e) => setProjectId(e.target.value)} disabled={projects.length === 0}>
            {projects.length === 0 && <option value="">{loading ? "Loading projects…" : "No Foundry projects found"}</option>}
            {projects.map((p) => (
              <option key={p.id} value={p.id}>{p.accountName} / {p.displayName || p.name}</option>
            ))}
          </select>
          {project && <span className="text-xs text-muted-foreground">{project.resourceGroup} · {project.location}</span>}
          <Button size="sm" className="ml-auto" disabled={!projectId} onClick={() => { setForm(defaults); setDialogOpen(true) }}>
            <Plus className="h-4 w-4 mr-1" /> Add connection
          </Button>
        </CardContent>
      </Card>

      {error && <p className="text-sm text-red-600">{error}</p>}
      {notice && <p className="text-sm text-green-700">{notice}</p>}

      <Card>
        <CardContent className="pt-6">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Name</TableHead>
                <TableHead>Target</TableHead>
                <TableHead>Auth</TableHead>
                <TableHead>Models</TableHead>
                <TableHead>Shared</TableHead>
                <TableHead />
              </TableRow>
            </TableHeader>
            <TableBody>
              {connections.length === 0 && (
                <TableRow><TableCell colSpan={6} className="text-center text-muted-foreground">No model gateway connections in this project.</TableCell></TableRow>
              )}
              {connections.map((c) => (
                <TableRow key={c.id}>
                  <TableCell className="font-medium">{c.name}</TableCell>
                  <TableCell className="max-w-80 truncate font-mono text-xs" title={c.target ?? ""}>{c.target}</TableCell>
                  <TableCell><Badge variant="blue">{c.authType}</Badge></TableCell>
                  <TableCell className="max-w-64 truncate text-xs">{describeModels(c.metadata)}</TableCell>
                  <TableCell>{c.isSharedToAll ? "Yes" : "No"}</TableCell>
                  <TableCell className="text-right">
                    <Button size="sm" variant="ghost" onClick={() => void remove(c.name)} aria-label={`Delete ${c.name}`}>
                      <Trash2 className="h-4 w-4" />
                    </Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </CardContent>
      </Card>

      <Dialog open={dialogOpen} onOpenChange={setDialogOpen} contentClassName="max-w-2xl">
        <DialogClose onClose={() => setDialogOpen(false)} />
        <DialogHeader><DialogTitle>Add model gateway connection</DialogTitle></DialogHeader>
        <div className="mt-4 space-y-4">
          <div className="grid grid-cols-2 gap-3">
            <Field label="Connection name" hint="Letters, digits, hyphens and underscores.">
              <Input value={form.name} onChange={(e) => update("name", e.target.value)} />
            </Field>
            <Field label="Authentication">
              <select className="h-9 w-full rounded-md border bg-background px-2 text-sm" value={form.authType}
                onChange={(e) => update("authType", e.target.value as FormState["authType"])}>
                <option value="OAuth2">OAuth2 client credentials</option>
                <option value="ApiKey">API key</option>
              </select>
            </Field>
          </div>
          <Field label="Gateway endpoint" hint="APIM OpenAI endpoint fronted by the policy engine.">
            <Input className="font-mono" value={form.target} onChange={(e) => update("target", e.target.value)} />
          </Field>
          {form.authType === "OAuth2" ? (
            <>
              <div className="grid grid-cols-2 gap-3">
                <Field label="Client ID"><Input value={form.clientId} onChange={(e) => update("clientId", e.target.value)} /></Field>
                <Field label="Client secret"><Input type="password" value={form.clientSecret} onChange={(e) => update("clientSecret", e.target.value)} /></Field>
              </div>
              <Field label="Token URL">
                <Input className="font-mono" value={form.tokenUrl} onChange={(e) => {
                  const tokenUrl = e.target.value
                  setForm((f) => ({ ...f, tokenUrl, tenantId: tenantFromTokenUrl(tokenUrl) || f.tenantId }))
                }} />
              </Field>
              <Field label="Scopes" hint="Space-separated.">
                <Input className="font-mono" value={form.scopes} onChange={(e) => update("scopes", e.target.value)} />
              </Field>
            </>
          ) : (
            <Field label="API key"><Input type="password" value={form.apiKey} onChange={(e) => update("apiKey", e.target.value)} /></Field>
          )}
          <div className="grid grid-cols-2 gap-3">
            <Field label="Inference API version">
              <Input value={form.inferenceApiVersion} onChange={(e) => update("inferenceApiVersion", e.target.value)} />
            </Field>
            <div className="space-y-2 pt-6 text-sm">
              <label className="flex items-center gap-2"><input type="checkbox" checked={form.deploymentInPath} onChange={(e) => update("deploymentInPath", e.target.checked)} /> Deployment name in URL path</label>
              <label className="flex items-center gap-2"><input type="checkbox" checked={form.isSharedToAll} onChange={(e) => update("isSharedToAll", e.target.checked)} /> Share with all project users</label>
            </div>
          </div>
          <Field label="Models" hint="Deployments exposed to Foundry agents through this connection.">
            <div className="max-h-40 space-y-1 overflow-y-auto rounded-md border p-2">
              {deployments.length === 0 && <span className="text-xs text-muted-foreground">No deployments discovered.</span>}
              {deployments.map((d) => (
                <label key={d.id} className="flex items-center gap-2 text-xs">
                  <input type="checkbox" checked={form.models.includes(d.id)}
                    onChange={(e) => update("models", e.target.checked ? [...form.models, d.id] : form.models.filter((m) => m !== d.id))} />
                  <span className="font-medium">{d.name}</span>
                  <span className="text-muted-foreground">{d.model} {d.modelVersion} · {d.resourceName}</span>
                </label>
              ))}
            </div>
          </Field>
          {form.authType === "OAuth2" && (
            <div className="grid grid-cols-2 gap-3">
              <Field label="Plan" hint="Assigned automatically to this connection's client ID on save.">
                <select className="h-9 w-full rounded-md border bg-background px-2 text-sm" value={form.planId} onChange={(e) => update("planId", e.target.value)}>
                  {plans.length === 0 && <option value="">No plans — create one first</option>}
                  {plans.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select>
              </Field>
              <Field label="Client tenant ID" hint="Derived from the token URL.">
                <Input value={form.tenantId} onChange={(e) => update("tenantId", e.target.value)} />
              </Field>
            </div>
          )}
          <div className="flex justify-end gap-2">
            <Button variant="outline" onClick={() => setDialogOpen(false)}>Cancel</Button>
            <Button onClick={() => void save()} disabled={saving || !form.name.trim() || !form.target.trim()
              || (form.authType === "OAuth2" && (!form.planId || !form.tenantId.trim()))}>
              {saving ? "Saving…" : "Save connection"}
            </Button>
          </div>
        </div>
      </Dialog>
    </div>
  )
}
