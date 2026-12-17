<script lang="ts">
  const paths = {
    api: 'M8 5H4v14h4 M16 5h4v14h-4 M10 15l4-6',
    connect: 'M10 7V4m4 3V4 M7 7h10v4a5 5 0 0 1-10 0V7 M12 16v4',
    play: 'M8 5l11 7-11 7z',
    pause: 'M8 5v14 M16 5v14',
    clear: 'M4 7h16 M9 7V4h6v3 M6 7l1 13h10l1-13 M10 10v7m4-7v7',
    back: 'M19 12H5m6-6-6 6 6 6',
    refresh: 'M20 7v5h-5 M4 17v-5h5 M6 7a7 7 0 0 1 11-2l3 3 M4 16l3 3a7 7 0 0 0 11-2',
    more: 'M6 9l6 6 6-6 M6 15l6 6 6-6',
    step: 'M5 5l10 7-10 7z M19 5v14',
    detach: 'M9 5H4v14h5 M13 8l5 4-5 4 M8 12h10',
    add: 'M12 5v14 M5 12h14',
    close: 'M6 6l12 12 M18 6 6 18',
    parent: 'M12 20V4m-6 6 6-6 6 6',
    list: 'M9 6h11 M9 12h11 M9 18h11 M4 6h.01 M4 12h.01 M4 18h.01',
    diagram: 'M4 4h6v6H4z M14 14h6v6h-6z M7 10v7h7',
    breakpoint: 'M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16z M9 9h6v6H9z',
    details: 'M5 4h14v16H5z M8 8h8m-8 4h8m-8 4h5'
  };
  let { name }: { name: keyof typeof paths } = $props();
</script>

<svg class="size-4 shrink-0" viewBox="0 0 24 24" fill="none" stroke="currentColor"
  stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" data-command-icon={name}>
  <path d={paths[name]} />
</svg>
