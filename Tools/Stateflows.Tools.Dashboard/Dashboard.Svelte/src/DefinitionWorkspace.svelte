<script lang="ts">
  import { tick, untrack } from 'svelte';
  import { createTreeViewCollection, SegmentedControl, TreeView } from '@skeletonlabs/skeleton-svelte';
  import { Visualizer, type DiagramSelection, type EmbeddedBehavior, type DiagramOverlay, type BreakpointTarget } from './visualizer/index.js';
  import ActionConfiguration from './ActionConfiguration.svelte';
  import BreadcrumbSeparator from './BreadcrumbSeparator.svelte';
  import SearchInput from './SearchInput.svelte';
  import StructureIcon from './StructureIcon.svelte';
  import CommandIcon from './CommandIcon.svelte';
  import ObservationBadge from './visualizer/ObservationBadge.svelte';
  import { observationLabel } from './visualizer/observationLabel.js';
  import { key, localName, resolveEmbedding, structure, type Definition, type Element, type LiveOperation, type Status, type Target } from './model';

  let { definition, catalog, status, instance, pausedOperation, allowBreakpoints = false, breakpoints = [], onbreakpointchange }: {
    definition: Definition; catalog: Definition[]; status?: Status; instance?: string;
    pausedOperation?: LiveOperation; allowBreakpoints?: boolean; breakpoints?: readonly BreakpointTarget[];
    onbreakpointchange?: (target: Pick<Target, 'operation' | 'elementId'>, enabled: boolean) => void;
  } = $props();
  const treeId = $props.id();

  type Branch = { key: string; label: string; name: string; kind: string; definition: Definition; element?: Element; children: Branch[]; unavailable?: boolean };
  const behaviorColors: Record<string, { tint: string; leafTint: string }> = {
    StateMachine: { tint: 'bg-primary-50-950', leafTint: 'not-data-selected:bg-primary-50-950' },
    Activity: { tint: 'bg-secondary-50-950', leafTint: 'not-data-selected:bg-secondary-50-950' },
    Action: { tint: 'bg-tertiary-50-950', leafTint: 'not-data-selected:bg-tertiary-50-950' },
    Entity: { tint: 'bg-success-50-950', leafTint: 'not-data-selected:bg-success-50-950' },
    AIAgent: { tint: 'bg-warning-50-950', leafTint: 'not-data-selected:bg-warning-50-950' }
  };
  const neutralBehavior = { tint: 'bg-surface-50-950', leafTint: 'not-data-selected:bg-surface-50-950' };
  const rootKey = $derived(key(definition));
  let tree = $derived(buildDefinition(definition, rootKey, new Set()));
  let expanded = $state([untrack(() => rootKey)]);
  let search = $state('');
  let searchExpansion = $state<string[]>();
  const query = $derived(search.trim().toLocaleLowerCase());
  const visibleTree = $derived(query ? filterTree(tree, query) : tree);
  const visibleExpansion = $derived(query ? searchExpansion ?? branchKeys(visibleTree) : expanded);
  const collection = $derived(createTreeViewCollection({
    rootNode: { key: '', label: '', name: '', kind: '', definition, children: visibleTree ? [visibleTree] : [] },
    nodeToValue: node => node.key,
    nodeToString: node => node.label,
    nodeToChildren: node => node.children
  }));
  let picked = $state<string>();
  let mobilePane = $state('diagram');
  let treePane = $state<HTMLElement>();
  let activeSearchRow = $state<{ key: string; id: string; treeId: string }>();
  let structurePath = $state<HTMLOListElement>();
  let hiddenPathItems = $state(0);
  let diagramError = $state('');

  function buildDefinition(d: Definition, path: string, seen: Set<string>, label = localName(d.name)): Branch {
    const branch: Branch = { key: path, label, name: d.name, kind: d.type, definition: d, children: [] };
    if (seen.has(key(d))) return { ...branch, unavailable: true };
    const next = new Set(seen).add(key(d));
    const elements = structure(d);
    const byId = new Map(elements.map(element => [element.id, element]));
    const byParent = new Map<string | undefined, Element[]>();
    for (const element of elements) {
      const parent = element.parent && byId.has(element.parent) ? element.parent : undefined;
      const siblings = byParent.get(parent) ?? [];
      siblings.push(element);
      byParent.set(parent, siblings);
    }
    function children(parent: string | undefined): Branch[] {
      return (byParent.get(parent) ?? []).map(element => {
        const elementPath = JSON.stringify([path, element.id]);
        const nodes = children(element.id);
        if (element.embedding) {
          const embed = element.embedding;
          const registration = resolveEmbedding(catalog, embed);
          const childPath = JSON.stringify([elementPath, embed.type, embed.name, embed.version]);
          const label = element.embeddingLabel ?? localName(embed.name);
          nodes.push(registration ? buildDefinition(registration, childPath, next, label)
            : { key: childPath, label, name: embed.name, kind: embed.type, definition: d, children: [], unavailable: true });
        }
        return { key: elementPath, label: element.treeLabel ?? element.label, name: element.label,
          kind: element.kind, element, definition: d, children: nodes };
      });
    }
    branch.children = children(undefined);
    for (const child of catalog.filter(item => item.parentType === d.type && item.parentName === d.name)) {
      branch.children.push(buildDefinition(child, JSON.stringify([path, key(child)]), next, `Entity ${localName(child.name)}`));
    }
    return branch;
  }

  function filterTree(branch: Branch, text: string): Branch | undefined {
    const children = branch.children.flatMap(child => filterTree(child, text) ?? []);
    if (children.length || [branch.label, branch.name].some(value => value.toLocaleLowerCase().includes(text)))
      return { ...branch, children };
  }

  function branchKeys(branch?: Branch): string[] {
    return branch?.children.length ? [branch.key, ...branch.children.flatMap(child => branchKeys(child))] : [];
  }

  function setExpansion(keys: string[]) {
    if (query) searchExpansion = keys;
    else expanded = keys;
  }

  function toggleBranch(key: string) {
    setExpansion(visibleExpansion.includes(key)
      ? visibleExpansion.filter(item => item !== key)
      : [...visibleExpansion, key]);
  }

  function navigateTreeFromSearch(event: KeyboardEvent) {
    if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey ||
      (event.key !== 'ArrowDown' && event.key !== 'ArrowUp' && event.key !== 'Enter')) return;
    const treeElement = treePane?.querySelector('[role="tree"]');
    if (!treeElement) return;
    const rows = treeElement.querySelectorAll<HTMLElement>(
      '[data-scope="tree-view"]:is([data-part="item"], [data-part="branch-control"]):not([data-disabled])');
    const visibleRows = Array.from(rows).filter(row => row.getClientRects().length > 0);
    const activeIndex = activeSearchRow ? visibleRows.findIndex(row => row.dataset.value === activeSearchRow?.key) : -1;
    if (event.key === 'Enter') {
      if (activeIndex < 0 || !activeSearchRow) return;
      event.preventDefault();
      selectStructureRow(activeSearchRow.key);
      return;
    }

    const forward = event.key === 'ArrowDown';
    const nextIndex = activeIndex < 0 ? (forward ? 0 : visibleRows.length - 1) :
      Math.max(0, Math.min(visibleRows.length - 1, activeIndex + (forward ? 1 : -1)));
    const row = visibleRows[nextIndex];
    if (!row?.dataset.value) return;
    event.preventDefault();
    activeSearchRow = { key: row.dataset.value, id: row.id, treeId: treeElement.id };
    row.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }

  function find(branch: Branch, predicate: (node: Branch) => boolean): Branch[] | undefined {
    if (predicate(branch)) return [branch];
    for (const child of branch.children) {
      const path = find(child, predicate);
      if (path) return [branch, ...path];
    }
  }

  let ancestors = $derived((picked && find(tree, branch => branch.key === picked)) || [tree]);
  let selected = $derived(ancestors[ancestors.length - 1]);
  let current = $derived(selected.definition);
  let diagram = $derived(current.diagram);
  $effect(() => {
    const list = structurePath;
    if (!list || ancestors.length <= 2) {
      hiddenPathItems = 0;
      return;
    }

    const labels = Array.from(list.querySelectorAll<HTMLElement>('[data-crumb-label]'));
    const range = document.createRange();
    function fitPath() {
      if (!list?.clientWidth) return;
      const gap = parseFloat(getComputedStyle(list).columnGap);
      const widths = labels.map(label => {
        // Measure the full label even when flexbox has truncated it.
        range.selectNodeContents(label);
        return label.closest('li')!.getBoundingClientRect().width - label.getBoundingClientRect().width +
          range.getBoundingClientRect().width;
      });
      let total = widths.reduce((sum, width) => sum + width, gap * (widths.length - 1));
      let hidden = 0;
      while (total > list.clientWidth && hidden < widths.length - 2)
        total -= widths[++hidden] + gap;
      hiddenPathItems = hidden;
    }
    const observer = new ResizeObserver(fitPath);
    observer.observe(list);
    document.fonts.addEventListener('loadingdone', fitPath);
    fitPath();
    return () => {
      observer.disconnect();
      document.fonts.removeEventListener('loadingdone', fitPath);
    };
  });
  const rootOverlay = $derived.by((): DiagramOverlay | undefined => {
    const diagram = definition.diagram;
    const active = status?.states ?? status?.activeNodes;
    if (!diagram || !active || status?.version !== diagram.version || instance === undefined) return;
    const counts = new Map<string, number>();
    for (const node of diagram.nodes) counts.set(node.label, (counts.get(node.label) ?? 0) + 1);
    return {
      documentId: diagram.id, instance, observedAt: status.observedAt,
      elements: diagram.nodes.filter(node => counts.get(node.label) === 1 && active.includes(node.label))
        .map(node => ({ elementId: node.id, status: 'active' }))
    };
  });
  const overlay = $derived(key(current) === rootKey ? rootOverlay : undefined);
  const rootElements = $derived(structure(definition));
  const pausedRow = $derived.by(() => {
    if (!pausedOperation?.elementId) return undefined;
    const { name, elementId } = pausedOperation;
    return rootElements.find(element => name !== 'state.do' && element.id === elementId) ??
      rootElements.find(element => element.targets?.some(target => target.elementId === elementId && target.operation === name));
  });
  const focusedIds = $derived(pausedRow && key(current) === rootKey ? [pausedRow.diagramId ?? pausedRow.id] : undefined);
  const pauseHighlight = 'inset-ring-2 inset-ring-[var(--sfv-focus,#fbbf24)]';
  const badges = $derived.by(() => {
    const labels = new Map<string, string>();
    for (const observation of rootOverlay?.elements ?? []) {
      const previous = labels.get(observation.elementId);
      const label = observationLabel(observation);
      labels.set(observation.elementId, previous ? `${previous} | ${label}` : label);
    }
    return labels;
  });

  function choose(path: Branch[], reveal = false) {
    const selection = path[path.length - 1];
    picked = selection.key;
    diagramError = '';
    const parents = path.slice(0, -1).map(node => node.key);
    expanded = [...new Set([...expanded, ...parents])];
    if (query && reveal) {
      if (visibleTree && find(visibleTree, branch => branch.key === selection.key)) {
        searchExpansion = [...new Set([...visibleExpansion, ...parents])];
      } else {
        search = '';
        searchExpansion = undefined;
      }
    }
    if (reveal) void tick().then(() => treePane?.querySelector('[role="treeitem"][aria-selected="true"] > [data-part="branch-control"], [data-part="item"][aria-selected="true"]')
      ?.scrollIntoView({ block: 'nearest' }));
  }

  function selectStructureRow(key: string | undefined) {
    if (!key) return;
    const path = find(tree, branch => branch.key === key);
    if (path) choose(path);
  }

  function diagramSelect(selection?: DiagramSelection) {
    const activeRoot = [...ancestors].reverse().find(branch => !branch.element) ?? tree;
    const path = selection
      ? find(activeRoot, branch => branch.definition === current && branch.element?.diagramId === selection.elementId)
      : [activeRoot];
    if (path?.length) {
      const absolute = find(tree, branch => branch.key === path[path.length - 1].key);
      if (absolute) choose(absolute, true);
    }
  }

  function openBehavior(behavior: EmbeddedBehavior, elementId: string) {
    const activeRoot = [...ancestors].reverse().find(branch => !branch.element) ?? tree;
    const path = find(activeRoot, branch => branch.definition === current &&
      branch.element?.embedding?.type === behavior.type && branch.element.embedding.name === behavior.name &&
      (branch.element.id === elementId || branch.element.diagramId === elementId || branch.element.parent === elementId));
    const child = path?.[path.length - 1].children.find(node => !node.element);
    if (child) {
      const absolute = find(tree, branch => branch.key === child.key);
      if (absolute) choose(absolute, true);
    }
  }

  function selectMember(id: string) {
    const path = find(tree, branch => branch.definition === current && branch.element?.id === id);
    if (path) choose(path, true);
  }

  const breakpointSites = $derived(new Set(rootElements.flatMap(element => element.targets ?? [])
    .map(target => JSON.stringify([target.elementId, target.operation]))));

  function canBreakpoint(target: BreakpointTarget) {
    return target.actionIndex == null && breakpointSites.has(JSON.stringify([target.elementId, target.operation]));
  }
