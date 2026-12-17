<script lang="ts">
  import BreakpointButton from './BreakpointButton.svelte';
  import type { BreakpointTarget, LabelParts } from './model.js';
  let { parts, elementId, allowBreakpoints, canBreakpoint, breakpoints, ontoggle }: {
    parts: LabelParts; elementId: string; allowBreakpoints: boolean;
    canBreakpoint?: (target: BreakpointTarget) => boolean;
    breakpoints: readonly BreakpointTarget[]; ontoggle: (target: BreakpointTarget) => void;
  } = $props();
  const guard = $derived({ elementId, operation: 'transition.guard' });
  const effect = $derived({ elementId, operation: 'transition.effect' });
  const showGuard = $derived(allowBreakpoints && canBreakpoint?.(guard) !== false);
  const showEffect = $derived(allowBreakpoints && canBreakpoint?.(effect) !== false);
</script>

{#snippet trigger()}
  {#if parts.trigger}<span>{parts.trigger}</span>{:else if showGuard}<i>default</i>{/if}
{/snippet}

<span class="breakpoint-site transition-site">{#if showGuard && (!canBreakpoint || !parts.guard)}<span class="breakpoint-slot"><BreakpointButton target={guard} {breakpoints} {ontoggle} /></span>{/if}{@render trigger()}{#if showEffect && canBreakpoint && !parts.effect}<span class="breakpoint-slot"><BreakpointButton target={effect} {breakpoints} {ontoggle} /></span>{/if}</span>{#if parts.guard}<span class="breakpoint-site guard-part">{parts.trigger || showGuard ? ' [' : '['}{#if showGuard}<span class="breakpoint-slot"><BreakpointButton target={guard} {breakpoints} {ontoggle} /></span>{/if}{parts.guard}]</span>{/if}{#if parts.effect}<span class="breakpoint-site effect-part">{parts.trigger || parts.guard || showGuard ? ' / ' : '/ '}{#if showEffect}<span class="breakpoint-slot"><BreakpointButton target={effect} {breakpoints} {ontoggle} /></span>{/if}{parts.effect}</span>{/if}

<style>
  .breakpoint-site { white-space: nowrap; }
  .breakpoint-slot { display: inline-block; width: 18px; height: 0; position: relative; }
</style>
