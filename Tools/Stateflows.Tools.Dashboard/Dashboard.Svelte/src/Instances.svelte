<script lang="ts">
  import { instanceLabel } from './model';
  import CommandIcon from './CommandIcon.svelte';
  import type { InstanceDiscovery } from './instanceDiscovery.svelte';

  let { discovery, href }: { discovery: InstanceDiscovery; href: (instance: string) => string } = $props();
  let { rows, coverage, next, unknown, busy, error } = $derived(discovery);
</script>

<section aria-label="Existing instances" class="space-y-4">
  <div class="flex flex-wrap items-center justify-between gap-4">
    <h2 class="h4">Existing instances</h2>
    <button class="btn preset-tonal" disabled={busy} onclick={() => discovery.load()}><CommandIcon name="refresh" />Refresh list</button>
  </div>
  {#if error}<p role="alert">{error}</p>{/if}
  {#if coverage === 'stateless'}
    <p>This definition is stateless. It does not maintain persisted instances.</p>
  {:else if coverage === 'unavailable'}
    <p>Instance discovery is not available with this runtime or storage provider.</p>
  {:else}
    {#if unknown}<p role="status">Partial results: the runtime could not confirm the version of {unknown} instance(s).</p>{/if}
    {#if rows.length}
      <div class="table-wrap">
        <table class="table">
          <thead><tr><th>Instance</th><th>Status</th><th>Observed</th></tr></thead>
          <tbody>
            {#each rows as row (row.instance)}
              <tr><td><a class="anchor break-all" href={href(row.instance)}>{instanceLabel(row.instance)}</a></td>
                <td>{row.status}</td><td>{new Date(row.observedAt).toLocaleString()}</td></tr>
            {/each}
          </tbody>
        </table>
      </div>
    {:else if !busy && !error && coverage === 'available' && next == null && !unknown}
      <p>No existing instances for this version.</p>
    {:else if !busy && !error && next != null}
      <p>No matching instances on this page. Check the next page.</p>
    {/if}
    {#if next != null}<button class="btn preset-tonal" disabled={busy} onclick={() => discovery.load(true)}><CommandIcon name="more" />Load more</button>{/if}
    {#if busy}<p role="status">Checking instances…</p>{/if}
  {/if}
</section>
