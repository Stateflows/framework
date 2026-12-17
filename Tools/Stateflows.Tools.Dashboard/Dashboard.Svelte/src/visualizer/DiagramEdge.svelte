<script module lang="ts">
  import type { LayoutEdge, ElementObservation, BreakpointTarget } from './model.js';
  import type { Crossing } from './edgePath.js';

  export type EdgeData = { model: LayoutEdge; crossings: readonly (readonly Crossing[])[]; focused: boolean; observations: readonly ElementObservation[];
    allowBreakpoints: boolean; canBreakpoint?: (target: BreakpointTarget) => boolean;
    breakpoints: readonly BreakpointTarget[]; ontogglebreakpoint: (target: BreakpointTarget) => void };

  function transitionColor(selected: boolean, focused: boolean, observation?: ElementObservation,
    idleColor = 'var(--sfv-edge, #94a3b8)') {
    return selected ? 'var(--sfv-selection, #c4b5fd)'
      : focused ? 'var(--sfv-focus, #fbbf24)'
      : observation?.status === 'failed' ? 'var(--sfv-failed, #fb7185)'
      : ['waiting', 'guard-rejected'].includes(observation?.status ?? '') ? 'var(--sfv-waiting, #fbbf24)'
      : ['taken', 'executed'].includes(observation?.status ?? '') ? 'var(--sfv-success, #34d399)'
      : idleColor;
  }
</script>
<script lang="ts">
  import { BaseEdge, EdgeLabel, type EdgeProps, type Edge } from '@xyflow/svelte';
  import { routedPath, selectedTransitionStrokeWidth, transitionArrowTransform } from './edgePath.js';
  import OperationText from './OperationText.svelte';
  import BreakpointButton from './BreakpointButton.svelte';
  let { id, data, selected }: EdgeProps<Edge<EdgeData>> = $props();
  let model = $derived(data!.model);
  let observation = $derived(data!.observations.at(-1));
  let path = $derived(model.paths.map((points, index) => routedPath(points, model.routing, data!.crossings[index])).join(' '));
  let color = $derived(transitionColor(selected === true, data!.focused, observation));
  let strokeWidth = $derived(selected || observation || data!.focused ? selectedTransitionStrokeWidth : 1.5);
  let arrow = $derived(transitionArrowTransform(model.paths.at(-1), strokeWidth));
  let labelColor = $derived(selected ? `var(--sfv-selection-foreground, ${color})`
    : transitionColor(false, data!.focused, observation, 'var(--sfv-edge-label, var(--sfv-edge, #94a3b8))'));
  let tokenNames = $derived(model.tokenNames?.length
    ? ` · ${model.tokenNames.join(', ')}${model.targetTokenNames?.length ? ` → ${model.targetTokenNames.join(', ')}` : ''}` : '');
  let caption = $derived(`${model.label}${tokenNames}${model.hiddenEndpoints ? ' [hidden endpoint]' : ''}${observation ? ` · ${observation.status}` : ''}${observation?.tokenCount !== undefined ? ` ${observation.tokenCount}/${observation.requiredTokens ?? '?'}` : ''}`);
  const flow = $derived({ elementId: model.id, operation: 'flow.activate' });
  const showFlow = $derived(data!.allowBreakpoints && data!.canBreakpoint?.(flow) === true);
  const showTransition = $derived(data!.allowBreakpoints && !!model.parts);
  const labelPosition = $derived.by(() => {
    if (model.labelPosition) return model.labelPosition;
    if (!showFlow && !showTransition) return undefined;
    const points = model.paths[0];
    if (!points || points.length < 2) return undefined;
    const mid = Math.floor(points.length / 2);
    return { x: (points[mid - 1].x + points[mid].x) / 2, y: (points[mid - 1].y + points[mid].y) / 2 };
  });
</script>

<BaseEdge {id} {path} interactionWidth={20}
  style={`stroke: ${color}; stroke-width: ${strokeWidth}; ${model.target === undefined || observation?.status === 'guard-rejected' ? 'stroke-dasharray: 6 4;' : ''}`} />
<!-- Paint the arrow with its edge rather than switching shared SVG marker references. -->
{#if arrow}
  <polyline class="transition-arrow" transform={arrow} points="-5,-4 0,0 -5,4 -5,-4"
    style:stroke={color} style:fill={color} stroke-linecap="round" stroke-linejoin="round" pointer-events="none" aria-hidden="true" />
{/if}
{#if labelPosition && (caption || showTransition || showFlow)}
  <EdgeLabel x={labelPosition.x} y={labelPosition.y} transparent style="padding:0">
    <span class="edge-label" class:selected class:focused={data!.focused} class:empty={!caption && !data!.allowBreakpoints} data-edge-id={id}
      style:color={labelColor}
      title={`${model.source} → ${model.target ?? '(internal)'}\n${caption}`}>
      {#if model.parts}
        <OperationText parts={model.parts} elementId={model.id} allowBreakpoints={data!.allowBreakpoints} canBreakpoint={data!.canBreakpoint}
          breakpoints={data!.breakpoints} ontoggle={data!.ontogglebreakpoint} />
        {caption.slice(model.label.length)}
      {:else}
        {#if showFlow}
          <span class="breakpoint-site flow-breakpoint"><BreakpointButton target={flow}
            breakpoints={data!.breakpoints} ontoggle={data!.ontogglebreakpoint} /></span>
        {/if}{caption}
      {/if}
    </span>
  </EdgeLabel>
{/if}

<style>
  .edge-label { display: block; font: 11px/18px var(--sfv-font, system-ui, sans-serif);
    background: var(--sfv-label-bg, #0b1424ed); padding: 1px 3px; white-space: nowrap; pointer-events: none;
    border: 0; outline: 0; box-shadow: none; }
  .edge-label:has(:global(.breakpoint)) { pointer-events: auto; }
  .selected { font-weight: 650; }
  .focused { outline: 2px solid var(--sfv-focus, #fbbf24); }
  .empty { background: transparent; }
  .flow-breakpoint { display: inline-block; position: relative; width: 18px; }
</style>
