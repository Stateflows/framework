<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { AppBar, SegmentedControl } from '@skeletonlabs/skeleton-svelte';
  import darkLogo from '../../Dashboard/src/assets/stateflows-logo-blue.svg';
  import lightLogo from '../../Dashboard/src/assets/stateflows-logo-white.svg';
  import packageLogo from '../../Dashboard/src/assets/stateflows-logo-1024.png';
  import BehaviorCatalog from './BehaviorCatalog.svelte';
  import DefinitionWorkspace from './DefinitionWorkspace.svelte';
  import BreadcrumbSeparator from './BreadcrumbSeparator.svelte';
  import Instances from './Instances.svelte';
  import InstancePicker from './InstancePicker.svelte';
  import InstanceWorkspace from './InstanceWorkspace.svelte';
  import BehaviorApiPanel from './BehaviorApiPanel.svelte';
  import CommandIcon from './CommandIcon.svelte';
  import { InstanceDiscovery } from './instanceDiscovery.svelte';
  import StructureIcon from './StructureIcon.svelte';
  import ThemeSwitcher from './ThemeSwitcher.svelte';
  import TraceWorkspace from './TraceWorkspace.svelte';
  import { ApiError, createApi, definitions, key, withSessionStorage, type Catalog } from './model';

  type Route = { view?: 'behaviors' | 'traces'; trace?: string; type?: string; name?: string; version?: number; tab?: 'instances'; instance?: string };
  const sessionTokenKey = 'stateflows.inspection.accessToken';

  function routeFromLocation(): Route {
    const query = new URLSearchParams(location.hash.slice(1));
    return {
      type: query.get('type') ?? undefined,
      view: query.get('view') === 'traces' ? 'traces' : query.get('view') === 'behaviors' ? 'behaviors' : undefined,
      trace: query.get('trace') ?? undefined,
      name: query.get('name') ?? undefined,
      version: query.has('version') ? Number(query.get('version')) : undefined,
      tab: query.get('tab') === 'instances' ? 'instances' : undefined,
      instance: query.get('instance') ?? undefined
    };
  }

  function href({ view, trace, type, name, version, tab, instance }: Route = {}) {
    const query = new URLSearchParams();
    if (view !== undefined) query.set('view', view);
    if (trace !== undefined) query.set('trace', trace);
    if (type !== undefined) query.set('type', type);
    if (name !== undefined) query.set('name', name);
    if (version !== undefined) query.set('version', String(version));
    if (tab !== undefined) query.set('tab', tab);
    if (instance !== undefined) query.set('instance', instance);
    return `#${query}`;
  }

  let route = $state<Route>(routeFromLocation());
  let token = $state('');
  let catalog = $state<Catalog>();
  let checkingSession = $state(true);
  let authenticating = $state(false);
  let error = $state('');
  let filter = $state('');
  const api = createApi(() => token);
  let all = $derived(catalog ? definitions(catalog) : []);
  let roots = $derived(all.filter(d => !d.embedded));
  let versions = $derived(roots.filter(d => d.type === route.type && d.name === route.name).sort((a, b) => b.version - a.version));
  let selected = $derived(versions.find(d => d.version === route.version));
  let behaviorRoute = $derived({ type: route.type, name: route.name });
  let versionRoute = $derived({ ...behaviorRoute, version: route.version });
  let inInstances = $derived(route.tab === 'instances' || route.instance !== undefined);
  let discovery = $state<InstanceDiscovery>();
  let instanceWorkspace = $state<ReturnType<typeof InstanceWorkspace>>();
  let apiPanel = $state<ReturnType<typeof BehaviorApiPanel>>();
  let debuggerControls = $state<HTMLDivElement>();
  const instanceHref = (instance: string) => href({ ...versionRoute, tab: 'instances', instance });

  $effect(() => {
    const definition = selected;
    if (!inInstances || !definition) { discovery = undefined; return; }
    const controller = new AbortController();
    const scoped = new InstanceDiscovery(definition, api, controller.signal);
    discovery = scoped;
    void untrack(() => scoped.load());
    return () => controller.abort();
  });

  async function connect(initial = false) {
    if (authenticating) return;
    authenticating = true;
    error = '';
    try {
      catalog = await api<Catalog>('definitions');
      if (token && !initial) withSessionStorage(storage => storage.setItem(sessionTokenKey, token));
    }
    catch (reason) {
      if (reason instanceof ApiError && [401, 403].includes(reason.status)) {
        if (token || !initial) error = reason.message;
        if (token) withSessionStorage(storage => storage.removeItem(sessionTokenKey));
        token = '';
      } else {
        error = reason instanceof Error ? reason.message : String(reason);
      }
    } finally {
      authenticating = false;
      checkingSession = false;
    }
  }

  $effect(() => {
    if (versions.length === 1 && route.version === undefined) {
      const next = { ...behaviorRoute, version: versions[0].version };
      history.replaceState(null, '', href(next));
      route = next;
    }
  });

  onMount(() => {
    token = withSessionStorage(storage => storage.getItem(sessionTokenKey)) ?? '';
    void connect(true);
    const sync = () => { route = routeFromLocation(); };
    window.addEventListener('hashchange', sync);
    return () => window.removeEventListener('hashchange', sync);
  });
