import {
  fromStateMachine, fromActivity, type StateMachineDefinition, type ActivityDefinition,
  type DiagramDocument, type EmbeddedBehavior
} from './visualizer/index.js';

type Registration = { type: string; name: string; version: number; embedded: boolean };
type EntityParent = { parentType?: string | null; parentName?: string | null };
type Action = { implementation?: string; stateless?: boolean; inputs: string[]; outputs: string[]; events: string[] };
export type Member = { id: string; name: string; kind: string; type: string; access?: string };
export type Definition = Registration & EntityParent & {
  diagram?: DiagramDocument; members?: Member[]; action?: Action;
  regions?: StateMachineDefinition['regions']; states?: StateMachineDefinition['states'];
  transitions?: StateMachineDefinition['transitions']; nodes?: ActivityDefinition['nodes']; flows?: ActivityDefinition['flows'];
};
export type Catalog = {
  machines: (StateMachineDefinition & { embedded: boolean })[];
  activities: (ActivityDefinition & { embedded: boolean })[];
  entities: (Omit<Registration, 'type'> & EntityParent & { members: Member[] })[];
  actions: (Registration & Action)[];
  liveDebugging: boolean;
  traceCollection?: boolean;
};
export type BehaviorId = { behaviorClass: { type: string; name: string }; instance: string };
export type TraceEntry = {
  traceId: string; timestamp: string; kind: string; attemptId?: string | null;
  behavior?: BehaviorId | null; version?: number | null; name?: string | null; elementId?: string | null;
  outcome?: string | null; deliveryId?: string | null; sender?: BehaviorId | null; actor?: string | null;
  entryId?: string | null;
  spanId?: string | null; parentSpanId?: string | null; durationMilliseconds?: number | null;
  ownerId?: BehaviorId | null; parentId?: BehaviorId | null;
  data?: { status: string; event?: unknown; headers?: unknown; omittedHeaders?: string[] | null } | null;
};
export type TraceSummary = {
  traceId: string; lastObserved: string; executions: number; behaviors: BehaviorId[];
  firstExecution?: { behavior: BehaviorId; eventName?: string | null } | null;
};
export type TraceSnapshot = { enabled: boolean; evicted: number; failures: number; traces: TraceSummary[]; entries: TraceEntry[] };
export type ValueSnapshot = { name: string; source: string; status: string; value: string | number | boolean | null };
export type Status = {
  status: string; version: number; outcome: string; observedAt: string;
  states?: string[] | null; activeNodes?: string[] | null; values?: ValueSnapshot[] | null;
};
export type InstanceRow = { instance: string; status: string; observedAt: string };
export type InstancePage = {
  coverage: 'available' | 'partial' | 'unavailable' | 'stateless'; instances?: InstanceRow[]; unknown?: number; nextOffset?: number | null;
};
export type Target = { operation: string; elementId: string | null; label: string };
export type LiveTarget = Pick<Target, 'operation' | 'elementId'>;
export type LiveOperation = { name: string; elementId?: string | null; attemptId: string; eventName?: string; traceId?: string };
export type Live = {
  id: string; expiresAt: string; status: string; reason?: string | null;
  breakpoints: LiveTarget[];
  pause?: {
    id: string; expiresAt: string;
    operation: LiveOperation;
    values: ValueSnapshot[];
  } | null;
};

export const key = (d: Pick<Definition, 'type' | 'name' | 'version'>) => JSON.stringify([d.type, d.name, d.version]);
export const familyLabel = (type: string) => ({
  StateMachine: 'State machines', Activity: 'Activities', Entity: 'Entities', Action: 'Actions', AIAgent: 'AI agents'
}[type] ?? type);
export const instanceLabel = (instance: string) => instance || '(default)';
export const scopeQuery = (d: Definition) => new URLSearchParams({ type: d.type, name: d.name, version: String(d.version) });

export function definitions(catalog: Catalog): Definition[] {
  return [
    ...catalog.machines.map(item => ({ ...item, type: 'StateMachine', diagram: fromStateMachine(item, true) })),
    ...catalog.activities.map(item => ({ ...item, type: 'Activity', diagram: fromActivity(item) })),
    ...catalog.entities.map(item => ({ ...item, type: 'Entity' })),
    ...catalog.actions.map(item => ({ type: item.type, name: item.name, version: item.version, embedded: item.embedded, action: item }))
  ];
}

