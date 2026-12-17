<script lang="ts">
  import { onMount } from 'svelte';
  import { createTreeViewCollection, SegmentedControl, TreeView } from '@skeletonlabs/skeleton-svelte';
  import { Visualizer, type DiagramSelection } from './visualizer';
  import ActionConfiguration from './ActionConfiguration.svelte';
  import CommandIcon from './CommandIcon.svelte';
  import StructureIcon from './StructureIcon.svelte';
  import TraceSequence from './TraceSequence.svelte';
  import { executionStatus, projectTraceSequence, traceBehaviorLabel as label, traceSequence, type SequenceSelection } from './traceSequence';
  import { instanceLabel, structure, type Api, type Definition, type TraceEntry, type TraceSnapshot, type TraceSummary } from './model';
  import { traceTree, type TraceNode } from './traceTree';

  let { api, catalog, enabled, traceId, ontrace }: {
    api: Api; catalog: Definition[]; enabled: boolean; traceId?: string; ontrace: (id?: string) => void;
  } = $props();
  let snapshot = $state<TraceSnapshot>();
  let error = $state('');
  let attemptId = $state<string>();
  let operationKey = $state<string>();
  let diagramSelection = $state<DiagramSelection>();
  let mobilePane = $state('tree');
  let filter = $state('');
  let changing = $state(false);
  let collapsed = $state<string[]>([]);
  let selectedNode = $state<string>();
  let sequenceSelection = $state<SequenceSelection>();
  let collapsedGroups = $state<string[]>([]);
  let activeTrace = $derived(snapshot?.entries.filter(entry => entry.traceId === traceId) ?? []);
  let sequence = $derived(traceSequence(activeTrace));
  let visibleSequence = $derived(projectTraceSequence(sequence, new Set(collapsedGroups)));
  let selectedMessage = $derived(sequenceSelection?.kind === 'message'
    ? sequence.messages.find(message => message.key === sequenceSelection?.key) : undefined);
  let selectedParticipant = $derived(sequenceSelection?.kind === 'participant'
    ? sequence.participants.find(participant => participant.key === sequenceSelection?.key) : undefined);
  let selectedGroup = $derived(sequenceSelection?.kind === 'group'
    ? sequence.groups.find(group => group.key === sequenceSelection?.key) : undefined);
  let hierarchy = $derived(traceTree(activeTrace));
  let nodes = $derived.by(() => {
    const result = new Map<string, TraceNode>();
    const pending = [...hierarchy];
    while (pending.length) {
      const node = pending.pop()!;
      result.set(node.key, node);
      pending.push(...node.children);
    }
    return result;
  });
  let expanded = $derived.by(() => {
    const closed = new Set(collapsed);
    return [...nodes.values()].filter(node => node.children.length && !closed.has(node.key)).map(node => node.key);
  });
  const collection = $derived(createTreeViewCollection({
    rootNode: { key: '', entry: { traceId: '', timestamp: '', kind: '' }, children: hierarchy, missingParent: false },
    nodeToValue: node => node.key,
    nodeToString: node => nodeLabel(node),
    nodeToChildren: node => node.children
  }));
  let starts = $derived(activeTrace.filter(entry => entry.kind === 'execution.start'));
  let selectedExecution = $derived(sequenceSelection?.kind === 'execution'
    ? sequence.executions.find(execution => execution.key === sequenceSelection?.key)?.start
    : attemptId ? starts.find(entry => entry.attemptId === attemptId) : undefined);
  let selectedExecutionBar = $derived(sequence.executions.find(execution => execution.start === selectedExecution));
  let operations = $derived(activeTrace.filter(entry => entry.kind === 'operation' && entry.attemptId === attemptId));
  let selectedOperation = $derived(operations.find(entry => operationId(entry) === operationKey));
  let operationEnd = $derived(selectedOperation?.spanId && activeTrace.find(entry =>
    entry.kind === 'operation.end' && entry.spanId === selectedOperation?.spanId &&
    entry.attemptId === selectedOperation?.attemptId));
  let definition = $derived(selectedExecution?.behavior && catalog.find(item =>
    item.type === selectedExecution.behavior?.behaviorClass.type && item.name === selectedExecution.behavior.behaviorClass.name &&
    item.version === selectedExecution.version));
  let element = $derived(definition && selectedOperation && structure(definition).find(item =>
    item.id === selectedOperation.elementId || item.targets?.some(target =>
      target.elementId === selectedOperation.elementId && target.operation === selectedOperation.name)));
  let selectedElement = $derived.by(() => {
    const selection = diagramSelection;
    return definition && selection && structure(definition).find(item =>
      item.diagramId === selection.elementId || item.id === selection.elementId);
  });
  let groups = $derived((snapshot?.traces ?? []).filter(trace =>
    `${trace.traceId} ${traceLabel(trace)} ${trace.behaviors.map(label).join(' ')}`.toLocaleLowerCase().includes(filter.trim().toLocaleLowerCase())));
  const operationId = (entry: TraceEntry) => entry.entryId ?? JSON.stringify([entry.attemptId, entry.timestamp, entry.name, entry.elementId]);
  function traceLabel(trace: TraceSummary) {
    const execution = trace.firstExecution;
    return execution
      ? `${execution.behavior.behaviorClass.name} · ${instanceLabel(execution.behavior.instance)} · ${execution.eventName ?? 'Unknown event'}`
      : 'First execution unavailable';
  }
  function nodeLabel(node: TraceNode) {
    return node.entry.kind === 'execution.start'
      ? `${label(node.entry.behavior)} · ${node.entry.name}` : node.entry.name ?? 'Unknown operation';
  }
  function selectNode(key?: string) {
    const node = key && nodes.get(key);
    if (!node) return;
    selectedNode = node.key;
    if (node.entry.kind === 'execution.start') chooseExecution(node.entry);
    else chooseOperation(node.entry);
  }
  function setExpansion(keys: string[]) {
    const open = new Set(keys);
    collapsed = [...nodes.values()].filter(node => node.children.length && !open.has(node.key)).map(node => node.key);
  }
  function chooseExecution(entry: TraceEntry, revealGroup = true) {
    attemptId = entry.attemptId ?? undefined;
    operationKey = undefined;
    diagramSelection = undefined;
    const execution = sequence.executions.find(item => item.start === entry);
    if (execution && revealGroup && !visibleSequence.executions.some(item => item.key === execution.key)) {
      const group = sequence.groups.find(item => item.members.includes(execution.participant));
      if (group) collapsedGroups = collapsedGroups.filter(key => key !== group.key);
    }
    sequenceSelection = execution ? { kind: 'execution', key: execution.key } : undefined;
    const node = [...nodes.values()].find(item => item.entry === entry);
    selectedNode = node?.key;
    if (node) {
      const parents = new Map([...nodes.values()].flatMap(parent => parent.children.map(child => [child.key, parent.key])));
      const ancestors = new Set<string>();
      let parent = parents.get(node.key);
      while (parent && !ancestors.has(parent)) {
        ancestors.add(parent);
        parent = parents.get(parent);
      }
      collapsed = collapsed.filter(key => !ancestors.has(key));
    }
    mobilePane = 'diagram';
  }
  function selectSequence(selection: SequenceSelection) {
    const executionKey = selection.kind === 'execution'
      ? selection.key
      : selection.kind === 'message'
        ? sequence.messages.find(message => message.key === selection.key)?.executionKey
        : undefined;
    const execution = executionKey ? sequence.executions.find(item => item.key === executionKey) : undefined;
    if (execution) chooseExecution(execution.start, false);
    else {
      attemptId = undefined;
      operationKey = undefined;
      selectedNode = undefined;
      diagramSelection = undefined;
    }
    sequenceSelection = selection;
  }
  function toggleGroup(key: string) {
    const collapsing = !collapsedGroups.includes(key);
    collapsedGroups = collapsing ? [...collapsedGroups, key] : collapsedGroups.filter(item => item !== key);
    if (!collapsing || !sequenceSelection) return;
    const projected = projectTraceSequence(sequence, new Set(collapsedGroups));
    const { kind, key: selectedKey } = sequenceSelection;
    const hidden = kind === 'execution' ? !projected.executions.some(item => item.key === selectedKey)
      : kind === 'message' ? !projected.messages.some(item => item.key === selectedKey)
      : kind === 'participant' ? !projected.participants.some(item => item.key === selectedKey) : false;
    if (hidden) selectSequence({ kind: 'group', key });
  }
  function chooseOperation(entry: TraceEntry) {
    attemptId = entry.attemptId ?? undefined;
    operationKey = operationId(entry);
    diagramSelection = undefined;
    sequenceSelection = undefined;
    mobilePane = 'diagram';
  }
  async function setCollection(next: boolean) {
    changing = true;
    try { await api(`traces/${next ? 'resume' : 'pause'}`, 'POST'); }
    catch (reason) { error = reason instanceof Error ? reason.message : String(reason); }
    finally { changing = false; }
  }
  async function clearTraces() {
    if (!confirm('Clear all traces on this host for all tenants? Collection will keep its current Pause/Resume state.')) return;
    changing = true;
    try {
      await api('traces/', 'DELETE');
      attemptId = undefined;
      operationKey = undefined;
      selectedNode = undefined;
      diagramSelection = undefined;
      sequenceSelection = undefined;
      collapsedGroups = [];
      if (traceId) ontrace();
      else await refresh(new AbortController().signal);
    } catch (reason) { error = reason instanceof Error ? reason.message : String(reason); }
    finally { changing = false; }
  }
  async function refresh(signal: AbortSignal, target?: string) {
    const query = target ? `?traceId=${encodeURIComponent(target)}` : '';
    const result = await api<TraceSnapshot>(`traces/${query}`, 'GET', undefined, signal);
    if (target === traceId) snapshot = result;
  }
  $effect(() => {
    void traceId;
    attemptId = undefined;
    operationKey = undefined;
    selectedNode = undefined;
    diagramSelection = undefined;
    sequenceSelection = undefined;
    collapsedGroups = [];
    collapsed = [];
  });
  $effect(() => {
    const target = traceId;
    if (!enabled) return;
    const controller = new AbortController();
    void refresh(controller.signal, target).catch(reason => {
      if (!controller.signal.aborted) error = reason instanceof Error ? reason.message : String(reason);
    });
    return () => controller.abort();
  });
  onMount(() => {
    if (!enabled) return;
    const controller = new AbortController();
    void (async () => {
      while (!controller.signal.aborted) {
        try {
          for await (const _ of api.traceUpdates(controller.signal)) {
            await refresh(controller.signal, traceId);
            error = '';
          }
          if (!controller.signal.aborted) throw new Error('Trace stream disconnected.');
        } catch (reason) {
          if (controller.signal.aborted) return;
          error = reason instanceof Error ? reason.message : String(reason);
          await new Promise(resolve => setTimeout(resolve, 2000));
        }
      }
    })();
    return () => controller.abort();
  });
