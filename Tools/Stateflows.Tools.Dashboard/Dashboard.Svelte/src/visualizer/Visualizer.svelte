<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { SvelteFlow, Background, Controls, MiniMap, Position, type Node, type Edge } from '@xyflow/svelte';
  import { crossingIndicators } from './edgePath.js';
  import '@xyflow/svelte/dist/style.css';
  import DiagramNode, { type NodeData } from './DiagramNode.svelte';
  import DiagramEdge, { type EdgeData } from './DiagramEdge.svelte';
  import type { DiagramDocument, DiagramLayout, DiagramMode, DiagramOverlay, DiagramPresentation, DiagramSelection, ElementObservation, EmbeddedBehavior, BreakpointTarget, DiagramOperation } from './model.js';
  import { operationRows, sameBreakpointTarget, triggerNames } from './stateMachine.js';
  import { LayoutClient } from './layoutClient.js';

  interface Props {
    focusedIds?: readonly string[];
    hiddenTriggers?: readonly string[];
    document: DiagramDocument;
    mode?: DiagramMode;
    overlay?: DiagramOverlay;
    presentation?: DiagramPresentation;
    selectedId?: string;
    onselect?: (selection: DiagramSelection | undefined) => void;
    onpresentationchange?: (presentation: DiagramPresentation) => void;
    onlayout?: (layout: DiagramLayout) => void;
    onerror?: (error: Error) => void;
    onopenbehavior?: (behavior: EmbeddedBehavior, elementId: string) => void;
    allowBreakpoints?: boolean;
    canBreakpoint?: (target: BreakpointTarget) => boolean;
    breakpoints?: readonly BreakpointTarget[];
    onbreakpointchange?: (target: BreakpointTarget, enabled: boolean) => void;
  }
  let { document, mode = 'definition', overlay, presentation = {}, selectedId,
    onselect, onpresentationchange, onlayout, onerror, onopenbehavior,
    allowBreakpoints = false, canBreakpoint, breakpoints = [], onbreakpointchange,
    focusedIds, hiddenTriggers }: Props = $props();
  const nodeTypes = { stateflows: DiagramNode };
  const edgeTypes = { stateflows: DiagramEdge };
  const collapseKeys = ['collapsedIds', 'collapsedOperationIds', 'collapsedSubstateIds'] as const;
  let layoutClient = $state<LayoutClient>();
  let layout = $state<DiagramLayout>();
  let error = $state('');
  let busy = $state(false);
  let localSelection = $state<string>();
  let focus = $derived(new Set(focusedIds));
  let excludedTriggers = $derived(new Set(hiddenTriggers));
  let hiddenEdges = $derived(new Set(document.edges.filter(edge => {
    const names = triggerNames(edge);
    return names.length > 0 && names.every(name => excludedTriggers.has(name));
  }).map(edge => edge.id)));
  let request = 0;
  let currentDocument = '';
  let renderedPresentation: DiagramPresentation = {};
  let selection = $derived(selectedId ?? localSelection);
  let selectedRegionHeading = $derived(layout?.nodes.find(node =>
    node.id === selection && node.selectable !== false && node.regionHeadingBottom !== undefined)?.id);
  let overlayMismatch = $derived(mode !== 'definition' && overlay !== undefined && overlay.documentId !== document.id);
  let observations = $derived.by(() => {
    const result = new Map<string, ElementObservation[]>();
    if (mode !== 'definition' && overlay && !overlayMismatch)
      for (const observation of overlay.elements)
        result.set(observation.elementId, [...(result.get(observation.elementId) ?? []), observation]);
    return result;
  });
  let nodes = $derived<Node<NodeData>[]>((layout?.nodes ?? []).map(node => ({
    id: node.id, type: 'stateflows', position: node.position, parentId: node.parentId,
    width: node.width, height: node.height, selected: node.selectable !== false && selection === node.id,
    selectable: node.selectable !== false, focusable: node.selectable !== false,
    zIndex: allowBreakpoints && node.entryBreakpoint && !node.container ? 3 : undefined,
    style: `width:${node.width}px;height:${node.height}px;`,
    data: { model: node, observations: observations.get(node.id) ?? [], collapsed: presentation.collapsedIds?.includes(node.id) ?? false,
      nodeBreakpoint: node.entryBreakpoint ? { elementId: node.id, operation: 'state.entry' }
        : canBreakpoint && document.family === 'activity' && node.selectable !== false ? { elementId: node.id, operation: 'node.execute' } : undefined,
      regionHeadingSelected: node.kind === 'Region' && !node.regionSeparator &&
        selectedRegionHeading !== undefined && node.parentId === selectedRegionHeading,
      focused: focus.has(node.id), focusedIds: focus, hiddenEdges,
      selectedOperation: selection, onselectoperation: selectOperation, allowBreakpoints, canBreakpoint, breakpoints, ontogglebreakpoint: toggleBreakpoint,
      ontoggle: id => toggleCompartment('collapsedIds', id),
      ontoggleoperations: id => toggleCompartment('collapsedOperationIds', id),
      ontogglesubstates: id => toggleCompartment('collapsedSubstateIds', id),
      onopenbehavior: (behavior, elementId) => {
        if (onopenbehavior) onopenbehavior(behavior, elementId);
        else reportError(`No navigation handler is configured for ${behavior.type} '${behavior.name}'.`);
      } }
  })));
  let crossings = $derived(crossingIndicators((layout?.edges ?? []).filter(edge => !hiddenEdges.has(edge.id))));
  let edges = $derived<Edge<EdgeData>[]>((layout?.edges ?? []).map(edge => {
    const selected = edge.selectable !== false && selection === edge.id;
    const focused = focus.has(edge.id);
    const edgeObservations = observations.get(edge.id) ?? [];
    return {
      id: edge.id, source: edge.visibleSource, target: edge.visibleTarget, type: 'stateflows',
      sourceHandle: `source-${Position.Right}`, targetHandle: `target-${Position.Left}`, selected, zIndex: 2,
      selectable: edge.selectable !== false, focusable: edge.selectable !== false,
      hidden: hiddenEdges.has(edge.id),
      data: { model: edge, crossings: crossings.get(edge.id) ?? [], focused, observations: edgeObservations,
        allowBreakpoints, canBreakpoint, breakpoints, ontogglebreakpoint: toggleBreakpoint }
    };
  }));

  onMount(() => {
    const instance = new LayoutClient(() => new Worker(new URL('./layout.worker.js', import.meta.url), { type: 'module' }));
    layoutClient = instance;
    return () => { ++request; instance.dispose(); };
  });

  function reportError(message: string) { error = message; onerror?.(new Error(message)); }
  $effect(() => {
    if (document.id !== currentDocument) {
      currentDocument = document.id;
      localSelection = undefined;
      layout = undefined;
      renderedPresentation = {};
    }
  });
  $effect(() => {
    if (!layoutClient) return;
    busy = true;
    const id = ++request;
    const requestedPresentation: DiagramPresentation = {
      direction: presentation.direction, routing: presentation.routing, stateOrdering: presentation.stateOrdering,
      collapsedIds: [...(presentation.collapsedIds ?? [])], collapsedOperationIds: [...(presentation.collapsedOperationIds ?? [])],
      collapsedSubstateIds: [...(presentation.collapsedSubstateIds ?? [])]
    };
    const requestedSelection = untrack(() => selection);
    layoutClient.request($state.snapshot(document), requestedPresentation).then(result => {
      if (id !== request) return;
      busy = false;
      const previousLayout = layout;
      const collapsed = collapseKeys.some(key =>
        requestedPresentation[key]?.some(id => !renderedPresentation[key]?.includes(id)));
      renderedPresentation = requestedPresentation;
      layout = result;
      error = '';
      if (collapsed && previousLayout && requestedSelection && selection === requestedSelection)
        selectVisibleParent(requestedSelection, previousLayout, result, requestedPresentation);
      onlayout?.(result);
    }, reason => {
      if (id !== request || reason instanceof DOMException && reason.name === 'AbortError') return;
      busy = false;
      reportError(reason instanceof Error ? reason.message : String(reason));
    });
  });
  $effect(() => {
    if (!selection) return;
    const edge = document.edges.find(edge => edge.id === selection);
    const operationOwner = document.nodes.find(node => operationRows(node).some(item => item.selectionId === selection));
    const targets = edge ? [edge.source, edge.target].filter((id): id is string => id !== undefined) : [operationOwner?.id ?? selection];
    const ancestors = new Set<string>();
    for (const target of targets) {
      let parent = document.nodes.find(node => node.id === target)?.parentId;
      while (parent) { ancestors.add(parent); parent = document.nodes.find(node => node.id === parent)?.parentId; }
    }
    // Reveal a newly selected element, but don't reopen it when the user collapses a compartment.
    untrack(() => {
      const stateIds = presentation.collapsedIds ?? [];
      const substateIds = presentation.collapsedSubstateIds ?? [];
      const collapsedIds = stateIds.filter(id => !ancestors.has(id));
      const collapsedSubstateIds = substateIds.filter(id => !ancestors.has(id));
      if (collapsedIds.length !== stateIds.length || collapsedSubstateIds.length !== substateIds.length)
        changePresentation({ ...presentation, collapsedIds, collapsedSubstateIds });
    });
  });
  function changePresentation(next: DiagramPresentation) {
    presentation = next;
    onpresentationchange?.(next);
  }
  function toggleCompartment(key: typeof collapseKeys[number], id: string) {
    const ids = presentation[key] ?? [];
    changePresentation({ ...presentation, [key]: ids.includes(id) ? ids.filter(item => item !== id) : [...ids, id] });
  }
  function selectVisibleParent(
    id: string, previous: DiagramLayout, next: DiagramLayout, nextPresentation: DiagramPresentation
  ) {
    const node = document.nodes.find(node => node.id === id);
    const visible = new Set(next.nodes.filter(node => node.selectable !== false).map(node => node.id));
    if (visible.has(id) || next.edges.some(edge => edge.id === id)) return;

    const owner = document.nodes.find(node => operationRows(node).some(row => row.selectionId === id));
    if (owner && visible.has(owner.id) && !nextPresentation.collapsedIds?.includes(owner.id) &&
      !nextPresentation.collapsedOperationIds?.includes(owner.id)) return;

    let parentId = node?.parentId ?? owner?.id ?? previous.edges.find(edge => edge.id === id)?.source;
    while (parentId && !visible.has(parentId))
      parentId = document.nodes.find(node => node.id === parentId)?.parentId;
    if (parentId) select(parentId, 'node');
  }
  function select(elementId: string, kind: 'node' | 'edge') {
    const element = kind === 'node' ? document.nodes.find(node => node.id === elementId) : document.edges.find(edge => edge.id === elementId);
    if (element?.selectable === false) return;
    localSelection = elementId;
    onselect?.({ documentId: document.id, elementId, kind });
  }
  function clearSelection() {
    if (selection === undefined) return;
    localSelection = undefined;
    onselect?.(undefined);
  }
  function clearSelectionOnEscape(event: KeyboardEvent) {
    const target = event.target;
    if (event.key === 'Escape' && target instanceof Element &&
      target.matches('.svelte-flow__node, .svelte-flow__edge') && target.getAttribute('data-id') === selection)
      clearSelection();
  }
  function selectOperation(operation: DiagramOperation) {
    localSelection = operation.selectionId;
    const owner = document.nodes.find(node => operationRows(node).some(item => item.id === operation.id));
    onselect?.({ documentId: document.id, elementId: operation.selectionId, kind: 'operation',
      operation: operation.target.operation, actionIndex: operation.target.actionIndex, ownerId: owner?.id });
  }
  function toggleBreakpoint(target: BreakpointTarget) {
    if (!allowBreakpoints || canBreakpoint?.(target) === false) return;
    if (!onbreakpointchange) { reportError('No breakpoint handler is configured.'); return; }
    onbreakpointchange(target, !breakpoints.some(item => sameBreakpointTarget(item, target)));
  }
