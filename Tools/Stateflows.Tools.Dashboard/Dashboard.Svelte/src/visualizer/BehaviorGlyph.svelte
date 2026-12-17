<script lang="ts">
  import { elementKindLabel } from './elementKindLabel.js';
  let { kind, tooltip = elementKindLabel(kind), class: className }: { kind: string; tooltip?: string; class?: string } = $props();
</script>

<svg class={className} width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor"
  stroke-width="1.5" aria-hidden="true" data-icon-kind={kind}>
  <title>{tooltip}</title>
  {#if kind === 'Activity'}
    <circle cx="4" cy="12" r="2" /><path d="M6 12 H9 M15 12 H20 M18 10 L20 12 L18 14" />
    <rect x="9" y="7" width="6" height="10" rx="2" />
  {:else if kind === 'StateMachine'}
    <rect x="2" y="3" width="20" height="18" rx="3" /><path d="M5 8 H19 M8 16 H16" />
    <rect x="5" y="13" width="4" height="5" rx="1" /><rect x="15" y="13" width="4" height="5" rx="1" />
  {:else if kind === 'Entity'}
    <ellipse cx="12" cy="6" rx="7" ry="3" /><path d="M5 6v12c0 4 14 4 14 0V6 M5 12c0 4 14 4 14 0" />
  {:else if kind === 'AIAgent'}
    <rect x="5" y="8" width="14" height="11" rx="2" /><path d="M12 8V4m-2 0h4 M8 12h1m6 0h1m-7 4h6" />
  {:else}
    <path d="M9 5 L18 12 L9 19 Z" />
  {/if}
</svg>
