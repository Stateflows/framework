<script lang="ts">
  import { onMount } from 'svelte';
  import { Portal } from '@skeletonlabs/skeleton-svelte';
  import DefinitionWorkspace from './DefinitionWorkspace.svelte';
  import CommandIcon from './CommandIcon.svelte';
  import type { BreakpointTarget } from './visualizer/index.js';
  import { ApiError, instanceLabel, key, scopeQuery, withSessionStorage, type Api, type Definition, type Live, type LiveTarget, type Status, type ValueSnapshot } from './model';

  let { definition, catalog, instance, api, liveEnabled, debuggerControls }: {
    definition: Definition; catalog: Definition[]; instance: string; api: Api; liveEnabled: boolean; debuggerControls?: HTMLElement;
  } = $props();

  let status = $state<Status>();
  let snapshotMessage = $state('');
  let error = $state('');
  let busy = $state(false);
  let session = $state<string>();
  let live = $state<Live>();
  let stream: AbortController | undefined;
  let streamMessage = $state('');
  let heartbeatMessage = $state('');
  let renewing: AbortSignal | undefined;
  let releasedPause = $state<string>();
  let refreshPending = false;
  let closed = false;
  let leavingDocument = false;
  const sessionKey = $derived(`stateflows.inspection.live:${JSON.stringify([new URL('./', location.href).pathname, key(definition), instance])}`);
  let clock = $state(Date.now());
  const fallback = $derived({
    operation: definition.action ? 'action.invoke' : 'event', elementId: null,
    label: definition.action ? 'Before invocation' : 'Before event processing'
  });
  const breakpoints = $derived<BreakpointTarget[]>((live?.breakpoints ?? []).flatMap(target => target.elementId === null
    ? [] : [{ elementId: target.elementId, operation: target.operation }]));
  const fallbackArmed = $derived(live?.breakpoints.some(target =>
    target.operation === fallback.operation && target.elementId === null) ?? false);
  const remaining = $derived(live?.pause ? Math.max(0, Math.ceil((Date.parse(live.pause.expiresAt) - clock) / 1000)) : 0);
  const canResume = $derived(!busy && remaining > 0 && live?.pause?.id !== releasedPause);
  const versionMatches = $derived(status?.version === definition.version);

  async function refresh() {
    if (live?.pause || ['preparing', 'stepping', 'resuming'].includes(live?.status ?? '') || session && !live) return;
    const query = scopeQuery(definition);
    query.set('instance', instance);
    try {
      status = await api<Status>(`status?${query}`);
      snapshotMessage = '';
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 404) snapshotMessage = 'No current state is visible. This instance may not be initialized or accessible.';
      else if (reason instanceof ApiError && reason.status === 409) snapshotMessage = 'The instance is paused; a current state request was not sent.';
      else if (reason instanceof ApiError && reason.status === 503) snapshotMessage = 'The runtime did not provide a current state.';
      else throw reason;
      status = undefined;
    }
  }

  export function refreshAfterRequest() {
    if (!closed && !busy) void act(refresh);
  }

  async function act(fn: () => Promise<void>) {
    error = '';
    busy = true;
    try { await fn(); }
    catch (reason) { error = String(reason instanceof Error ? reason.message : reason); }
    finally {
      busy = false;
      if (refreshPending && !closed) {
        refreshPending = false;
        void act(refresh);
      }
    }
  }

  function refreshWhenIdle() {
    if (busy) refreshPending = true;
    else void act(refresh);
  }

  function clearSession() {
    forgetSession(session);
    stream?.abort();
    stream = undefined;
    session = undefined;
    live = undefined;
    releasedPause = undefined;
    streamMessage = '';
    heartbeatMessage = '';
  }

  function forgetSession(id: string | undefined) {
    if (id) withSessionStorage(storage => {
      if (storage.getItem(sessionKey) === id) storage.removeItem(sessionKey);
    });
  }

  function connectSession(id: string) {
    session = id;
    stream = new AbortController();
    void watchSession(id, stream.signal);
  }

  function endSession(message: string) {
    clearSession();
    refreshWhenIdle();
    streamMessage = message;
  }

  async function renewSession() {
    const id = session;
    const signal = stream?.signal;
    if (!id || !signal || signal.aborted || leavingDocument || renewing === signal) return;
    renewing = signal;
    try {
      await api(`live/${encodeURIComponent(id)}/heartbeat`, 'POST', undefined,
        AbortSignal.any([signal, AbortSignal.timeout(10000)]));
      if (!signal.aborted) heartbeatMessage = '';
    } catch (reason) {
      if (signal.aborted) return;
      if (reason instanceof ApiError && [401, 403, 404].includes(reason.status)) {
        endSession('Debugger lease expired or access was revoked.');
      } else {
        heartbeatMessage = `Could not renew debugger lease; will retry. ${reason instanceof Error ? reason.message : reason}`;
      }
    } finally {
      if (renewing === signal) renewing = undefined;
    }
  }

  async function watchSession(id: string, signal: AbortSignal) {
    while (!signal.aborted) {
      try {
        for await (const next of api.liveUpdates(id, signal)) {
          if (signal.aborted) return;
          if (!next) {
            endSession('Debugger lease ended or access was revoked.');
            return;
          }
          const shouldRefresh = next.status === 'armed' &&
            (!live || next.reason && (live.status !== 'armed' || live.reason !== next.reason));
          live = next;
          clock = Date.now();
          streamMessage = '';
          if (shouldRefresh) refreshWhenIdle();
        }
        if (signal.aborted) return;
        throw new Error('The server closed the event stream.');
      } catch (reason) {
        if (signal.aborted) return;
        if (reason instanceof ApiError && [401, 403, 404].includes(reason.status)) {
          endSession('Debugger lease expired or access was revoked.');
          return;
        }
        if (live) live = { ...live, pause: null };
        streamMessage = `Debugger stream disconnected; reconnecting. ${reason instanceof Error ? reason.message : reason}`;
        await new Promise(resolve => setTimeout(resolve, 1000));
      }
    }
  }

  async function arm(target: LiveTarget) {
    const { id } = await api<{ id: string }>('live/', 'POST', {
      scope: { type: definition.type, name: definition.name, version: definition.version, instance },
      operation: target.operation, elementId: target.elementId
    });
    if (closed) { await api(`live/${id}`, 'DELETE'); return; }
    withSessionStorage(storage => storage.setItem(sessionKey, id));
    connectSession(id);
  }

  function changeBreakpoint(target: LiveTarget, enabled: boolean) {
    if (!liveEnabled || busy) return;
    void act(async () => {
      if (session) await api(`live/${session}/breakpoints`, 'PUT', {
        operation: target.operation, elementId: target.elementId, enabled
      });
      else if (enabled) await arm(target);
    });
  }

  async function command(name: 'step' | 'continue') {
    const pause = live?.pause;
    if (!session || !pause) return;
    await api(`live/${session}/${name}/${pause.id}`, 'POST');
    releasedPause = pause.id;
  }

  async function detach() {
    const id = session;
    if (!id) return;
    await api(`live/${id}`, 'DELETE');
    clearSession();
    refreshPending = false;
    await refresh();
  }

  onMount(() => {
    const saved = liveEnabled ? withSessionStorage(storage => storage.getItem(sessionKey)) : undefined;
    if (saved) {
      connectSession(saved);
      void renewSession();
    } else void act(refresh);
    const pagehide = () => { leavingDocument = true; };
    const pageshow = () => {
      if (!leavingDocument) return;
      leavingDocument = false;
      void renewSession();
    };
    const onVisible = () => { if (!document.hidden) void renewSession(); };
    window.addEventListener('pagehide', pagehide);
    window.addEventListener('pageshow', pageshow);
    window.addEventListener('online', renewSession);
    document.addEventListener('visibilitychange', onVisible);
    const heartbeat = setInterval(renewSession, 30000);
    const timer = setInterval(() => { if (live?.pause) clock = Date.now(); }, 250);
    return () => {
      closed = true;
      clearInterval(timer);
      clearInterval(heartbeat);
      window.removeEventListener('pagehide', pagehide);
      window.removeEventListener('pageshow', pageshow);
      window.removeEventListener('online', renewSession);
      document.removeEventListener('visibilitychange', onVisible);
      stream?.abort();
      if (session && !leavingDocument) {
        forgetSession(session);
        void api(`live/${session}`, 'DELETE').catch(() => {
          // The server releases the bounded pause even if navigation loses the connection.
        });
      }
    };
  });