</script>

{#snippet behaviorCrumb(name: string, type?: string, version?: number)}
  {#if type}<StructureIcon kind={type} behavior />{/if}
  <span>{name}</span>
  {#if version !== undefined}<span class="badge preset-tonal">v{version}</span>{/if}
{/snippet}

<AppBar class="h-[72px] shrink-0 py-1">
  <AppBar.Toolbar class="flex h-full">
    <div class="flex min-w-0 items-center gap-4 overflow-x-auto py-1 whitespace-nowrap [scrollbar-width:thin]">
      <nav aria-label="Breadcrumb">
        <ol class="flex items-center gap-2 text-lg">
          <li>
            <a class="anchor flex items-center gap-2 font-semibold" href={href()} aria-current={!route.name && !route.view ? 'page' : undefined}>
              <img class="size-8 shrink-0" src={packageLogo} alt="" />
              <span>Dashboard</span>
            </a>
          </li>
          {#if catalog && (route.view || route.name)}
            <li class="flex items-center gap-2">
              <BreadcrumbSeparator />
              <a class="anchor" href={href({ view: route.view === 'traces' ? 'traces' : 'behaviors' })}>
                {route.view === 'traces' ? 'Traces' : 'Behaviors'}
              </a>
            </li>
          {/if}
          {#if catalog && route.name}
            <li class="flex items-center gap-2">
              <BreadcrumbSeparator />
              {#if route.instance !== undefined}
                <a class="anchor flex items-center gap-2" href={href({ ...versionRoute, tab: 'instances' })}>
                  {@render behaviorCrumb(route.name, route.type, route.version)}
                </a>
              {:else}
                <span class="flex items-center gap-2" aria-current="page">
                  {@render behaviorCrumb(route.name, route.type, route.version)}
                </span>
              {/if}
            </li>
          {/if}
        </ol>
      </nav>
      {#if selected}
        {#key key(selected)}
          <SegmentedControl class="shrink-0" aria-label="Version workspace" value={inInstances ? 'instances' : 'definition'}
            onValueChange={({ value }) => {
              if (value) location.hash = href({ ...versionRoute, tab: value === 'instances' ? 'instances' : undefined });
            }}>
            <SegmentedControl.Control>
              <SegmentedControl.Indicator />
              {#each [['definition', 'Definition'], ['instances', 'Instances']] as [value, label]}
                <SegmentedControl.Item {value}>
                  <SegmentedControl.ItemText><CommandIcon name={value === 'definition' ? 'details' : 'list'} />{label}</SegmentedControl.ItemText>
                  <SegmentedControl.ItemHiddenInput />
                </SegmentedControl.Item>
              {/each}
            </SegmentedControl.Control>
          </SegmentedControl>
        {/key}
      {/if}
      {#if selected && inInstances && discovery && selected.action?.stateless !== true && discovery.coverage !== 'stateless'}
        {#key JSON.stringify([key(selected), route.instance])}
          <InstancePicker {discovery} instance={route.instance} onchoose={instance => { location.hash = instanceHref(instance); }} />
          {#if route.instance !== undefined}
            <button class="btn preset-tonal shrink-0"
              onclick={() => { if (selected && route.instance !== undefined) apiPanel?.openClient(selected, route.instance); }}><CommandIcon name="api" />API client</button>
            {#if catalog?.liveDebugging}<div class="flex shrink-0 gap-2" bind:this={debuggerControls}></div>{/if}
          {/if}
        {/key}
      {/if}
    </div>
    <div class="ml-auto flex shrink-0 items-center gap-2">
      {#if catalog}
        <BehaviorApiPanel bind:this={apiPanel} {api} credential={() => token}
          onresponse={(definition, instance) => {
            if (selected && key(selected) === key(definition) && route.instance === instance)
              instanceWorkspace?.refreshAfterRequest();
          }} />
      {/if}
      <ThemeSwitcher />
      <img class="hidden w-24 sm:w-36 [html[data-theme=stateflows]_&]:block" src={darkLogo} alt="Stateflows" />
      <picture class="[html[data-theme=stateflows]_&]:hidden">
        <source media="(prefers-color-scheme: dark)" srcset={darkLogo} />
        <img class="w-24 sm:w-36" src={lightLogo} alt="Stateflows" />
      </picture>
    </div>
  </AppBar.Toolbar>
</AppBar>

<main class="flex min-h-0 w-full flex-1 flex-col gap-4 overflow-y-auto p-3">
  {#if checkingSession}
    <p role="status">Connecting to Stateflows...</p>
  {:else if !catalog}
    <section class="card preset-filled-surface-100-900 w-full max-w-lg space-y-4 p-6">
      <h1 class="h3">Connect to Stateflows</h1>
      <form class="space-y-3" onsubmit={event => { event.preventDefault(); void connect(); }}>
        <label for="token" class="label-text">Dashboard access token</label>
        <input id="token" class="input" type="password" bind:value={token} autocomplete="off" disabled={authenticating} />
        <button class="btn preset-filled-primary-500" disabled={authenticating}><CommandIcon name="connect" />Connect</button>
      </form>
      {#if error}<p role="alert">{error}</p>{/if}
    </section>
  {:else}
    {#if route.view === 'traces'}
      <TraceWorkspace {api} catalog={all} enabled={catalog.traceCollection === true} traceId={route.trace}
        ontrace={trace => { location.hash = href({ view: 'traces', trace }); }} />
    {:else if !route.name && route.view !== 'behaviors'}
      <section class="space-y-4">
        <h1 class="h2">Stateflows Dashboard</h1>
        <div class="grid gap-4 md:grid-cols-2">
          <a class="card preset-outlined-surface-200-800 space-y-2 p-5" href={href({ view: 'behaviors' })}>
            <h2 class="h4">Behaviors</h2><p>Browse definitions, instances and live debugging.</p>
          </a>
          <a class="card preset-outlined-surface-200-800 space-y-2 p-5" href={href({ view: 'traces' })}>
            <h2 class="h4">Traces</h2><p>Inspect executions and communication across behaviors.</p>
          </a>
        </div>
      </section>
    {:else if !route.name}
      <BehaviorCatalog {roots} {api} {href} bind:filter />
    {:else if !versions.length || route.version !== undefined && !selected}
      <h1 class="h3">Definition not available</h1>
      <p>The requested root registration or version is not visible.</p>
    {:else if route.version === undefined}
      <section class="card preset-outlined-surface-200-800 space-y-3 p-4" aria-label="Available versions">
        <h1 class="h5">Available versions</h1>
        <ul class="flex flex-wrap gap-2">{#each versions as item (item.version)}
          <li><a class="btn preset-tonal" href={href({ ...behaviorRoute, version: item.version })}>Version {item.version}</a></li>
        {/each}</ul>
      </section>
    {:else if selected}
      {#if route.instance !== undefined}
        {#key JSON.stringify([key(selected), route.instance])}
          <InstanceWorkspace bind:this={instanceWorkspace} definition={selected} {api} catalog={all} instance={route.instance}
            liveEnabled={catalog.liveDebugging} {debuggerControls} />
        {/key}
      {:else}
        {#key key(selected)}
          <h1 class="sr-only">{selected.name} v{selected.version}</h1>
          {#if route.tab}
            {#if discovery}<Instances {discovery} href={instanceHref} />{/if}
          {:else}
            <DefinitionWorkspace definition={selected} catalog={all} />
          {/if}
        {/key}
      {/if}
    {/if}
  {/if}
</main>
