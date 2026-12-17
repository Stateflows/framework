<script lang="ts">
  import { FloatingPanel, Portal, Tabs } from '@skeletonlabs/skeleton-svelte';
  import { instanceLabel, type Api, type Definition } from './model';
  import ScalarClient from './ScalarClient.svelte';
  import CommandIcon from './CommandIcon.svelte';
  import StructureIcon from './StructureIcon.svelte';

  const storageKey = 'stateflows.inspection.apiClientWindow';
  type Geometry = { width: number; height: number; x: number; y: number };
  let lastGeometry: Geometry | undefined;

  type Client = { id: string; definition: Definition; instance: string };
  let { api, credential, onresponse }: {
    api: Api; credential: () => string; onresponse: (definition: Definition, instance: string) => void;
  } = $props();
  let clients = $state<Client[]>([]);
  let activeId = $state('');
  let active = $derived(clients.find(client => client.id === activeId));
  let open = $state(false);
  let sidebarControls = $state<Record<string, HTMLDivElement>>({});
  let size = $state({ width: 0, height: 0 });
  let position = $state({ x: 0, y: 0 });
  let viewportWidth = $state(0);
  let viewportHeight = $state(0);
  const maxSize = $derived({
    width: Math.max(0, viewportWidth - 16),
    height: Math.max(0, viewportHeight - 24)
  });
  const minSize = $derived({
    width: Math.min(500, maxSize.width),
    height: Math.min(300, maxSize.height)
  });

  function readGeometry() {
    try {
      const stored = localStorage.getItem(storageKey);
      if (stored) {
        const value: Partial<Geometry> | null = JSON.parse(stored);
        if (value && typeof value.width === 'number' && typeof value.height === 'number' &&
            typeof value.x === 'number' && typeof value.y === 'number' &&
            [value.width, value.height, value.x, value.y].every(Number.isFinite)) {
          return { width: value.width, height: value.height, x: value.x, y: value.y };
        }
      }
    } catch (error) {
      console.warn('Dashboard API client window geometry could not be read.', error);
    }
    return lastGeometry;
  }

  function rememberGeometry(nextSize = size, nextPosition = position) {
    lastGeometry = { ...nextSize, ...nextPosition };
    try {
      localStorage.setItem(storageKey, JSON.stringify(lastGeometry));
    } catch (error) {
      console.warn('Dashboard API client window geometry could not be saved.', error);
    }
  }

  function show() {
    const saved = readGeometry();
    const width = Math.min(maxSize.width, Math.max(minSize.width, saved?.width ?? 1100));
    const height = Math.min(maxSize.height, Math.max(minSize.height, saved?.height ?? 800));
    size = { width, height };
    position = {
      x: Math.max(0, Math.min(viewportWidth - width, saved?.x ?? Math.round((viewportWidth - width) / 2))),
      y: Math.max(0, Math.min(viewportHeight - height, saved?.y ?? Math.round((viewportHeight - height) / 2)))
    };
    open = true;
  }

  export function openClient(definition: Definition, instance: string) {
    const client = { id: crypto.randomUUID(), definition, instance };
    clients = [...clients, client];
    activeId = client.id;
    show();
  }

  function closeClient(id: string) {
    const index = clients.findIndex(client => client.id === id);
    clients = clients.filter(client => client.id !== id);
    if (activeId === id) activeId = clients[Math.min(index, clients.length - 1)]?.id ?? '';
    delete sidebarControls[id];
    if (!clients.length) open = false;
  }
</script>

<svelte:window bind:innerWidth={viewportWidth} bind:innerHeight={viewportHeight} />