</script>

{#snippet values(items: ValueSnapshot[])}
  <dl class="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 gap-y-2 wrap-anywhere [&>dt]:font-semibold">
    {#each items as item}
      <dt>{item.name} <small>({item.source})</small></dt>
      <dd>{item.status === 'unavailable' ? 'Unavailable' : JSON.stringify(item.value)}{item.status === 'truncated' ? ' (truncated)' : ''}</dd>
    {/each}
  </dl>
{/snippet}

<h1 class="sr-only">{instanceLabel(instance)}</h1>
{#if liveEnabled && debuggerControls}
  <Portal target={debuggerControls}>
    <button class="btn preset-filled-warning-500" disabled={!canResume} onclick={() => act(() => command('step'))}><CommandIcon name="step" />Step</button>
    <button class="btn preset-filled-warning-500" disabled={!canResume} onclick={() => act(() => command('continue'))}><CommandIcon name="play" />Continue</button>
  </Portal>
{/if}

<div class="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
  {#if liveEnabled}
    <button class="btn btn-sm preset-tonal" disabled={busy} aria-pressed={fallbackArmed}
      onclick={() => changeBreakpoint(fallback, !fallbackArmed)}><CommandIcon name="breakpoint" />{fallback.label}</button>
    {#if session}
      <button class="btn btn-sm preset-tonal" disabled={busy} onclick={() => act(detach)}><CommandIcon name="detach" />Detach</button>
    {/if}
    {#if live?.pause}
      <p role="status"><strong>Paused execution</strong> · {live.pause.operation.name} · auto-resumes in {remaining}s</p>
      <details>
        <summary>Pause details</summary>
        <p>The diagram shows the last observed state while execution is paused.</p>
        <dl class="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 wrap-anywhere [&>dt]:font-semibold">
          <dt>Event</dt><dd>{live.pause.operation.eventName ?? 'Not reported'}</dd>
          <dt>Execution attempt</dt><dd>{live.pause.operation.attemptId}</dd>
          {#if live.pause.operation.traceId}<dt>Trace</dt><dd>{live.pause.operation.traceId}</dd>{/if}
        </dl>
        {#if live.pause.values.length}{@render values(live.pause.values)}{:else}<p>No authorized values are available at this boundary.</p>{/if}
      </details>
    {:else if session}
      <p role="status">{live?.status === 'stepping' ? 'Waiting for the next boundary in this execution.'
        : live?.status === 'resuming' ? (live.reason === 'pause expired' ? 'Pause expired; resuming execution.' : 'Continuing execution.')
        : live?.status === 'preparing' ? 'Preparing pause snapshot.'
        : live ? `${live.breakpoints.length} ${live.breakpoints.length === 1 ? 'breakpoint' : 'breakpoints'} armed.`
        : 'Connecting debugger…'}{live?.status === 'armed' && live.reason && live.reason !== 'continued' ? ` (${live.reason})` : ''}</p>
    {/if}
  {/if}
  {#if !session || live?.status === 'armed'}
    {#if snapshotMessage}<p role="status">{snapshotMessage}</p>
    {:else if status && !versionMatches}
      <p role="status">This instance runs v{status.version}. Breakpoints in this workspace only stop v{definition.version}.</p>
    {:else if status}
      <p role="status">{status.status}{status.states?.length ? ` · ${status.states.join(' / ')}` : ''} · observed {new Date(status.observedAt).toLocaleTimeString()}</p>
      {#if status.values?.length}<details><summary>Instance values</summary>{@render values(status.values)}</details>{/if}
    {:else}<p role="status">Reading current state…</p>{/if}
  {/if}
  {#if !session || live?.status === 'armed'}
    <button class="btn btn-sm preset-tonal" disabled={busy} onclick={() => act(refresh)}><CommandIcon name="refresh" />Refresh state</button>
  {/if}
  {#if error}<p role="alert">{error}</p>{/if}
  {#if streamMessage}<p role="status">{streamMessage}</p>{/if}
  {#if heartbeatMessage}<p role="status">{heartbeatMessage}</p>{/if}
</div>

<DefinitionWorkspace {definition} {catalog} status={versionMatches ? status : undefined} {instance}
  pausedOperation={live?.pause?.operation} allowBreakpoints={liveEnabled}
  {breakpoints} onbreakpointchange={changeBreakpoint} />
