<script lang="ts">
  import { onMount } from 'svelte';
  import { behaviorOpenApi } from './behaviorOpenApi';
  import { ApiError, type Api, type Definition } from './model';

  let { definition, instance, api, credential, onresponse, sidebarControl }: {
    definition: Definition; instance: string; api: Api; credential: () => string; onresponse: () => void; sidebarControl: HTMLElement;
  } = $props();
  let target: HTMLDivElement;
  let loading = $state(true);
  let error = $state('');
  let notice = $state('');
  let authorization = $state('');
  let editor: Awaited<ReturnType<typeof import('./scalarEditor').mountScalarEditor>> | undefined;
  const darkMode = document.documentElement.dataset.theme === 'stateflows' ||
    matchMedia('(prefers-color-scheme: dark)').matches;

  onMount(() => {
    const controller = new AbortController();
    async function start() {
      try {
        const source = await api<unknown>('behavior-openapi.json', 'GET', undefined, controller.signal);
        const origin = location.origin;
        const scoped = behaviorOpenApi(source, definition, instance, origin);
        if (scoped.ambiguous) notice = 'Some shared operations were omitted because their scope cannot be resolved from OpenAPI.';
        if (!scoped.endpoints.length) {
          error = 'No instance APIs are published for this registration and version.';
          return;
        }
        const { mountScalarEditor } = await import('./scalarEditor');
        controller.signal.throwIfAborted();
        const first = scoped.endpoints.find(operation => operation.method === 'get') ?? scoped.endpoints[0];
        const mounted = await mountScalarEditor({
          target, document: scoped.document, first, credential,
          version: definition.version, signal: controller.signal,
          sidebarControl,
          onselect: () => { authorization = ''; },
          onresponse: status => {
            authorization = status === 401 ? 'The dashboard access token was rejected. Reload and reconnect with the current token.'
              : status === 403 ? 'The host denied this operation for your dashboard session.' : '';
            if (status >= 200 && status < 300) onresponse();
          }
        });
        if (controller.signal.aborted) { mounted.destroy(); return; }
        editor = mounted;
      } catch (reason) {
        if (!controller.signal.aborted) {
          error = reason instanceof ApiError && reason.status === 404
            ? 'The host has not published an OpenAPI document for the dashboard.'
            : reason instanceof Error ? reason.message : String(reason);
        }
      } finally {
        if (!controller.signal.aborted) loading = false;
      }
    }
    void start();
    return () => { controller.abort(); editor?.destroy(); };
  });
</script>

{#if loading}<p class="p-4" role="status">Loading API client…</p>{/if}
{#if error}<p class="p-4" role="status">{error}</p>{/if}
{#if notice}<p class="p-4" role="status">{notice}</p>{/if}
{#if authorization}<p role="alert" class="border-b border-surface-500/30 p-3 text-sm">{authorization}</p>{/if}
<div bind:this={target} class="scalar-app flex min-h-0 min-w-0 flex-1" class:dark-mode={darkMode} class:light-mode={!darkMode}></div>

<style>
  /* The dashboard owns the close control and fixes the server to the current origin. */
  .scalar-app :global(.app-exit-button),
  .scalar-app :global([data-addressbar-part="url"] button.scalar-button) {
    display: none;
  }

  .scalar-app :global([data-addressbar-part="url"]) {
    align-items: center;
    flex: 1 1 0;
    min-width: 0;
    overflow: hidden;
    padding-inline-start: 0.5rem;
  }

  .scalar-app :global([data-addressbar-part="url"] > div:not(.contents)),
  .scalar-app :global([data-addressbar-part="url"] span.whitespace-nowrap) {
    min-width: 0;
  }

  .scalar-app :global([data-addressbar-part="url"] span.whitespace-nowrap) {
    overflow: hidden;
    text-overflow: ellipsis;
    font-size: 0.8125rem;
  }

  .scalar-app :global(nav[aria-label="API endpoints"] aside > .h-2) {
    flex: none;
    height: 6px;
  }

  .scalar-app :global(nav[aria-label="API endpoints"]:not([data-endpoint-search-open]) [data-native-search-toolbar]) {
    display: none;
  }

  .scalar-app :global(nav[aria-label="API endpoints"] aside > .scalar-sidebar-items) {
    padding-block-start: 0;
  }
</style>
