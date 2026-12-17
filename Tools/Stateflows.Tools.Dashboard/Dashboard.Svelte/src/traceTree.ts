import type { TraceEntry } from './model';

export type TraceNode = {
  key: string;
  entry: TraceEntry;
  children: TraceNode[];
  missingParent: boolean;
};

/** Reconstruct only recorded parent links; keep missing or cyclic links visible as roots. */
export function traceTree(entries: readonly TraceEntry[]): TraceNode[] {
  const nodes: TraceNode[] = [];
  const bySpan = new Map<string, TraceNode>();
  const executions = new Map<string, TraceNode>();
  for (const [index, entry] of entries.entries()) {
    if (entry.kind !== 'execution.start' && entry.kind !== 'operation') continue;
    const span = entry.spanId ?? (entry.kind === 'execution.start' ? entry.attemptId : null);
    const node: TraceNode = {
      key: entry.entryId ?? `${entry.kind}:${entry.attemptId}:${index}`,
      entry, children: [], missingParent: false
    };
    nodes.push(node);
    if (span && !bySpan.has(span)) bySpan.set(span, node);
    else if (span) node.missingParent = true;
    if (entry.kind === 'execution.start' && entry.attemptId && !executions.has(entry.attemptId))
      executions.set(entry.attemptId, node);
  }

  const sets = new Map(nodes.map(node => [node, node]));
  function root(node: TraceNode): TraceNode {
    let current = node;
    while (sets.get(current) !== current) current = sets.get(current)!;
    while (sets.get(node) !== node) {
      const next = sets.get(node)!;
      sets.set(node, current);
      node = next;
    }
    return current;
  }

  const roots: TraceNode[] = [];
  for (const node of nodes) {
    const { entry } = node;
    let parent = entry.parentSpanId ? bySpan.get(entry.parentSpanId) : undefined;
    if (entry.kind === 'operation') {
      const execution = entry.attemptId ? executions.get(entry.attemptId) : undefined;
      if (parent && parent.entry.attemptId !== entry.attemptId) parent = undefined;
      if (!parent && entry.parentSpanId) node.missingParent = true;
      if (!parent && !entry.parentSpanId) {
        parent = execution;
        if (!parent) node.missingParent = true;
      }
    } else if (entry.parentSpanId && !parent) {
      node.missingParent = true;
    }

    if (parent && root(parent) !== root(node)) {
      sets.set(root(node), root(parent));
      parent.children.push(node);
    } else {
      if (parent) node.missingParent = true;
      roots.push(node);
    }
  }
  return roots;
}
