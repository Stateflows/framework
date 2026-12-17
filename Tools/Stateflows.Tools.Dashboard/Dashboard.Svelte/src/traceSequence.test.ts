import { describe, expect, it } from 'vitest';
import type { BehaviorId, TraceEntry } from './model';
import { projectTraceSequence, traceSequence } from './traceSequence';

const behavior = (instance: string): BehaviorId => ({ behaviorClass: { type: 'StateMachine', name: 'Review' }, instance });
const entry = (id: string, kind: string, time: number, extra: Partial<TraceEntry> = {}): TraceEntry => ({
  traceId: 'trace', entryId: id, kind, timestamp: new Date(Date.UTC(2026, 0, 1, 0, 0, 0, time)).toISOString(), ...extra
});

describe('trace sequence', () => {
  it('pairs boundaries, offsets self-execution bars, attaches messages to activations, and reuses finished lanes', () => {
    const target = behavior('one');
    const diagram = traceSequence([
      entry('root', 'execution.start', 0, { attemptId: 'root', spanId: 'root', behavior: target, actor: 'client' }),
      entry('send', 'operation', 5, { spanId: 'send', attemptId: 'root', parentSpanId: 'root' }),
      entry('child', 'execution.start', 10, { attemptId: 'child', spanId: 'child', parentSpanId: 'send', behavior: target, sender: target }),
      entry('child-end', 'execution.end', 20, { attemptId: 'child', outcome: 'Consumed' }),
      entry('root-end', 'execution.end', 30, { attemptId: 'root' }),
      entry('later', 'execution.start', 40, { attemptId: 'later', behavior: target }),
      entry('later-end', 'execution.end', 50, { attemptId: 'later' })
    ]);
    const [root, child, later] = diagram.executions;
    expect([root.lane, child.lane, later.lane]).toEqual([0, 1, 0]);
    expect(child.x).toBeGreaterThan(root.x);
    expect(child.y).toBeGreaterThan(root.y);
    expect(child.y + child.height).toBeLessThan(root.y + root.height);
    expect(child.durationMilliseconds).toBe(10);
    expect(child.status).toBe('completed');
    expect(diagram.messages[1]).toMatchObject({ fromX: root.x + 9, toX: child.x + 9 });
    expect(diagram.messages).toHaveLength(3);
    expect(diagram.participants[0].actor).toBe('client');
  });

  it('preserves boundary observation order when timestamps tie', () => {
    const target = behavior('one');
    const diagram = traceSequence([
      entry('a', 'execution.start', 0, { attemptId: 'a', behavior: target }),
      entry('a-end', 'execution.end', 0, { attemptId: 'a' }),
      entry('b', 'execution.start', 0, { attemptId: 'b', behavior: target }),
      entry('b-end', 'execution.end', 0, { attemptId: 'b' })
    ]);
    const [a, b] = diagram.executions;
    expect(a.y + a.height).toBeLessThan(b.y);
    expect([a.lane, b.lane]).toEqual([0, 0]);
    expect(a.durationMilliseconds).toBe(0);
  });

  it('matches dispatch receipts only by recorded delivery and recipient, retaining unmatched messages', () => {
    const sender = behavior('sender');
    const diagram = traceSequence([
      entry('receipt', 'execution.start', 20, { attemptId: 'received', deliveryId: 'delivery', behavior: behavior('target') }),
      entry('sent', 'dispatch', 0, { deliveryId: 'delivery', behavior: behavior('target'), sender }),
      entry('unreceived', 'dispatch', 0, { deliveryId: 'delivery', behavior: behavior('other'), sender }),
      entry('unlinked', 'dispatch', 0, { behavior: behavior('target'), sender })
    ]);
    expect(diagram.messages).toHaveLength(3);
    const received = diagram.messages.find(message => message.received)!;
    expect(received.dispatch?.entryId).toBe('sent');
    expect(received.executionKey).toBe('receipt');
    expect(diagram.participants.find(participant => participant.key === received.from)?.behavior).toEqual(sender);
    expect(diagram.messages.filter(message => !message.received).map(message => message.entry.entryId))
      .toEqual(['unreceived', 'unlinked']);
  });

  it('marks interruptions and missing endings without inventing completions or matching missing IDs', () => {
    const start = entry('running', 'execution.start', 10, { attemptId: 'running', behavior: behavior('one') });
    const diagram = traceSequence([
      entry('orphan-end', 'execution.end', 0, { attemptId: 'orphan' }),
      entry('paused', 'execution.start', 0, { attemptId: 'paused', behavior: behavior('two') }),
      start,
      entry('pause', 'execution.interrupted', 20, { attemptId: 'paused' }),
      entry('legacy', 'execution.start', 25),
      entry('unowned', 'execution.end', 30)
    ]);
    expect(diagram.executions.map(execution => execution.status)).toEqual(['interrupted', 'incomplete', 'incomplete']);
    expect(diagram.executions[0].end?.entryId).toBe('pause');
    expect(diagram.executions[0].durationMilliseconds).toBeUndefined();
    expect(diagram.executions[1].y + diagram.executions[1].height).toBe(diagram.height - 30);
    expect(diagram.executions[2].end).toBeUndefined();
    const updated = traceSequence([start, entry('done', 'execution.end', 40, { attemptId: 'running' })]);
    expect(updated.executions[0]).toMatchObject({ key: 'running', status: 'completed', durationMilliseconds: 30 });
  });

  it('separates overlapping observations without inventing parent links and ignores invalid early ends', () => {
    const target = behavior('one');
    const diagram = traceSequence([
      entry('early-end', 'execution.end', 0, { attemptId: 'root' }),
      entry('root', 'execution.start', 10, { attemptId: 'root', spanId: 'root', parentSpanId: 'missing', behavior: target }),
      entry('overlap', 'execution.start', 20, { attemptId: 'overlap', behavior: target, sender: target }),
      entry('overlap-end', 'execution.end', 30, { attemptId: 'overlap' })
    ]);
    expect(diagram.executions.map(execution => execution.lane)).toEqual([0, 1]);
    expect(diagram.executions[0].status).toBe('incomplete');
    expect(diagram.executions[1].start.parentSpanId).toBeUndefined();
    expect(diagram.messages[1].fromX).toBe(diagram.executions[0].x);
  });

  it('keeps notification publishers, watchers, and unobserved recipients selectable without inventing executions', () => {
    const publisher = behavior('publisher');
    const diagram = traceSequence([
      entry('publish', 'notification.publish', 0, { behavior: publisher, name: 'Changed' }),
      entry('delivery', 'notification.delivery', 10, { sender: publisher, actor: 'watcher', name: 'Changed' })
    ]);
    expect(diagram.executions).toHaveLength(0);
    expect(diagram.messages.map(message => message.received)).toEqual([false, true]);
    expect(diagram.participants.find(participant => participant.key === diagram.messages[0].to)?.label).toBe('Unknown recipient');
    expect(diagram.participants.find(participant => participant.key === diagram.messages[1].to)?.actor).toBe('watcher');
  });

  it('groups recorded owners and descendants contiguously, keeping other callers and owner instances separate', () => {
    const owner = behavior('owner');
    const otherOwner = behavior('other-owner');
    const child = behavior('child');
    const grandchild = behavior('grandchild');
    const diagram = traceSequence([
      entry('root', 'execution.start', 0, { behavior: owner, attemptId: 'root', actor: 'client' }),
      entry('ordinary', 'execution.start', 5, { behavior: behavior('ordinary'), sender: owner }),
      entry('child', 'execution.start', 10, { behavior: child, ownerId: owner, parentId: owner, sender: owner }),
      entry('grandchild', 'execution.start', 20, { behavior: grandchild, ownerId: owner, parentId: child, sender: child }),
      entry('other-child', 'execution.start', 30, { behavior: behavior('other-child'), ownerId: otherOwner, sender: otherOwner })
    ]);
    expect(diagram.groups).toHaveLength(2);
    const group = diagram.groups.find(group => group.owner.instance === 'owner')!;
    const members = diagram.participants.filter(participant => group.members.includes(participant.key));
    expect(members.map(participant => participant.behavior?.instance)).toEqual(['owner', 'child', 'grandchild']);
    const indexes = members.map(member => diagram.participants.indexOf(member));
    expect(indexes).toEqual([indexes[0], indexes[0] + 1, indexes[0] + 2]);
    expect(diagram.groups.flatMap(group => group.members))
      .not.toContain(diagram.participants.find(participant => participant.behavior?.instance === 'ordinary')!.key);
    expect(group.internalMessages).toBe(2);
  });

  it('collapses internal observations without losing external deliveries, original endpoints, or boundary executions', () => {
    const owner = behavior('owner'), child = behavior('child'), outside = behavior('outside');
    const diagram = traceSequence([
      entry('root', 'execution.start', 0, { behavior: owner, attemptId: 'root', actor: 'client' }),
      entry('child', 'execution.start', 10, { behavior: child, ownerId: owner, sender: owner, attemptId: 'child' }),
      entry('child-end', 'execution.end', 15, { attemptId: 'child' }),
      entry('outside', 'execution.start', 20, { behavior: outside, sender: child, attemptId: 'outside' }),
      entry('outside-end', 'execution.end', 25, { attemptId: 'outside' }),
      entry('callback', 'execution.start', 30, { behavior: child, ownerId: owner, sender: outside, attemptId: 'callback' }),
      entry('callback-end', 'execution.end', 35, { attemptId: 'callback' }),
      entry('root-end', 'execution.end', 40, { attemptId: 'root' }),
      entry('unreceived', 'dispatch', 50, { behavior: outside, sender: child })
    ]);
    const originalPositions = diagram.participants.map(participant => participant.x);
    const group = diagram.groups[0];
    const collapsed = projectTraceSequence(diagram, new Set([group.key]));
    expect(collapsed.groups[0]).toMatchObject({ collapsed: true, internalMessages: 1 });
    expect(collapsed.messages.map(message => message.key)).toEqual(['root', 'outside', 'callback', 'unreceived']);
    expect(collapsed.messages.find(message => message.key === 'outside')?.from).toBe(group.key);
    expect(collapsed.messages.find(message => message.key === 'callback')?.to).toBe(group.key);
    expect(collapsed.messages.find(message => message.key === 'unreceived')?.received).toBe(false);
    expect(collapsed.executions.map(execution => execution.key)).toEqual(['root', 'outside', 'callback']);
    expect(collapsed.executions.find(execution => execution.key === 'callback')?.participant).toBe(group.key);
    expect(collapsed.width).toBeLessThan(diagram.width);
    expect(collapsed.height).toBeLessThan(diagram.height);
    expect(diagram.messages.find(message => message.key === 'outside')?.from).not.toBe(group.key);
    expect(diagram.participants.map(participant => participant.x)).toEqual(originalPositions);
    expect(projectTraceSequence(diagram, new Set()).messages.map(message => message.key))
      .toEqual(diagram.messages.map(message => message.key));
  });

  it('keeps conflicting and cyclic ownership ungrouped rather than inventing a group', () => {
    const a = behavior('a'), b = behavior('b');
    const diagram = traceSequence([
      entry('a1', 'execution.start', 0, { behavior: a, ownerId: b }),
      entry('a2', 'execution.start', 10, { behavior: a, ownerId: behavior('other') }),
      entry('b', 'execution.start', 20, { behavior: b, ownerId: a }),
      entry('self', 'execution.start', 30, { behavior: behavior('self'), ownerId: behavior('self') })
    ]);
    expect(diagram.groups).toHaveLength(0);
    expect(diagram.participants.filter(participant => ['a', 'b', 'self'].includes(participant.behavior?.instance ?? ''))
      .every(participant => participant.ownershipConflict)).toBe(true);
  });

  it('preserves communication between two collapsed groups as a boundary message', () => {
    const first = behavior('first-owner'), second = behavior('second-owner');
    const firstChild = behavior('first-child'), secondChild = behavior('second-child');
    const diagram = traceSequence([
      entry('first-root', 'execution.start', 0, { behavior: first, actor: 'client' }),
      entry('first-child', 'execution.start', 10, { behavior: firstChild, sender: first, ownerId: first }),
      entry('second-root', 'execution.start', 20, { behavior: second, actor: 'client' }),
      entry('boundary', 'execution.start', 30, { behavior: secondChild, sender: firstChild, ownerId: second }),
      entry('second-internal', 'dispatch', 40, { behavior: secondChild, sender: second })
    ]);
    const projected = projectTraceSequence(diagram, new Set(diagram.groups.map(group => group.key)));
    const boundary = projected.messages.find(message => message.key === 'boundary')!;
    expect(boundary.from).toBe(diagram.groups.find(group => group.owner.instance === 'first-owner')!.key);
    expect(boundary.to).toBe(diagram.groups.find(group => group.owner.instance === 'second-owner')!.key);
    expect(boundary.from).not.toBe(boundary.to);
    expect(projected.messages.map(message => message.key)).toEqual(['first-root', 'second-root', 'boundary']);
    expect(projected.groups.map(group => group.internalMessages)).toEqual([1, 1]);
  });
});