export function resolveEmbedding(catalog: Definition[], embedded: EmbeddedBehavior) {
  const matches = catalog.filter(d => d.type === embedded.type && d.name === embedded.name &&
    (embedded.version === undefined || d.version === embedded.version));
  return matches.length === 1 ? matches[0] : undefined;
}

export const localName = (name: string) => name.split('.').pop() || name;

export type Element = {
  id: string; label: string; kind: string; parent?: string; diagramId?: string;
  treeLabel?: string; embedding?: EmbeddedBehavior; embeddingLabel?: string; details?: string[]; targets?: Target[];
};

export function structure(d: Definition): Element[] {
  const target = (operation: string, elementId: string, label: string): Target => ({ operation, elementId, label });
  if (!d.diagram) return (d.members ?? []).map(member => ({
    id: member.id, diagramId: member.id, label: member.name, kind: member.kind,
    details: [member.type, ...(member.access ? [`Access: ${member.access}`] : [])],
    targets: member.kind === 'mutation' ? [target('entity.mutation', member.id, 'Before mutation')]
      : member.kind === 'field' ? [target('entity.field', member.id, 'Before direct field write')] : []
  }));
  const diagramIds = new Set(d.diagram.nodes.map(n => n.id));
  const result: Element[] = [];
  const names = new Map(d.diagram.nodes.map(n => [n.id, n.label]));
  for (const region of d.regions ?? []) result.push({
    id: region.id, label: `Region ${region.index + 1}`, kind: 'Region', parent: region.stateId,
    diagramId: diagramIds.has(region.id) ? region.id : undefined
  });
  for (const node of d.diagram.nodes.filter(n => n.selectable !== false)) {
    if (d.regions?.some(region => region.id === node.id)) continue;
    const state = d.states?.find(s => s.id === node.id);
    result.push({
      id: node.id, diagramId: node.id, label: node.label, kind: node.kind, parent: state?.regionId ?? node.parentId,
      treeLabel: localName(node.label),
      details: state?.stateType ? [`Implementation: ${state.stateType}`] : [...(node.details ?? [])],
      embedding: d.type === 'Activity' ? node.embeddedBehavior : undefined,
      targets: d.type === 'Activity' ? [target('node.execute', node.id, 'Before node executes')]
        : state ? [target('state.entry', node.id, 'Before state entry'),
          target('state.exit', node.id, 'Before state exit')] : []
    });
    for (const operation of node.operations ?? []) {
      const op = operation.target.operation;
      const individual = op === 'state.entry.action' || op === 'state.exit.action';
      if (!individual && operation.target.elementId !== node.id) continue;
      result.push({
        id: operation.selectionId, diagramId: operation.selectionId, label: operation.label, kind: op,
        parent: node.id, embedding: operation.embeddedBehavior,
        treeLabel: op === 'state.do' ? 'do' : undefined,
        embeddingLabel: op === 'state.do' && operation.embeddedBehavior
          ? state?.behaviorImplementation ?? operation.embeddedBehavior.type : undefined,
        targets: individual || op === 'state.do' ? [target(op, operation.target.elementId,
          op === 'state.do' ? 'Before hosted behavior starts or finalizes' : 'Before this action')] : []
      });
    }
  }
  for (const edge of d.diagram.edges.filter(e => e.selectable !== false)) {
    if (d.type === 'StateMachine' && !d.transitions?.some(t => t.id === edge.id)) continue;
    const operation = d.diagram.nodes.flatMap(n => n.operations ?? []).find(o => o.target.elementId === edge.id);
    const transition = d.transitions?.find(t => t.id === edge.id);
    const flow = d.flows?.find(f => f.id === edge.id);
    const targets: Target[] = transition
      ? [target('transition.guard', edge.id, 'Before transition evaluation'),
        target('transition.effect', edge.id, 'Before transition execution')]
      : [target('flow.activate', edge.id, 'Before flow activation'),
        target('flow.guard', edge.id, 'Before a flow guard'), target('flow.transform', edge.id, 'Before a flow transformation')];
    result.push({
      id: edge.id, diagramId: operation?.selectionId ?? edge.id, label: edge.label || edge.kind, kind: edge.kind, parent: edge.source,
      targets, details: [
        `From: ${names.get(edge.source) ?? edge.source}`,
        ...(edge.target ? [`To: ${names.get(edge.target) ?? edge.target}`] : []),
        ...(transition?.triggers.map(trigger => `Trigger: ${trigger}`) ?? []),
        ...(flow ? [`Token: ${flow.tokenType}`, `Output type: ${flow.targetTokenType}`, `Weight: ${flow.weight}`] : [])
      ]
    });
    for (const [kind, labels] of [['Guard', transition?.guardNames], ['Effect', transition?.effectNames]] as const)
      labels?.forEach((label, i) => result.push({
        id: JSON.stringify([edge.id, kind, i]), label, kind, parent: edge.id, diagramId: operation?.selectionId ?? edge.id,
        targets: targets.filter(t => t.operation === `transition.${kind.toLowerCase()}`)
      }));
  }
  return result;
}