</script>

<div class="visualizer" role="region" aria-label={`${document.name} diagram`} aria-busy={busy} data-mode={mode}>
  {#if error}<div class="error" role="alert">{error}</div>{/if}
  {#if overlayMismatch}<div class="error" role="alert">Overlay belongs to another definition/version; it has not been applied.</div>{/if}
  <div class="canvas" data-layout-ready={!!layout && !busy}>
    {#if layout}
      {#key document.id}
      <SvelteFlow {nodes} {edges} {nodeTypes} {edgeTypes} fitView minZoom={0.001} maxZoom={2.5}
        fitViewOptions={{ minZoom: 0.001 }}
        nodesDraggable={false} nodesConnectable={false} elementsSelectable
        onpaneclick={clearSelection}
        onkeydown={clearSelectionOnEscape}
        onnodeclick={({ node }) => select(node.id, 'node')}
        onedgeclick={({ edge }) => select(edge.id, 'edge')}>
        <Background patternColor="var(--sfv-grid, #24334c)" />
        <Controls showLock={false} />
        <MiniMap pannable zoomable />
      </SvelteFlow>
      {/key}
    {:else if busy}
      <span role="status">Laying out…</span>
    {/if}
  </div>
  <div class="legend">
    <span>Unmarked: no displayed observation</span>
    {#if mode !== 'definition'}
      <span class="active">Active / running</span><span class="success">Activated / executed / taken</span>
      <span class="waiting">Waiting / guard rejected</span><span class="failed">Failed</span>
      <span>{overlay ? `${overlay.instance} · ${overlay.observedAt}` : 'No observation supplied'}</span>
    {/if}
  </div>
</div>

<style>
  .visualizer { height: 100%; display: flex; flex-direction: column;
    --xy-background-color: transparent;
    background-color: transparent; color: var(--sfv-text, #e2e8f0); font: 12px var(--sfv-font, system-ui, sans-serif); }
  .canvas { flex: 1; min-height: 0; }
  .error { padding: 12px; background: #651a2d; color: #fff; }
  .legend { padding: 8px 16px; display: flex; flex-wrap: wrap; gap: 14px; color: var(--sfv-muted, #94a3b8); border-top: 1px solid var(--sfv-border, #334155); font-size: 10px; }
  .active { color: var(--sfv-active, #38bdf8); } .success { color: var(--sfv-success, #34d399); }
  .waiting { color: var(--sfv-waiting, #fbbf24); } .failed { color: var(--sfv-failed, #fb7185); }
  :global(.svelte-flow__controls button) { background: var(--sfv-node-bg, #152137); fill: var(--sfv-text, #e2e8f0); }
  :global(.svelte-flow__minimap) { background: var(--sfv-node-bg, #152137); }
</style>
