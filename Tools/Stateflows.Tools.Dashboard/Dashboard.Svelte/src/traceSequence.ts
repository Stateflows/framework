import type { BehaviorId, TraceEntry } from './model';

export type SequenceSelection = { kind: 'execution' | 'message' | 'participant' | 'group'; key: string };
export type SequenceParticipant = {
  key: string; label: string; x: number; behavior?: BehaviorId; actor?: string;
  groupKey?: string; ownershipConflict?: boolean;
};
export type SequenceGroup = {
  key: string; label: string; owner: BehaviorId; members: string[]; internalMessages: number;
  collapsed: boolean; x: number; width: number;
};
export type SequenceExecution = {
  key: string; start: TraceEntry; end?: TraceEntry; participant: string;
  status: 'completed' | 'interrupted' | 'incomplete'; durationMilliseconds?: number;
  lane: number; x: number; y: number; height: number;
};
export type SequenceMessage = {
  key: string; entry: TraceEntry; dispatch?: TraceEntry; received: boolean;
  from: string; to: string; executionKey?: string; senderExecutionKey?: string; y: number; fromX: number; toX: number;
};
export type TraceSequenceDiagram = {
  participants: SequenceParticipant[]; executions: SequenceExecution[]; messages: SequenceMessage[];
  groups: SequenceGroup[]; observations: TraceEntry[]; headerOffset: number; width: number; height: number;
};

export function traceBehaviorLabel(id?: BehaviorId | null) {
  return id ? `${id.behaviorClass.type} · ${id.behaviorClass.name} · ${id.instance || '(default)'}` : 'Unknown behavior';
}

export function executionStatus(execution: SequenceExecution) {
  return execution.status === 'completed' ? execution.end?.outcome ?? 'Completed'
    : execution.status === 'interrupted' ? 'Incomplete: collection paused' : 'End not observed (running or incomplete)';
}

