<script lang="ts">
  import { executionStatus, type SequenceSelection, type TraceSequenceDiagram } from './traceSequence';

  let { diagram, selected, onselect, ontogglegroup }: {
    diagram: TraceSequenceDiagram; selected?: SequenceSelection; onselect: (selection: SequenceSelection) => void;
    ontogglegroup: (key: string) => void;
  } = $props();
  const id = $props.id();
  const arrowId = `${id}-arrow`;
  const labels = $derived(new Map(diagram.participants.map(participant => [participant.key, participant.label])));
  const groups = $derived(new Map(diagram.groups.map(group => [group.key, group])));
  const isSelected = (kind: SequenceSelection['kind'], key: string) => selected?.kind === kind && selected.key === key;
  function activate(event: KeyboardEvent, selection: SequenceSelection) {
    if (event.key !== 'Enter' && event.key !== ' ') return;
    event.preventDefault();
    onselect(selection);
  }
  function messagePath(from: number, to: number, y: number, self: boolean) {
    if (self) return `M ${from} ${y - 22} H ${Math.max(from, to) + 52} V ${y} H ${to}`;
    return `M ${from} ${y} H ${to}`;
  }
  function toggle(event: KeyboardEvent, key: string) {
    if (event.key !== 'Enter' && event.key !== ' ') return;
    event.preventDefault();
    ontogglegroup(key);
  }
</script>