<FloatingPanel {open} {size} {position} {minSize} {maxSize} strategy="fixed" resizable
  onSizeChange={({ size: next }) => { size = next; }}
  onPositionChange={({ position: next }) => { position = next; }}
  onSizeChangeEnd={({ size: next }) => rememberGeometry(next)}
  onPositionChangeEnd={({ position: next }) => rememberGeometry(size, next)}
  onOpenChange={({ open: next }) => { if (next) show(); else open = false; }}>
  {#if clients.length}
    <FloatingPanel.Trigger class="btn preset-tonal shrink-0"><CommandIcon name="api" />API clients ({clients.length})</FloatingPanel.Trigger>
  {/if}
  <Portal>
    <FloatingPanel.Positioner class="z-40">
      <FloatingPanel.Content class="flex flex-col overflow-hidden shadow-xl" style="max-width: calc(100vw - 16px); max-height: calc(100dvh - 24px);">
        <FloatingPanel.Header class="flex shrink-0 items-center gap-2">
          <FloatingPanel.Control class="shrink-0">
            {#each clients as client (client.id)}
              <div bind:this={sidebarControls[client.id]} class={client.id === activeId ? 'flex gap-2' : 'hidden'}></div>
            {/each}
          </FloatingPanel.Control>
          <FloatingPanel.DragTrigger class="min-w-0 flex-1">
            <FloatingPanel.Title class="truncate">API client{#if active} · {active.definition.name} v{active.definition.version} · {instanceLabel(active.instance)}{/if}</FloatingPanel.Title>
          </FloatingPanel.DragTrigger>
          <FloatingPanel.Control>
            <FloatingPanel.CloseTrigger class="btn-icon preset-tonal" aria-label="Close API client">
              <svg class="size-4" viewBox="0 0 24 24" fill="none" stroke="currentColor"
                stroke-width="2" stroke-linecap="round" aria-hidden="true">
                <path d="m6 6 12 12M18 6 6 18" />
              </svg>
            </FloatingPanel.CloseTrigger>
          </FloatingPanel.Control>
        </FloatingPanel.Header>
        <FloatingPanel.Body class="flex min-h-0 flex-1 flex-col overflow-auto p-0">
          <Tabs value={activeId} onValueChange={({ value }) => { activeId = value; }}
            class="flex min-h-0 flex-1 flex-col">
            <div class="flex shrink-0 items-center gap-2 border-b border-surface-300-700 px-2">
              <Tabs.List class="min-w-0 flex-1 overflow-x-auto" aria-label="API clients">
                {#each clients as client (client.id)}
                  <Tabs.Trigger value={client.id}>
                    <StructureIcon kind={client.definition.type} behavior />
                    {client.definition.name} v{client.definition.version} · {instanceLabel(client.instance)}
                  </Tabs.Trigger>
                {/each}
                <Tabs.Indicator />
              </Tabs.List>
              <button class="btn preset-tonal shrink-0" disabled={!active}
                onclick={() => { if (active) openClient(active.definition, active.instance); }}><CommandIcon name="add" />New client</button>
              <button class="btn preset-tonal shrink-0" disabled={!active}
                onclick={() => closeClient(activeId)}><CommandIcon name="close" />Close tab</button>
            </div>
            {#each clients as client (client.id)}
              <Tabs.Content value={client.id} class={client.id === activeId ? 'flex min-h-0 flex-1 flex-col' : 'hidden'}>
                {#if sidebarControls[client.id]}
                  <ScalarClient definition={client.definition} instance={client.instance} {api} {credential}
                    onresponse={() => onresponse(client.definition, client.instance)} sidebarControl={sidebarControls[client.id]} />
                {/if}
              </Tabs.Content>
            {/each}
          </Tabs>
        </FloatingPanel.Body>
        <FloatingPanel.ResizeTrigger axis="se" class="z-20 flex size-5 items-end justify-end p-1 text-surface-500"
          title="Resize API client">
          <svg class="size-3" viewBox="0 0 12 12" fill="none" stroke="currentColor" aria-hidden="true">
            <path d="m2 10 8-8m-4 8 4-4" />
          </svg>
        </FloatingPanel.ResizeTrigger>
      </FloatingPanel.Content>
    </FloatingPanel.Positioner>
  </Portal>
</FloatingPanel>