</script>

{#snippet eventData(entry: TraceEntry)}
  {#if entry.data?.status === 'captured'}
    <h3 class="h6 mt-4">Event contents</h3>
    <pre class="mt-2 whitespace-pre-wrap break-all text-xs" aria-label="Event contents">{JSON.stringify(entry.data.event, null, 2)}</pre>
    <h3 class="h6 mt-4">Event headers</h3>
    <pre class="mt-2 whitespace-pre-wrap break-all text-xs" aria-label="Event headers">{JSON.stringify(entry.data.headers, null, 2)}</pre>
    {#if entry.data.omittedHeaders?.length}
      <p class="mt-2 text-sm">Transport request snapshot excluded: {entry.data.omittedHeaders.join(', ')}.</p>
    {/if}
  {:else if entry.data?.status === 'not-authorized'}
    <p class="mt-4">You are not authorized to read this execution's event contents and headers.</p>
  {:else if entry.data?.status === 'too-large'}
    <p class="mt-4">Event contents and headers exceeded the 64 KiB capture limit.</p>
  {:else if entry.data?.status === 'unavailable'}
    <p class="mt-4">Event capture failed. No event contents or headers were stored; see host logs.</p>
  {:else}
    <p class="mt-4">Event contents and headers were not captured.</p>
  {/if}
{/snippet}

{#snippet renderNode(node: TraceNode, indexPath: number[])}
  {@const title = nodeLabel(node)}
  {@const accessibleTitle = node.missingParent ? `${title} · Parent not available` : title}
  <TreeView.NodeProvider value={{ node, indexPath }}>
    {#if node.children.length}
      <TreeView.Branch aria-label={accessibleTitle}>
        <TreeView.BranchControl class="gap-[2px] py-[3px]" aria-label={accessibleTitle}>
          {@const open = expanded.includes(node.key)}
          <button type="button" class="btn-icon btn-icon-xs relative left-[-3px] shrink-0" tabindex="-1"
            aria-label={`${open ? 'Collapse' : 'Expand'} ${title}`} aria-expanded={open}
            onclick={event => {
              event.stopPropagation();
              setExpansion(open ? expanded.filter(key => key !== node.key) : [...expanded, node.key]);
            }}>
            <TreeView.BranchIndicator />
          </button>
          <TreeView.BranchText class="min-w-0">
            {#if node.entry.kind === 'execution.start' && node.entry.behavior}
              <StructureIcon kind={node.entry.behavior.behaviorClass.type} behavior />
            {:else}<CommandIcon name="details" />{/if}
            <span class="truncate">{title}</span>
            {#if node.missingParent}<span class="shrink-0 text-xs">Parent not available</span>{/if}
          </TreeView.BranchText>
        </TreeView.BranchControl>
        <TreeView.BranchContent>
          <TreeView.BranchIndentGuide class="pointer-events-none z-50" />
          {#each node.children as child, index (child.key)}
            {@render renderNode(child, [...indexPath, index])}
          {/each}
        </TreeView.BranchContent>
      </TreeView.Branch>
    {:else}
      <TreeView.Item class="py-[3px]" aria-label={accessibleTitle}>
        {#if node.entry.kind === 'execution.start' && node.entry.behavior}
          <StructureIcon kind={node.entry.behavior.behaviorClass.type} behavior />
        {:else}<CommandIcon name="details" />{/if}
        <span class="truncate">{title}</span>
        {#if node.missingParent}<span class="shrink-0 text-xs">Parent not available</span>{/if}
      </TreeView.Item>
    {/if}
  </TreeView.NodeProvider>
{/snippet}

{#if !enabled}
  <h1 class="h3">Traces</h1>
  <p>Trace collection is not enabled by this host.</p>
{:else}
  <div class="flex flex-wrap items-center gap-3">
    <h1 class="h3">{traceId ? 'Trace' : 'Traces'}</h1>
    <span class="badge preset-tonal">{snapshot?.enabled ? 'Collecting' : 'Paused'}</span>
    <button class="btn preset-tonal" disabled={!snapshot || changing} onclick={() => void setCollection(!snapshot?.enabled)}>
      <CommandIcon name={snapshot?.enabled ? 'pause' : 'play'} />
      {snapshot?.enabled ? 'Pause collection' : 'Resume collection'}
    </button>
    <button class="btn preset-tonal" disabled={!snapshot || changing} onclick={() => void clearTraces()}><CommandIcon name="clear" />Clear</button>
    {#if traceId}<button class="btn preset-tonal" onclick={() => ontrace()}><CommandIcon name="back" />All traces</button>{/if}
  </div>
  <p class="text-sm">Event contents and headers are captured through the host's obfuscator · collection is host-wide · executions crossing a pause may be incomplete.</p>
  {#if snapshot?.evicted}<p role="status">Trace entries were dropped or evicted; traces may be incomplete.</p>{/if}
  {#if snapshot?.failures}<p role="alert">Some trace entries could not be stored; traces may be incomplete. See host logs.</p>{/if}
  {#if error}<p role="alert">{error}</p>{/if}
  {#if !traceId}
    <label class="label max-w-lg"><span class="label-text">Filter traces</span><input class="input" bind:value={filter} placeholder="Behavior, instance, event or trace ID" /></label>
    {#if snapshot && groups.length === 0}<p>No matching traces have been collected.</p>{/if}
    <ul class="space-y-2" aria-label="Trace history">
      {#each groups as trace (trace.traceId)}
        <li><button class="card preset-outlined-surface-200-800 flex w-full flex-wrap items-center justify-between gap-2 p-4 text-left" onclick={() => ontrace(trace.traceId)}>
          <span class="flex items-center gap-2 font-semibold"><CommandIcon name="details" />{traceLabel(trace)}</span>
          <span>{trace.executions} executions · {new Date(trace.lastObserved).toLocaleString()}</span>
        </button></li>
      {/each}
    </ul>
  {:else}
    <p class="font-mono text-sm wrap-anywhere">{traceId}</p>
    <div class="lg:hidden">
      <SegmentedControl aria-label="Trace pane" value={mobilePane} onValueChange={({ value }) => { if (value) mobilePane = value; }}>
        <SegmentedControl.Control><SegmentedControl.Indicator />
          {#each [['tree', 'Executions'], ['diagram', 'Diagram'], ['details', 'Details']] as [value, title]}
            <SegmentedControl.Item {value}><SegmentedControl.ItemText><CommandIcon name={value === 'tree' ? 'list' : value === 'diagram' ? 'diagram' : 'details'} />{title}</SegmentedControl.ItemText><SegmentedControl.ItemHiddenInput /></SegmentedControl.Item>
          {/each}
        </SegmentedControl.Control>
      </SegmentedControl>
    </div>
    <div class="grid min-h-0 flex-1 grid-rows-[minmax(0,1fr)] gap-3 overflow-hidden lg:grid-cols-[minmax(14rem,1fr)_minmax(24rem,3fr)_minmax(14rem,1fr)]">
      <section class:hidden={mobilePane !== 'tree'} class="card preset-outlined-surface-200-800 min-h-0 overflow-auto p-3 lg:!block" aria-label="Executions and operations">
        <h2 class="h5 mb-3">Executions</h2>
        {#if starts.length === 0}<p>No visible execution was captured for this trace.</p>{/if}
        <TreeView {collection} expandOnClick={false} selectedValue={selectedNode ? [selectedNode] : []} expandedValue={expanded}
          onExpandedChange={({ expandedValue }) => setExpansion(expandedValue)}
          onFocusChange={({ focusedValue }) => { if (focusedValue) selectNode(focusedValue); }}
          onSelectionChange={({ selectedValue }) => selectNode(selectedValue[0])}>
          <TreeView.Tree aria-label="Trace hierarchy" class="w-full">
            {#each hierarchy as node, index (node.key)}
              {@render renderNode(node, [index])}
            {/each}
          </TreeView.Tree>
        </TreeView>
      </section>
      <section class:hidden={mobilePane !== 'diagram'} class="card preset-outlined-surface-200-800 flex min-h-0 min-w-0 flex-col overflow-hidden p-3 lg:!flex" aria-label="Trace diagram">
        {#if !selectedOperation}
          <h2 class="h5">Sequence</h2>
          <p class="shrink-0 text-sm">Observation order, not elapsed-time scale. Dashed bars are running/incomplete; dashed arrows lack an observed receipt. Groups use recorded ownership; collapsing hides internal messages, not external communication.</p>
          {#if sequence.messages.length || sequence.executions.length}
            <TraceSequence diagram={visibleSequence} selected={sequenceSelection} onselect={selectSequence} ontogglegroup={toggleGroup} />
          {:else}<p>No communication or executions were observed.</p>{/if}
        {:else if definition?.diagram}
          <h2 class="h5">{definition.name} v{definition.version}</h2>
          <div class="min-h-0 flex-1"><Visualizer document={definition.diagram} mode="execution"
            selectedId={diagramSelection?.elementId ?? element?.diagramId} onselect={selection => { diagramSelection = selection; }} /></div>
        {:else if definition?.action}
          <div class="min-h-0 overflow-auto"><ActionConfiguration {definition} /></div>
        {:else}
          <p>The exact definition or a diagram for this operation is unavailable.</p>
        {/if}
      </section>
      <section class:hidden={mobilePane !== 'details'} class="card preset-outlined-surface-200-800 min-h-0 overflow-auto p-4 lg:!block" aria-label="Trace details">
        {#if selectedElement}
          <h2 class="h5">{selectedElement.label}</h2><p>{selectedElement.kind}</p>
          {#each selectedElement.details ?? [] as detail}<p>{detail}</p>{/each}
          <button class="btn preset-tonal mt-3" onclick={() => { diagramSelection = undefined; }}><CommandIcon name="details" />Operation details</button>
        {:else if selectedOperation}
          <h2 class="h5">{selectedOperation.name}</h2>
          <p>{element?.label ?? 'No matching diagram element'}</p>
          <p>{new Date(selectedOperation.timestamp).toLocaleString()}</p>
          {#if operationEnd}
            <p>Outcome: {operationEnd.outcome ?? 'Not reported'}</p>
            {#if operationEnd.durationMilliseconds != null}<p>Duration: {operationEnd.durationMilliseconds.toFixed(2)} ms</p>{/if}
          {:else if selectedOperation.spanId}
            <p>Outcome not observed (running or incomplete).</p>
          {:else}
            <p>Boundary observed; operation outcome was not recorded.</p>
          {/if}
        {:else if selectedGroup}
          <h2 class="h5">Behavioral group</h2>
          <p>Owner: {selectedGroup.label}</p>
          <p>Behaviors: {selectedGroup.members.length}</p>
          <p>Internal messages: {selectedGroup.internalMessages}</p>
          <ul class="mt-3 space-y-2">
            {#each selectedGroup.members as member}
              <li>{sequence.participants.find(participant => participant.key === member)?.label}</li>
            {/each}
          </ul>
        {:else if selectedParticipant}
          <h2 class="h5">Participant</h2>
          <p>{selectedParticipant.label}</p>
          {#if selectedParticipant.behavior}
            <p>Behavior: {selectedParticipant.behavior.behaviorClass.name}</p>
            <p>Type: {selectedParticipant.behavior.behaviorClass.type}</p>
            <p>Instance: {instanceLabel(selectedParticipant.behavior.instance)}</p>
          {:else if selectedParticipant.actor}
            <p>External actor: {selectedParticipant.actor}</p>
          {:else}<p>Participant identity was not observed.</p>{/if}
          {#if selectedParticipant.ownershipConflict}<p>Conflicting or cyclic ownership was recorded; this participant is not grouped.</p>{/if}
          <p>Executions: {sequence.executions.filter(item => item.participant === selectedParticipant?.key).length}</p>
          <p>Sent messages: {sequence.messages.filter(item => item.from === selectedParticipant?.key).length}</p>
          <p>Received messages: {sequence.messages.filter(item => item.to === selectedParticipant?.key && item.received).length}</p>
        {:else if selectedMessage}
          <h2 class="h5">{selectedMessage.entry.name ?? 'Unknown event'}</h2>
          <p>Message · {selectedMessage.entry.kind}</p>
          <p>From: {sequence.participants.find(item => item.key === selectedMessage?.from)?.label}</p>
          <p>To: {sequence.participants.find(item => item.key === selectedMessage?.to)?.label}</p>
          <p>Receipt: {selectedMessage.received ? 'Observed' : 'Not observed'}</p>
          <p>Observed: {new Date(selectedMessage.entry.timestamp).toLocaleString()}</p>
          {#if selectedMessage.dispatch}<p>Sent: {new Date(selectedMessage.dispatch.timestamp).toLocaleString()}</p>{/if}
          <p>Delivery: {selectedMessage.entry.deliveryId ?? 'Unavailable'}</p>
          {#if selectedExecution}
            <button class="btn preset-tonal mt-3" onclick={() => { if (selectedExecution) chooseExecution(selectedExecution); }}><CommandIcon name="details" />Execution details</button>
          {/if}
          {@render eventData(selectedMessage.entry)}
        {:else if selectedExecution}
          <h2 class="h5">{selectedExecution.name}</h2>
          <p>{label(selectedExecution.behavior)} · v{selectedExecution.version}</p>
          {#if selectedExecution.ownerId}<p>Group owner: {label(selectedExecution.ownerId)}</p>{/if}
          {#if selectedExecution.parentId}<p>Parent: {label(selectedExecution.parentId)}</p>{/if}
          <p>Outcome: {selectedExecutionBar ? executionStatus(selectedExecutionBar) : 'Not observed (running or incomplete)'}</p>
          <p>Started: {new Date(selectedExecution.timestamp).toLocaleString()}</p>
          {#if selectedExecutionBar?.end}<p>{selectedExecutionBar.status === 'interrupted' ? 'Interrupted' : 'Ended'}: {new Date(selectedExecutionBar.end.timestamp).toLocaleString()}</p>{/if}
          {#if selectedExecutionBar?.durationMilliseconds != null}<p>Duration: {selectedExecutionBar.durationMilliseconds.toFixed(2)} ms</p>{/if}
          <p>Delivery: {selectedExecution.deliveryId ?? 'Unavailable'}</p>
          {@render eventData(selectedExecution)}
        {:else}
          <h2 class="h5">Details</h2><p>Select an execution or operation.</p>
        {/if}
      </section>
    </div>
  {/if}
{/if}