<!-- svelte-ignore a11y_no_noninteractive_tabindex (Scrollable viewport needs direct keyboard access.) -->
<div class="sequence-viewport min-h-0 flex-1" role="region" aria-label="Sequence diagram viewport" tabindex="0">
  <svg class="block" role="group" aria-label="Observed communication sequence" width={diagram.width} height={diagram.height}>
    <title>Observed communication sequence</title>
    <desc>Time flows down in observation order, not to scale. Select a participant, execution bar, or message to inspect it. Dashed bars have no observed completion.</desc>
    <defs><marker id={arrowId} markerWidth="8" markerHeight="8" refX="7" refY="4" orient="auto"><path d="M0 0 L8 4 L0 8 Z" fill="context-stroke" /></marker></defs>
    {#each diagram.groups as group (group.key)}
      <rect class="group-frame" x={group.x} y="4" width={group.width} height={diagram.height - 12} rx="6" />
      <g role="button" tabindex="0" aria-label={`${group.collapsed ? 'Expand' : 'Collapse'} behavioral group ${group.label}`}
        aria-expanded={!group.collapsed} onclick={() => ontogglegroup(group.key)}
        onkeydown={event => toggle(event, group.key)}>
        <rect class="header hit-target" x={group.x + 6} y="10" width="28" height="28" rx="4" />
        <text x={group.x + 20} y="29" text-anchor="middle" fill="currentColor" font-size="18">{group.collapsed ? '+' : '-'}</text>
      </g>
      <g role="button" tabindex="0" aria-label={`Behavioral group ${group.label}`} aria-pressed={isSelected('group', group.key)}
        onclick={() => onselect({ kind: 'group', key: group.key })}
        onkeydown={event => activate(event, { kind: 'group', key: group.key })}>
        <title>{group.label} · {group.members.length} behaviors{group.collapsed ? ` · ${group.internalMessages} internal messages hidden` : ''}</title>
        <rect class="header hit-target" x={group.x + 40} y="10" width={group.width - 46} height="28" rx="4" />
        <foreignObject x={group.x + 46} y="13" width={group.width - 58} height="22" pointer-events="none">
          <div class="truncate text-xs leading-[22px]">{group.label}</div>
        </foreignObject>
      </g>
    {/each}
    {#each diagram.participants as participant (participant.key)}
      {@const kind = participant.groupKey ? 'group' : 'participant'}
      <line x1={participant.x} x2={participant.x} y1={76 + diagram.headerOffset} y2={diagram.height - 20} stroke="currentColor" stroke-dasharray="4 4" opacity="0.4" />
      <g role="button" tabindex="0" aria-label={participant.groupKey ? `Group lifeline ${groups.get(participant.groupKey)?.label}` : `Participant ${participant.label}`}
        aria-pressed={isSelected(kind, participant.key)}
        onclick={() => onselect({ kind, key: participant.key })}
        onkeydown={event => activate(event, { kind, key: participant.key })}>
        <title>{participant.label}</title>
        <rect class="header hit-target" x={participant.x - 120} y={8 + diagram.headerOffset} width="240" height="60" rx="4" />
        <foreignObject x={participant.x - 114} y={12 + diagram.headerOffset} width="228" height="52" pointer-events="none">
          <div class="flex h-full items-center justify-center overflow-hidden text-center text-xs wrap-anywhere">{participant.label}</div>
        </foreignObject>
      </g>
    {/each}
    {#each diagram.executions as execution (execution.key)}
      <g role="button" tabindex="0" aria-label={`Execution ${execution.start.name ?? 'Unknown event'} · ${labels.get(execution.participant)} · ${executionStatus(execution)}`}
        aria-pressed={isSelected('execution', execution.key)} data-attempt-id={execution.start.attemptId}
        data-sequence-kind="execution" data-status={execution.status}
        onclick={() => onselect({ kind: 'execution', key: execution.key })}
        onkeydown={event => activate(event, { kind: 'execution', key: execution.key })}>
        <title>{execution.start.name} · {executionStatus(execution)}{execution.durationMilliseconds != null ? ` · ${execution.durationMilliseconds.toFixed(2)} ms` : ''}</title>
        <rect class="activation hit-target" x={execution.x - 9} y={execution.y} width="18" height={execution.height}
          stroke-dasharray={execution.status === 'completed' ? undefined : '5 3'} />
        {#if execution.status !== 'completed'}
          <text x={execution.x} y={execution.y + execution.height + 13} text-anchor="middle" font-size="10" fill="currentColor">?</text>
        {/if}
      </g>
    {/each}
    {#each diagram.messages as message (message.key)}
      {@const self = message.from === message.to}
      {@const path = messagePath(message.fromX, message.toX, message.y, self)}
      <g role="button" tabindex="0" aria-label={`Message ${message.entry.name ?? 'Unknown event'} · ${message.received ? 'receipt observed' : 'receipt not observed'}`}
        aria-pressed={isSelected('message', message.key)} data-sequence-kind="message"
        onclick={() => onselect({ kind: 'message', key: message.key })}
        onkeydown={event => activate(event, { kind: 'message', key: message.key })}>
        <title>{message.entry.name} · {message.received ? 'receipt observed' : 'receipt not observed'}</title>
        <path class="message-hit hit-target" d={path} />
        <path class="message" d={path} stroke-dasharray={message.received ? undefined : '5 4'} marker-end={`url(#${arrowId})`} />
        <text x={self ? Math.max(message.fromX, message.toX) + 56 : (message.fromX + message.toX) / 2}
          y={message.y - (self ? 31 : 9)} text-anchor={self ? 'start' : 'middle'} fill="currentColor" font-size="11">
          {message.entry.name ?? 'Unknown event'}{message.received ? '' : ' (receipt not observed)'}
        </text>
      </g>
    {/each}
  </svg>
</div>

<style>
  .sequence-viewport { overflow-x: scroll; overflow-y: auto; scrollbar-gutter: stable; }
  .sequence-viewport::-webkit-scrollbar { height: 14px; width: 12px; }
  .sequence-viewport::-webkit-scrollbar-track { background: var(--color-surface-950, Canvas); }
  .sequence-viewport::-webkit-scrollbar-thumb { background: var(--color-surface-500, GrayText); border: 2px solid var(--color-surface-950, Canvas); border-radius: 7px; }
  .group-frame { fill: var(--color-surface-950, Canvas); stroke: var(--sfv-border, GrayText); stroke-dasharray: 6 3; }
  g[role="button"] { cursor: pointer; outline: none; }
  .header, .activation { fill: var(--color-surface-100-900, Canvas); stroke: currentColor; stroke-width: 1.5; }
  .message, .message-hit { fill: none; stroke: currentColor; }
  .message { pointer-events: none; }
  .message-hit { stroke: transparent; stroke-width: 18; }
  g[aria-pressed="true"] { color: var(--sfv-selection, #138abd); }
  g[aria-pressed="true"] .activation, g[aria-pressed="true"] .header {
    fill: var(--sfv-selection, #138abd); stroke: var(--sfv-selection-foreground, #080f13);
  }
  g[aria-pressed="true"] foreignObject { color: var(--sfv-selection-foreground, #080f13); }
  g[aria-pressed="true"] .message { stroke-width: 3; }
  g:focus-visible .hit-target { stroke: var(--sfv-selection, #138abd); stroke-width: 3; }
  g:focus-visible .message-hit { stroke-opacity: 0.3; stroke-width: 18; }
</style>
