import { createApp, h, ref, shallowRef, Teleport } from 'vue';
import { Sidebar, SidebarToggle } from '@scalar/api-client/v2/components/sidebar';
import { Operation } from '@scalar/api-client/v2/features/operation';
import { initializeWorkspaceEventHandlers } from '@scalar/api-client/v2/workspace-events';
import { createSidebarState, getChildEntry } from '@scalar/sidebar';
import { createWorkspaceStore } from '@scalar/workspace-store/client';
import { createWorkspaceEventBus } from '@scalar/workspace-store/events';
import { getParentEntry } from '@scalar/workspace-store/navigation';
import { getActiveEnvironment } from '@scalar/workspace-store/request-example';
import { isOpenApiDocument } from '@scalar/workspace-store/schemas/type-guards';
import css from '@scalar/api-client/style.css?inline';
import type { BehaviorOperation } from './behaviorOpenApi';

type Settings = {
  target: HTMLElement;
  document: Record<string, unknown>;
  first: BehaviorOperation;
  version: number;
  credential: () => string;
  signal: AbortSignal;
  onresponse: (status: number) => void;
  onselect: () => void;
  sidebarControl: HTMLElement;
};

export async function mountScalarEditor({ target, document, first, version, credential, signal, onresponse, onselect, sidebarControl }: Settings) {
  const origin = location.origin;
  const fetchSameOrigin: typeof fetch = (input, init) => {
    const url = new URL(input instanceof Request ? input.url : input, origin);
    if (url.origin !== origin) return Promise.reject(new Error('The dashboard API client only sends same-origin requests.'));
    return fetch(input, { ...init, mode: 'same-origin', redirect: 'error' });
  };
  const store = createWorkspaceStore({ fetch: fetchSameOrigin });
  const slug = 'behavior';
  const added = await store.addDocument({ name: slug, document }, { hideModels: true });
  const apiDocument = store.workspace.documents[slug];
  if (!added || !isOpenApiDocument(apiDocument)) throw new Error('Scalar could not load the scoped OpenAPI document.');
  signal.throwIfAborted();
  store.update('x-scalar-active-document', slug);

  const sidebar = createSidebarState(() => apiDocument['x-scalar-navigation']?.children ?? []);
  const narrow = matchMedia('(max-width: 767px)');
  const sidebarOpen = ref(!narrow.matches);
  const searchOpen = ref(false);
  const sidebarWidth = ref(248);
  const route = shallowRef({ ...first, example: 'default' });
  const firstItem = [...sidebar.index.value.values()].find(entry =>
    entry.type === 'operation' && entry.path === first.path && entry.method === first.method);

  function select(id: string) {
    searchOpen.value = false;
    const entry = sidebar.getEntryById(id);
    if (!entry) return;
    if (entry.type !== 'operation' && entry.type !== 'example' || id === sidebar.selectedItem.value) {
      sidebar.setExpanded(id, !sidebar.isExpanded(id));
      return;
    }
    const operation = getParentEntry('operation', entry);
    if (!operation) return;
    const example = getChildEntry('example', entry);
    const selection = example?.id ?? id;
    sidebar.setSelected(selection);
    sidebar.setExpanded(selection, true);
    route.value = { path: operation.path, method: operation.method, example: example?.name ?? 'default' };
    if (narrow.matches) sidebarOpen.value = false;
    onselect();
  }
  if (firstItem) select(firstItem.id);

  // Scalar's modal Sidebar keeps search state internal and has no slot for its toggle.
  function nativeSearchButton() {
    return Array.from(target.querySelectorAll<HTMLButtonElement>('nav[aria-label="API endpoints"] button.scalar-icon-button'))
      .find(button => button.querySelector('.sr-only')?.textContent?.trim() === 'Search');
  }

  function toggleSearch() {
    const button = nativeSearchButton();
    if (!button) throw new Error('Scalar endpoint search is unavailable.');
    button.click();
    searchOpen.value = !searchOpen.value;
  }

  function toggleEndpointGroup(event: MouseEvent) {
    const button = event.target instanceof Element ? event.target.closest('button[aria-expanded]') : null;
    const id = button?.closest('[data-sidebar-id]')?.getAttribute('data-sidebar-id');
    const entry = id ? sidebar.getEntryById(id) : undefined;
    if (!entry || entry.type === 'operation' || entry.type === 'example') return;

    // Scalar's modal Sidebar clears its search on every native selectItem, including group clicks.
    event.stopPropagation();
    sidebar.setExpanded(entry.id, !sidebar.isExpanded(entry.id));
  }

  const eventBus = createWorkspaceEventBus();
  const unsubscribe = initializeWorkspaceEventHandlers({ eventBus, store: shallowRef(store), hooks: {} });
  const app = createApp({
    render: () => h('div', { class: 'flex min-h-0 min-w-0 flex-1 flex-col' }, [
      h(Teleport, { to: sidebarControl }, [
        h(SidebarToggle, {
          class: 'btn-icon preset-tonal',
          modelValue: sidebarOpen.value,
          'onUpdate:modelValue': open => {
            sidebarOpen.value = open;
            if (!open) searchOpen.value = false;
          }
        }),
        sidebarOpen.value ? h('button', {
          type: 'button',
          class: 'btn-icon preset-tonal',
          'aria-label': 'Search endpoints',
          'aria-expanded': searchOpen.value,
          title: 'Search endpoints',
          onClick: toggleSearch
        }, h('svg', {
          class: 'size-4', viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor',
          'stroke-width': '2', 'stroke-linecap': 'round', 'aria-hidden': 'true'
        }, [h('circle', { cx: 11, cy: 11, r: 6 }), h('path', { d: 'm16 16 4 4' })])) : null
      ]),
      h('div', { class: 'relative flex min-h-0 min-w-0 flex-1' }, [
        sidebarOpen.value ? h('nav', {
          'aria-label': 'API endpoints',
          'data-endpoint-search-open': searchOpen.value ? '' : undefined,
          onClickCapture: toggleEndpointGroup,
          class: 'bg-sidebar-b-1 flex min-h-0 shrink-0 max-md:absolute max-md:inset-0 max-md:z-10'
        }, [
          h(Sidebar, {
            class: 'h-full max-w-full',
            sidebarState: sidebar, layout: 'modal', documents: [apiDocument],
            activeWorkspace: { id: slug }, workspaces: [], isDroppable: false,
            sidebarWidth: sidebarWidth.value,
            'onUpdate:sidebarWidth': width => { sidebarWidth.value = width; },
            onSelectItem: select,
            onVnodeMounted: () => {
              const row = nativeSearchButton()?.parentElement;
              row?.style.setProperty('display', 'none');
              row?.parentElement?.setAttribute('data-native-search-toolbar', '');
            }
          })
        ]) : null,
        h(Operation, {
          class: 'min-w-0 flex-1',
          key: JSON.stringify(route.value),
          isActive: true, documentSlug: slug, document: apiDocument, eventBus,
          layout: 'modal', path: route.value.path, method: route.value.method, exampleName: route.value.example,
          environment: getActiveEnvironment(store, apiDocument).environment,
          workspaceStore: store, options: { hideClientButton: true, customFetch: fetchSameOrigin },
          plugins: [{
            hooks: {
              requestBuilt: ({ request }) => {
                const url = new URL(request.url);
                if (url.origin !== origin || !url.pathname.startsWith('/stateflows-dashboard/'))
                  throw new Error('The API client only invokes behavior APIs registered by the dashboard.');
                const token = credential();
                if (token) request.headers.set('Authorization', `Bearer ${token}`);
                request.headers.set('x-stateflows-behavior-version', String(version));
              },
              responseReceived: ({ response }) => { if (!signal.aborted) onresponse(response.status); }
            }
          }]
        })
      ])
    ])
  });
  const style = window.document.createElement('style');
  style.textContent = css;
  window.document.head.append(style);
  try { app.mount(target); }
  catch (error) { style.remove(); unsubscribe(); throw error; }
  return {
    destroy: () => {
      eventBus.emit('operation:cancel:request');
      app.unmount();
      unsubscribe();
      style.remove();
    }
  };
}