/** Vertical distances represent ordered observations, not elapsed time or inferred call duration. */
export function traceSequence(entries: readonly TraceEntry[]): TraceSequenceDiagram {
  const participants = new Map<string, SequenceParticipant>();
  const participant = (behavior?: BehaviorId | null, actor?: string | null, unknown = 'Unknown recipient') => {
    const key = behavior ? `behavior:${JSON.stringify([behavior.behaviorClass.type, behavior.behaviorClass.name, behavior.instance])}`
      : actor ? `actor:${actor}` : `unknown:${unknown}`;
    if (!participants.has(key)) participants.set(key, {
      key, label: behavior ? traceBehaviorLabel(behavior) : actor ? `External · ${actor}` : unknown,
      behavior: behavior ?? undefined, actor: behavior ? undefined : actor ?? undefined, x: 0
    });
    return key;
  };
  const ordered = [...entries].sort((a, b) => a.timestamp.localeCompare(b.timestamp));
  const keys = new Map(entries.map((entry, index) => [entry, entry.entryId ??
    `${entry.kind}:${entry.spanId ?? entry.attemptId ?? entry.deliveryId ?? ''}:${entry.timestamp}:${index}`]));
  const dispatches = new Map<string, TraceEntry>();
  const deliveryKey = (entry: TraceEntry) => entry.deliveryId && entry.behavior
    ? JSON.stringify([entry.deliveryId, entry.behavior.behaviorClass.type, entry.behavior.behaviorClass.name, entry.behavior.instance]) : undefined;
  const boundaries = new Map<string, TraceEntry[]>();
  const spans = new Map<string, TraceEntry>();
  for (const entry of ordered) {
    if (entry.spanId && (entry.kind === 'execution.start' || entry.kind === 'operation') && !spans.has(entry.spanId))
      spans.set(entry.spanId, entry);
    const delivery = entry.kind === 'dispatch' && deliveryKey(entry);
    if (delivery && !dispatches.has(delivery)) dispatches.set(delivery, entry);
    const id = entry.attemptId ?? entry.spanId;
    if (id && (entry.kind === 'execution.end' || entry.kind === 'execution.interrupted')) {
      const existing = boundaries.get(id) ?? [];
      existing.push(entry);
      boundaries.set(id, existing);
    }
  }
  const executions: SequenceExecution[] = [];
  const messages: SequenceMessage[] = [];
  const receivedDeliveries = new Set<string>();
  for (const entry of ordered) {
    if (entry.kind !== 'execution.start') continue;
    const id = entry.attemptId ?? entry.spanId;
    const end = id ? boundaries.get(id)?.find(boundary => boundary.timestamp >= entry.timestamp) : undefined;
    const elapsed = end ? Date.parse(end.timestamp) - Date.parse(entry.timestamp) : NaN;
    const execution: SequenceExecution = {
      key: keys.get(entry)!, start: entry, end, participant: participant(entry.behavior),
      status: end?.kind === 'execution.end' ? 'completed' : end ? 'interrupted' : 'incomplete',
      durationMilliseconds: end?.kind === 'execution.end'
        ? end.durationMilliseconds ?? (Number.isFinite(elapsed) && elapsed >= 0 ? elapsed : undefined) : undefined,
      lane: 0, x: 0, y: 0, height: 0
    };
    executions.push(execution);
    const delivery = deliveryKey(entry);
    const dispatch = delivery ? dispatches.get(delivery) : undefined;
    if (delivery) receivedDeliveries.add(delivery);
    messages.push({
      key: keys.get(entry)!, entry, dispatch, received: true, executionKey: execution.key,
      from: participant(entry.sender ?? dispatch?.sender, entry.actor ?? dispatch?.actor, 'Unknown sender'),
      to: execution.participant, y: 0, fromX: 0, toX: 0
    });
  }
  for (const entry of ordered) {
    if (entry.kind === 'dispatch') {
      const delivery = deliveryKey(entry);
      if (delivery && receivedDeliveries.has(delivery)) continue;
      messages.push({
        key: keys.get(entry)!, entry, received: false,
        from: participant(entry.sender, entry.actor, 'Unknown sender'), to: participant(entry.behavior),
        y: 0, fromX: 0, toX: 0
      });
    } else if (entry.kind === 'notification.publish' || entry.kind === 'notification.delivery') {
      messages.push({
        key: keys.get(entry)!, entry, received: entry.kind === 'notification.delivery',
        from: participant(entry.sender ?? entry.behavior, null, 'Unknown publisher'),
        to: entry.kind === 'notification.delivery' ? participant(null, entry.actor, 'Unknown watcher')
          : participant(null, null, 'Unknown recipient'),
        y: 0, fromX: 0, toX: 0
      });
    }
  }
  messages.sort((a, b) => a.entry.timestamp.localeCompare(b.entry.timestamp));
  const executionsByAttempt = new Map(executions.filter(execution => execution.start.attemptId)
    .map(execution => [execution.start.attemptId, execution]));
  for (const message of messages) {
    const parentSpan = message.entry.parentSpanId ?? message.dispatch?.parentSpanId;
    const parent = parentSpan ? spans.get(parentSpan) : undefined;
    const sender = parent?.attemptId ? executionsByAttempt.get(parent.attemptId) : undefined;
    if (sender?.participant === message.from) message.senderExecutionKey = sender.key;
  }
  const ownership = new Map<string, Set<string>>();
  for (const entry of ordered) {
    if (!entry.behavior || !entry.ownerId) continue;
    const key = participant(entry.behavior);
    const ownerKey = participant(entry.ownerId);
    const owners = ownership.get(key) ?? new Set<string>();
    owners.add(ownerKey);
    ownership.set(key, owners);
  }
  const participantKeys = new Set([...messages.flatMap(message => [message.from, message.to]),
    ...executions.map(execution => execution.participant), ...participants.keys()]);
  const roots = new Map<string, string | null>();
  const root = (key: string) => {
    const path = new Set<string>();
    let current = key;
    while (ownership.has(current) && !roots.has(current)) {
      const owners = ownership.get(current)!;
      if (path.has(current) || owners.size !== 1) {
        for (const item of path) roots.set(item, null);
        roots.set(current, null);
        return null;
      }
      path.add(current);
      current = owners.values().next().value!;
    }
    const result = roots.has(current) ? roots.get(current)! : current;
    for (const item of path) roots.set(item, result);
    return result;
  };
  const byOwner = new Map<string, SequenceGroup>();
  for (const key of participantKeys) {
    const ownerKey = root(key);
    if (ownerKey === null) {
      participants.get(key)!.ownershipConflict = true;
      continue;
    }
    if (key === ownerKey) continue;
    let group = byOwner.get(ownerKey);
    if (!group) {
      const owner = participants.get(ownerKey)!;
      group = { key: `group:${ownerKey}`, label: owner.label, owner: owner.behavior!, members: [ownerKey],
        internalMessages: 0, collapsed: false, x: 0, width: 0 };
      byOwner.set(ownerKey, group);
    }
    group.members.push(key);
  }
  const groups = [...byOwner.values()];
  const membership = new Map(groups.flatMap(group => group.members.map(member => [member, group])));
  for (const message of messages) {
    const group = membership.get(message.from);
    if (group && group === membership.get(message.to)) group.internalMessages++;
  }
  const columns: SequenceParticipant[] = [];
  const placed = new Set<string>();
  for (const key of participantKeys) {
    if (placed.has(key)) continue;
    const group = membership.get(key);
    const members = group?.members ?? [key];
    for (const member of members) {
      if (placed.has(member)) continue;
      placed.add(member);
      columns.push(participants.get(member)!);
    }
  }
  return layoutSequence(columns, executions, messages, groups, ordered);
}

