<script lang="ts">
  import type { HTMLInputAttributes } from 'svelte/elements';
  import { focusOnFind } from './focusOnFind';

  let { value = $bindable(), onfind, ...attributes }: {
    value: string;
    onfind?: () => void;
  } & Pick<HTMLInputAttributes, 'aria-label' | 'aria-controls' | 'aria-activedescendant' | 'placeholder' |
    'oninput' | 'onkeydown' | 'onblur'> = $props();
</script>

<span class="relative block">
  <svg class="search-input-icon pointer-events-none absolute start-2 top-1/2 hidden size-4 -translate-y-1/2"
    viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true">
    <circle cx="10.5" cy="10.5" r="6.5" />
    <path d="m16 16 4 4" />
  </svg>
  <input class="input search-input" type="search" {...attributes}
    use:focusOnFind={onfind} bind:value />
</span>
