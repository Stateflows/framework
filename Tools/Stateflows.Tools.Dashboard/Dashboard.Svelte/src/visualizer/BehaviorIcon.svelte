<script lang="ts">
  import BehaviorGlyph from './BehaviorGlyph.svelte';
  import { hostedBehaviorLabel } from './elementKindLabel.js';
  import type { EmbeddedBehavior } from './model.js';
  let { behavior, elementId, stateHosted, onopen }: {
    behavior: EmbeddedBehavior; elementId: string; stateHosted: boolean; onopen: (behavior: EmbeddedBehavior, elementId: string) => void;
  } = $props();
  const tooltip = $derived(stateHosted ? hostedBehaviorLabel(behavior.type) : undefined);
</script>

<button class="embedded-behavior nodrag nopan"
  aria-label={`Open ${behavior.type} ${behavior.name}`} title={`${tooltip ?? `Open ${behavior.type}`}: ${behavior.name}`}
  onclick={event => { event.stopPropagation(); onopen(behavior, elementId); }}>
  <BehaviorGlyph kind={behavior.type} {tooltip} />
</button>

<style>
  button { position: relative; z-index: 1; display: inline-flex; vertical-align: middle; align-items: center; justify-content: center;
    width: 18px; height: 18px; padding: 0; margin-left: 4px; border: 0; background: transparent; color: inherit; cursor: pointer; }
</style>