export class ApiError extends Error {
  constructor(readonly status: number, message: string) { super(message); }
}

export function withSessionStorage<T>(action: (storage: Storage) => T): T | undefined {
  try { return action(window.sessionStorage); }
  catch { console.warn('Dashboard session storage is unavailable.'); }
}

export type Api = {
  <T>(path: string, method?: string, body?: object, signal?: AbortSignal): Promise<T>;
  liveUpdates(id: string, signal: AbortSignal): AsyncGenerator<Live | null>;
  traceUpdates(signal: AbortSignal): AsyncGenerator<void>;
};

export function createApi(token: () => string): Api {
  const base = new URL('./api/v1/', location.href);
  async function fetchApi(path: string, init: RequestInit) {
    const headers = new Headers(init.headers);
    const credential = token();
    if (credential) headers.set('Authorization', `Bearer ${credential}`);
    const response = await fetch(new URL(path, base), { ...init, headers, cache: 'no-store' });
    if (!response.ok) {
      const json = response.headers.get('content-type')?.includes('application/json') ? await response.json() : null;
      throw new ApiError(response.status, json?.error ?? `${response.status} ${response.statusText || 'Request failed'}`);
    }
    return response;
  }
  async function request<T>(path: string, method = 'GET', body?: object, signal?: AbortSignal): Promise<T> {
    const response = await fetchApi(path, { method, signal, body: body && JSON.stringify(body),
      headers: body ? { 'Content-Type': 'application/json' } : undefined });
    return (response.status === 204 ? undefined : await response.json()) as T;
  }
  return Object.assign(request, {
    async *traceUpdates(signal: AbortSignal): AsyncGenerator<void> {
      const response = await fetchApi('traces/stream', { signal, headers: { Accept: 'text/event-stream' } });
      if (!response.body || !response.headers.get('content-type')?.startsWith('text/event-stream'))
        throw new Error('Expected a trace event stream.');
      const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
      let buffer = '';
      try {
        for (;;) {
          const { value, done } = await reader.read();
          if (done) return;
          buffer += value;
          for (let end = buffer.indexOf('\n\n'); end !== -1; end = buffer.indexOf('\n\n')) {
            const frame = buffer.slice(0, end);
            buffer = buffer.slice(end + 2);
            if (frame.startsWith('data: ')) yield;
          }
        }
      } finally {
        if (!signal.aborted) await reader.cancel();
        reader.releaseLock();
      }
    },
    async *liveUpdates(id: string, signal: AbortSignal): AsyncGenerator<Live | null> {
      const response = await fetchApi(`live/${encodeURIComponent(id)}/stream`, {
        signal, headers: { Accept: 'text/event-stream' }
      });
      if (!response.body || !response.headers.get('content-type')?.startsWith('text/event-stream'))
        throw new Error('Expected a debugger event stream.');
      const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
      let buffer = '';
      try {
        for (;;) {
          const { value, done } = await reader.read();
          if (done) return;
          buffer += value;
          // The dashboard sends single-line JSON frames and heartbeat comments.
          for (let end = buffer.indexOf('\n\n'); end !== -1; end = buffer.indexOf('\n\n')) {
            const frame = buffer.slice(0, end);
            buffer = buffer.slice(end + 2);
            if (frame.startsWith('data: ')) yield JSON.parse(frame.slice(6));
          }
        }
      } finally {
        if (!signal.aborted) await reader.cancel();
        reader.releaseLock();
      }
    }
  });
}