/** Project collapsed ownership groups without changing the original endpoints used by inspection. */
export function projectTraceSequence(diagram: TraceSequenceDiagram, collapsed: ReadonlySet<string>): TraceSequenceDiagram {
  if (!diagram.groups.some(group => collapsed.has(group.key))) return diagram;
  const groups = diagram.groups.map(group => ({ ...group, collapsed: collapsed.has(group.key) }));
  const membership = new Map(groups.filter(group => group.collapsed)
    .flatMap(group => group.members.map(member => [member, group])));
  const participants: SequenceParticipant[] = [];
  const placed = new Set<string>();
  for (const participant of diagram.participants) {
    const group = membership.get(participant.key);
    const key = group?.key ?? participant.key;
    if (placed.has(key)) continue;
    placed.add(key);
    participants.push(group ? {
      key, label: `${group.members.length} behaviors · ${group.internalMessages} internal messages hidden`,
      groupKey: key, x: 0
    } : { ...participant });
  }
  const messages = diagram.messages.flatMap(message => {
    const from = membership.get(message.from)?.key ?? message.from;
    const to = membership.get(message.to)?.key ?? message.to;
    return from === to && membership.has(message.from) ? [] : [{ ...message, from, to }];
  });
  const visibleExecutions = new Set(messages.map(message => message.executionKey));
  const executions = diagram.executions.flatMap(execution => {
    const group = membership.get(execution.participant);
    return group && !visibleExecutions.has(execution.key) ? [] : [{
      ...execution, participant: group?.key ?? execution.participant, lane: 0
    }];
  });
  return layoutSequence(participants, executions, messages, groups, diagram.observations);
}

function layoutSequence(columns: SequenceParticipant[], executions: SequenceExecution[], messages: SequenceMessage[],
  groups: SequenceGroup[], ordered: readonly TraceEntry[]): TraceSequenceDiagram {
  const participants = new Map(columns.map(participant => [participant.key, participant]));
  const observations = new Set<TraceEntry>(messages.map(message => message.entry));
  for (const execution of executions) {
    observations.add(execution.start);
    if (execution.end) observations.add(execution.end);
  }
  const visibleObservations = ordered.filter(entry => observations.has(entry));
  const headerOffset = groups.length ? 48 : 0;
  const rows = new Map(visibleObservations.map((entry, index) => [entry, 110 + headerOffset + index * 56]));
  const height = 150 + headerOffset + rows.size * 56;
  const lanes = new Map<string, SequenceExecution[]>();
  const maxLanes = new Map<string, number>();
  for (const execution of executions) {
    execution.y = rows.get(execution.start)!;
    execution.height = execution.end ? Math.max(28, rows.get(execution.end)! - execution.y) : height - execution.y - 30;
    const overlapping = (lanes.get(execution.participant) ?? []).filter(other => other.y + other.height >= execution.y);
    const used = new Set(overlapping.map(other => other.lane));
    while (used.has(execution.lane)) execution.lane++;
    overlapping.push(execution);
    lanes.set(execution.participant, overlapping);
    maxLanes.set(execution.participant, Math.max(maxLanes.get(execution.participant) ?? 0, execution.lane));
  }
  const bounds = new Map<string, { left: number; right: number }>();
  let width = 0;
  for (const item of columns) {
    const columnWidth = Math.max(260, 240 + (maxLanes.get(item.key) ?? 0) * 12);
    item.x = width + 130;
    bounds.set(item.key, { left: width, right: width + columnWidth });
    width += columnWidth;
  }
  for (const group of groups) {
    const members = (group.collapsed ? [group.key] : group.members).map(key => bounds.get(key)!);
    group.x = Math.min(...members.map(member => member.left)) + 4;
    group.width = Math.max(...members.map(member => member.right)) - group.x - 4;
  }
  for (const execution of executions)
    execution.x = participants.get(execution.participant)!.x + execution.lane * 12;
  const executionsByKey = new Map(executions.map(execution => [execution.key, execution]));
  for (const message of messages) {
    message.y = rows.get(message.entry)!;
    const candidate = message.senderExecutionKey ? executionsByKey.get(message.senderExecutionKey) : undefined;
    const sender = candidate?.participant === message.from && candidate.y <= message.y &&
      candidate.y + candidate.height >= message.y ? candidate : undefined;
    const recipient = message.executionKey ? executionsByKey.get(message.executionKey) : undefined;
    const from = sender?.x ?? participants.get(message.from)!.x;
    const to = recipient?.x ?? participants.get(message.to)!.x;
    const self = message.from === message.to;
    const direction = self || to > from ? 1 : -1;
    message.fromX = from + (sender ? direction * 9 : 0);
    message.toX = to + (recipient ? (self ? 9 : -direction * 9) : 0);
    if (self) {
      const label = `${message.entry.name ?? 'Unknown event'}${message.received ? '' : ' (receipt not observed)'}`;
      width = Math.max(width, Math.max(message.fromX, message.toX) + 72 + label.length * 11);
    }
  }
  return { participants: columns, executions, messages, groups, observations: visibleObservations,
    headerOffset, width: Math.max(520, width), height };
}
