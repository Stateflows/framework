<script lang="ts">
  import { Combobox, Portal, useListCollection } from '@skeletonlabs/skeleton-svelte';
  import type { InstanceDiscovery } from './instanceDiscovery.svelte';
  import { instanceLabel } from './model';

  let { discovery, instance, onchoose }: {
    discovery: InstanceDiscovery; instance?: string; onchoose: (instance: string) => void;
  } = $props();

  let edited = $state<string>();
  const input = $derived(edited ?? (instance === undefined ? '' : instanceLabel(instance)));
  const query = $derived(edited?.trim() ?? '');
  const rows = $derived(discovery.rows.filter(row => instanceLabel(row.instance).toLowerCase().includes(query.toLowerCase())));
  const exact = $derived(rows.find(row => row.instance === query || !row.instance && query === instanceLabel('')));
  const option = (instance: string) => ({ value: `id:${instance}`, label: instanceLabel(instance) });
  const items = $derived([
    ...(query ? [exact ? option(exact.instance) : { value: `id:${query}`, label: `Open "${query}"` }] : []),
    ...rows.filter(row => !query || row !== exact).map(row => option(row.instance)),
    ...(discovery.next != null ? [{ value: 'more', label: discovery.busy ? 'Loading instances…' : 'Load more instances', disabled: discovery.busy }] : [])
  ]);
  const collection = $derived(useListCollection({ items }));
</script>

<Combobox class="w-44 shrink-0" {collection} inputValue={input}
  value={instance === undefined ? [] : [`id:${instance}`]} openOnClick openOnChange inputBehavior="autohighlight"
  positioning={{ sameWidth: true, strategy: 'fixed' }}
  onInputValueChange={({ inputValue, reason }) => { if (reason === 'input-change') edited = inputValue; }}
  onOpenChange={({ open }) => { if (!open) edited = undefined; }}
  onSelect={({ itemValue }) => {
    if (itemValue === 'more') { void discovery.load(true); return; }
    if (itemValue.startsWith('id:')) { edited = undefined; onchoose(itemValue.slice(3)); }
  }}>
  <Combobox.Control>
    <Combobox.Input aria-label="Instance ID" placeholder="Select or enter ID" />
    <Combobox.Trigger aria-label="Show instances">
      <svg class="size-4 shrink-0" viewBox="0 0 16 16" fill="none" stroke="currentColor"
        stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
        <path d="m4 6 4 4 4-4" />
      </svg>
    </Combobox.Trigger>
  </Combobox.Control>
  <Portal>
    <Combobox.Positioner class="z-40">
      <Combobox.Content class="max-h-64 overflow-auto">
        {#each items as item (item.value)}
          <Combobox.Item {item}><Combobox.ItemText class="break-all">{item.label}</Combobox.ItemText></Combobox.Item>
        {:else}
          <p class="px-3 py-2 text-sm" role="status">{discovery.busy ? 'Checking instances…'
            : discovery.error || (discovery.coverage === 'unavailable' ? 'Discovery unavailable. Enter an ID.'
            : 'No matching instances. Enter an ID.')}</p>
        {/each}
      </Combobox.Content>
    </Combobox.Positioner>
  </Portal>
</Combobox>
