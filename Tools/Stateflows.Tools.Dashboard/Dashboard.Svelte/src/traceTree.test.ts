import { describe, expect, it } from 'vitest';
import type { TraceEntry } from './model';
import { traceTree } from './traceTree';

const entry = (kind: string, spanId: string, attemptId: string, parentSpanId?: string): TraceEntry =>
  ({ kind, spanId, attemptId, parentSpanId, traceId: 'trace', timestamp: '2026-01-01T00:00:00Z', entryId: spanId });

describe('trace tree', () => {
  it('nests executions and operations from recorded span links, even when children arrive first', () => {
    const roots = traceTree([
      entry('operation', 'child-op', 'child', 'child'),
      entry('execution.start', 'child', 'child', 'send-op'),
      entry('operation', 'send-op', 'root', 'root'),
      entry('execution.start', 'root', 'root'),
      entry('execution.start', 'independent', 'independent')
    ]);
    expect(roots.map(node => node.entry.spanId)).toEqual(['root', 'independent']);
    expect(roots[0].children[0].entry.spanId).toBe('send-op');
    expect(roots[0].children[0].children[0].entry.spanId).toBe('child');
    expect(roots[0].children[0].children[0].children[0].entry.spanId).toBe('child-op');
  });

  it('keeps missing parents and old flat operations visible without inventing causal links', () => {
    const roots = traceTree([
      entry('execution.start', 'root', 'root', 'evicted'),
      entry('operation', 'child', 'root', 'missing'),
      { kind: 'operation', traceId: 'trace', timestamp: '', attemptId: 'root', entryId: 'legacy' }
    ]);
    expect(roots).toHaveLength(2);
    expect(roots[0].missingParent).toBe(true);
    expect(roots[0].children.map(node => node.entry.entryId)).toEqual(['legacy']);
    expect(roots[0].children[0].missingParent).toBe(false);
    expect(roots[1].entry.entryId).toBe('child');
    expect(roots[1].missingParent).toBe(true);
  });

  it('breaks cyclic links instead of hiding nodes or recursing indefinitely', () => {
    const roots = traceTree([
      entry('execution.start', 'a', 'a', 'b'),
      entry('execution.start', 'b', 'b', 'a')
    ]);
    expect(roots).toHaveLength(1);
    expect(roots[0].missingParent).toBe(true);
    expect(roots[0].children).toHaveLength(1);
  });
});
