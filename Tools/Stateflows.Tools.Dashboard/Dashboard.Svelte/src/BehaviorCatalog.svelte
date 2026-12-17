<script lang="ts">
  import StructureIcon from './StructureIcon.svelte';
  import SearchInput from './SearchInput.svelte';
  import { familyLabel, key, scopeQuery, type Api, type Definition, type InstancePage } from './model';

  let { roots, api, href, filter = $bindable() }: {
    roots: Definition[]; api: Api; href: (definition: Definition) => string; filter: string;
  } = $props();

  type Count = { value: number; partial: boolean } | { label: string; reason?: string };
  let counts = $state<Record<string, Count>>({});
  let groups = $derived.by(() => {
    const entries = new Map<string, Definition[]>();
    const query = filter.trim().toLocaleLowerCase();
    for (const definition of roots) {
      if (query && !definition.name.toLocaleLowerCase().includes(query)) continue;
      const group = entries.get(definition.type) ?? [];
      group.push(definition);
      entries.set(definition.type, group);
    }
    return [...entries].sort(([a], [b]) => familyLabel(a).localeCompare(familyLabel(b))).map(([type, versions]) => ({
      type, versions: versions.sort((a, b) => a.name.localeCompare(b.name) || b.version - a.version)
    }));
  });

  async function countInstances(definition: Definition, signal: AbortSignal): Promise<Count> {
    const query = scopeQuery(definition);
    const instances = new Set<string>();
    let partial = false;
    let offset: number | null | undefined;
    do {
      if (offset != null) query.set('offset', String(offset));
      const page = await api<InstancePage>(`instances?${query}`, 'GET', undefined, signal);
      if (page.coverage === 'stateless') return { label: '0 (stateless)' };
      if (page.coverage === 'unavailable') return { label: 'Unavailable', reason: 'This runtime or storage provider cannot enumerate instances.' };
      partial ||= page.coverage === 'partial';
      for (const row of page.instances ?? []) instances.add(row.instance);
      offset = page.nextOffset;
    } while (offset != null);
    return { value: instances.size, partial };
  }

  $effect(() => {
    const pending = roots.values();
    const controller = new AbortController();
    const { signal } = controller;
    counts = {};
    async function load() {
      for (const definition of pending) {
        if (signal.aborted) return;
        let count: Count;
        try {
          count = await countInstances(definition, signal);
        } catch (error) {
          count = { label: 'Unavailable', reason: error instanceof Error ? error.message : String(error) };
        }
        if (!signal.aborted) counts[key(definition)] = count;
      }
    }
    for (let worker = 0; worker < 3; worker++) void load();
    return () => controller.abort();
  });
</script>

<div class="flex flex-wrap items-center justify-between gap-4">
  <div><p class="text-sm">Definitions</p><h1 class="h3">Registered behaviors</h1></div>
  <label class="label"><span>Filter behaviors</span><SearchInput bind:value={filter} /></label>
</div>
{#if groups.length}
  <div class="table-wrap">
    <table class="table" aria-label="Root behaviors">
      <thead><tr><th scope="col">Behavior</th><th scope="col">Instances</th></tr></thead>
      {#each groups as group (group.type)}
        <tbody>
          <tr><th scope="rowgroup" colspan="2">
            <span class="flex items-center gap-2"><StructureIcon kind={group.type} behavior />{familyLabel(group.type)}</span>
          </th></tr>
          {#each group.versions as version (key(version))}
            {@const count = counts[key(version)]}
            <tr>
              <th scope="row"><a class="anchor inline-flex items-center gap-2 wrap-anywhere" href={href(version)}>
                <span>{version.name}</span><span class="badge preset-tonal shrink-0">v{version.version}</span>
              </a></th>
              <td>
                {#if !count}Checking...
                {:else if 'label' in count}<span title={count.reason}>{count.label}</span>
                {:else if count.partial}{count.value} confirmed (partial)
                {:else}{count.value}{/if}
              </td>
            </tr>
          {/each}
        </tbody>
      {/each}
    </table>
  </div>
{:else}<p>No visible root behaviors match.</p>{/if}