</script>

{#snippet branchIcon(branch: Branch)}
  <StructureIcon kind={branch.kind} behavior={!branch.element} embeddedType={branch.element?.embedding?.type} />
{/snippet}

{#snippet branchRow(branch: Branch, indexPath: number[])}
  {@const embedded = !branch.element && branch.key !== rootKey}
  {@const colors = behaviorColors[branch.kind] ?? neutralBehavior}
  {@const searchActive = activeSearchRow?.key === branch.key}
  {@const paused = pausedRow !== undefined && branch.element?.id === pausedRow.id && key(branch.definition) === rootKey}
  {@const badge = branch.element && key(branch.definition) === rootKey ? badges.get(branch.element.id) : undefined}
  {@const badgeId = badge ? `${treeId}-status-${indexPath.join('-')}` : undefined}
  <TreeView.NodeProvider value={{ node: branch, indexPath }}>
    {#if branch.children.length}
      <TreeView.Branch class={embedded ? ['card', colors.tint] : undefined} aria-label={branch.label}>
        <TreeView.BranchControl class={['gap-[2px] py-[3px]', searchActive && 'not-data-selected:preset-tonal', paused && pauseHighlight]}
          data-debug-paused={paused ? '' : undefined}
          data-search-active={searchActive ? '' : undefined} aria-label={branch.label} aria-describedby={badgeId} title={branch.name}>
          {@const open = visibleExpansion.includes(branch.key)}
          <button type="button" class="btn-icon btn-icon-xs relative left-[-3px] shrink-0" tabindex="-1"
            aria-label={`${open ? 'Collapse' : 'Expand'} ${branch.label}`} aria-expanded={open}
            onclick={event => { event.stopPropagation(); toggleBranch(branch.key); }}>
            <TreeView.BranchIndicator />
          </button>
          <TreeView.BranchText class="min-w-0">
            {@render branchIcon(branch)}
            <span class="truncate">{branch.label}</span>
            {#if badge}<ObservationBadge id={badgeId} label={badge} class="shrink-0" />{/if}
          </TreeView.BranchText>
        </TreeView.BranchControl>
        <TreeView.BranchContent>
          <TreeView.BranchIndentGuide class="pointer-events-none z-50" />
          {#each branch.children as child, index (child.key)}
            {@render branchRow(child, [...indexPath, index])}
          {/each}
        </TreeView.BranchContent>
      </TreeView.Branch>
    {:else}
      <TreeView.Item class={['py-[3px]', embedded && colors.leafTint, searchActive && 'not-data-selected:preset-tonal', paused && pauseHighlight]}
        data-debug-paused={paused ? '' : undefined}
        data-search-active={searchActive ? '' : undefined} aria-label={branch.label} aria-describedby={badgeId} title={branch.name}>
        {@render branchIcon(branch)}
        <span class="truncate">{branch.label}</span>
        {#if badge}<ObservationBadge id={badgeId} label={badge} class="shrink-0" />{/if}
      </TreeView.Item>
    {/if}
  </TreeView.NodeProvider>
{/snippet}

{#snippet crumbContent(branch: Branch)}
  {@render branchIcon(branch)}
  <span class="truncate" data-crumb-label>{branch.label}</span>
{/snippet}

{#if definition.action}
  <ActionConfiguration {definition} />
{:else}
  <div class="mb-4 shrink-0 min-[851px]:hidden">
    <SegmentedControl aria-label="Workspace panes" value={mobilePane}
      onValueChange={({ value }) => { if (value) mobilePane = value; }}>
      <SegmentedControl.Control>
        <SegmentedControl.Indicator />
        {#each ['structure', 'diagram', 'details'] as pane (pane)}
          <SegmentedControl.Item value={pane}>
            <SegmentedControl.ItemText><CommandIcon name={pane === 'diagram' ? 'diagram' : pane === 'structure' ? 'list' : 'details'} />{pane}</SegmentedControl.ItemText>
            <SegmentedControl.ItemHiddenInput />
          </SegmentedControl.Item>
        {/each}
      </SegmentedControl.Control>
    </SegmentedControl>
  </div>
  <div class="grid min-h-64 flex-1 grid-rows-[minmax(0,1fr)] gap-3 min-[851px]:grid-cols-[minmax(11rem,20%)_minmax(0,1fr)_minmax(12rem,22%)]">
    <section class={['card preset-outlined-surface-200-800 min-w-0 grid-rows-[auto_minmax(0,1fr)] min-[851px]:grid',
      mobilePane === 'structure' ? 'grid' : 'hidden']} aria-label="Structure" bind:this={treePane}>
      <header class="sticky top-0 z-10 grid rounded-t-[inherit] bg-surface-50-950 p-1">
        <h2 class="m-[3px_3px_5px_3px] text-sm font-semibold">Structure</h2>
        <SearchInput aria-label="Search structure" placeholder="Search structure"
          aria-controls={activeSearchRow?.treeId} aria-activedescendant={activeSearchRow?.id}
          onfind={() => { mobilePane = 'structure'; }}
          bind:value={search} oninput={() => { searchExpansion = undefined; activeSearchRow = undefined; }}
          onblur={() => { activeSearchRow = undefined; }} onkeydown={navigateTreeFromSearch} />
      </header>
      <div class="isolate overflow-auto px-1 pb-1">
        {#if visibleTree}
          <TreeView {collection} expandOnClick={false} selectedValue={[selected.key]} expandedValue={visibleExpansion}
            onExpandedChange={({ expandedValue }) => setExpansion(expandedValue)}
            onFocusChange={({ focusedValue }) => { if (focusedValue) selectStructureRow(focusedValue); }}
            onSelectionChange={({ selectedValue }) => selectStructureRow(selectedValue[0])}>
            <TreeView.Tree aria-label="Behavior structure" class="w-full">{@render branchRow(visibleTree, [0])}</TreeView.Tree>
          </TreeView>
        {:else}<p role="status">No matching structure elements.</p>{/if}
      </div>
    </section>
    <section class={['card preset-outlined-surface-200-800 min-w-0 flex-col overflow-auto p-1 min-[851px]:flex',
      mobilePane === 'diagram' ? 'flex' : 'hidden']} aria-label="Diagram">
      <nav class="shrink-0" aria-label="Structure path">
        <ol bind:this={structurePath} class="relative m-[3px_3px_5px_3px] flex items-center gap-2 overflow-hidden text-sm whitespace-nowrap">
          {#each ancestors as branch, index (branch.key)}
            <li class={['flex min-w-0 items-center gap-2',
              index > 0 && index < ancestors.length - 1 && index <= hiddenPathItems && 'invisible absolute w-max']}
              aria-current={branch === selected ? 'location' : undefined}>
              {#if index > 0}<BreadcrumbSeparator />{/if}
              {#if branch === selected}
                <span class="flex min-w-0 items-center gap-1 font-semibold" title={branch.name}>{@render crumbContent(branch)}</span>
              {:else}
                <button type="button" class="anchor flex min-w-0 items-center gap-1 text-start" title={branch.name}
                  onclick={() => choose(ancestors.slice(0, index + 1), true)}>{@render crumbContent(branch)}</button>
              {/if}
              {#if !branch.element && !branch.unavailable}<small class="badge preset-tonal shrink-0">v{branch.definition.version}</small>{/if}
            </li>
          {/each}
        </ol>
      </nav>
      {#if selected.unavailable}
        <p>The embedded registration could not be resolved to one visible version.</p>
      {:else if diagram}
        {#if diagramError}<p class="text-error-600-400" role="alert">{diagramError}</p>{/if}
        <div class="min-h-0 flex-1">
          {#key diagram.id}
            <Visualizer document={diagram} mode={overlay ? 'live' : 'definition'} {overlay}
              allowBreakpoints={allowBreakpoints && key(current) === rootKey} {breakpoints}
              {canBreakpoint} {onbreakpointchange} {focusedIds}
              selectedId={selected.element?.diagramId} onselect={diagramSelect} onopenbehavior={openBehavior}
              onerror={error => { diagramError = error.message; }} />
          {/key}
        </div>
      {:else if current.action}
        <ActionConfiguration definition={current} />
      {:else}
        <div class="grid grid-cols-1 gap-3 lg:grid-cols-2">
          {#each ['field', 'computed field', 'mutation', 'query', 'projection'] as kind}
            {@const members = current.members?.filter(member => member.kind === kind) ?? []}
            {#if members.length}
              <div class="card preset-filled-surface-100-900 space-y-2 p-3">
                <h3 class="h6 capitalize">{kind}</h3>
                {#each members as member (member.id)}
                  <button type="button" class={['btn w-full flex-wrap justify-between whitespace-normal wrap-anywhere',
                    selected.element?.id === member.id ? 'preset-filled' : 'preset-tonal',
                    focusedIds?.includes(member.id) && pauseHighlight]} aria-pressed={selected.element?.id === member.id}
                    onclick={() => selectMember(member.id)}><StructureIcon kind={member.kind} />{member.name}<small>{member.type}</small></button>
                {/each}
              </div>
            {/if}
          {/each}
          {#if !current.members?.length}<p>No members reported.</p>{/if}
        </div>
      {/if}
    </section>
    <section class="card preset-outlined-surface-200-800 min-w-0 overflow-auto p-1 min-[851px]:block"
      class:hidden={mobilePane !== 'details'} aria-label="Selected element">
      <h2 class="m-[3px_3px_5px_3px] text-sm font-semibold">Selected element</h2>
      <div class="space-y-2">
        <h3 class="text-sm font-semibold wrap-anywhere">{selected.label}</h3>
        {#if selected.name !== selected.label}<p class="text-sm wrap-anywhere">{selected.name}</p>{/if}
        <p class="text-sm opacity-75">{selected.kind} · v{current.version}</p>
        {#each selected.element?.details ?? [] as detail}<p class="text-sm break-words">{detail}</p>{/each}
        {#if selected.element && !selected.element.diagramId}<p class="text-sm">This element is not drawn separately.</p>{/if}
        {#if allowBreakpoints && key(current) === rootKey}
          {#each selected.element?.targets ?? [] as target (target.operation)}
            {@const armed = breakpoints.some(item => item.elementId === target.elementId && item.operation === target.operation)}
            <button type="button" class="btn btn-sm preset-tonal" aria-pressed={armed}
              onclick={() => onbreakpointchange?.(target, !armed)}><CommandIcon name="breakpoint" />{armed ? 'Remove breakpoint' : target.label}</button>
          {/each}
        {/if}
        {#if ancestors.length > 1}
          <button class="btn btn-sm preset-tonal" onclick={() => choose(ancestors.slice(0, -1), true)}><CommandIcon name="parent" />Select parent</button>
        {/if}
      </div>
    </section>
  </div>
{/if}
