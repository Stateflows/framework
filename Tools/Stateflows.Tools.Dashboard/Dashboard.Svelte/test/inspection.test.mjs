import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { setTimeout } from 'node:timers/promises';
import { test } from 'node:test';

const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
const token = process.env.Stateflows__Dashboard__AccessToken;
const base = '/stateflows/inspection/api/v1/';
const scope = (type, name, version = 1, instance = randomUUID()) => ({ type, name, version, instance });

async function request(path, { method = 'GET', body, expected = 200, credential = token, version } = {}) {
  const response = await fetch(`${host}${path}`, {
    method, headers: {
      ...(credential ? { Authorization: `Bearer ${credential}` } : {}),
      ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
      ...(version !== undefined ? { 'x-stateflows-behavior-version': version } : {})
    }, body: JSON.stringify(body), signal: AbortSignal.timeout(15000)
  });
  if (response.status !== expected) assert.fail(`${path}: expected ${expected}, got ${response.status}: ${await response.text()}`);
  return expected === 200 || expected === 201 ? response.json() : undefined;
}

const api = (path, options) => request(base + path, options);
const status = (s, expected = 200) => api(`status?${new URLSearchParams(s)}`, { expected });
const instances = ({ instance: _, ...s }) => api(`instances?${new URLSearchParams(s)}`);
function invoke(s, group, operation, body, options) {
  return request(`/stateflows-dashboard/${group}/${s.name}/${s.instance}/${operation}`,
    { method: 'POST', body, expected: operation === 'initialize' ? 201 : 200, version: s.version, ...options });
}
const send = (s, operation, body = operation === 'initialize' ? {} : { event: operation === 'approve' ? { total: 125 } : {} }) =>
  invoke(s, 'stateMachines', operation, body);
const audit = s => invoke(s, 'activities', 'input/int32', { tokens: [3] });
const assist = s => invoke(s, 'aiAgents', 'string', { event: 'Review this request.' });
const count = s => invoke(s, 'entities', 'countReview', { event: {} });
const writeCount = s => invoke(s, 'entities', 'count', { event: 5 }, { method: 'PUT' });
const arm = (scope, operation = 'event', elementId = null) => api('live/', { method: 'POST', body: { scope, operation, elementId } });
const cmd = (id, command, pause, expected = 204) => api(`live/${id}/${command}/${pause}`, { method: 'POST', expected });
const detach = id => api(`live/${id}`, { method: 'DELETE', expected: 204 });
const changeBreakpoint = (id, operation, elementId, enabled, expected = 204) =>
  api(`live/${id}/breakpoints`, { method: 'PUT', body: { operation, elementId, enabled }, expected });

test('trace collection starts paused, captures execution input and stops on pause', async () => {
  const trace = randomUUID();
  const paused = randomUUID();
  const instance = randomUUID();
  const call = async (traceId, target = instance) => fetch(`${host}/stateflows-dashboard/stateMachines/RetailReview/${target}/approve`, {
    method: 'POST',
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json',
      'x-stateflows-dashboard-trace-id': traceId, 'x-stateflows-dashboard-external-actor-id': 'test-client' },
    body: JSON.stringify({ event: { total: 125 } })
  });
  assert.equal((await api('traces/')).enabled, false);
  await api('traces/resume', { method: 'POST', expected: 204 });
  try {
    assert.ok((await call(trace)).ok);
    const snapshot = await api(`traces/?traceId=${trace}`);
    const entries = snapshot.entries.filter(entry => entry.traceId === trace);
    assert.ok(entries.some(entry => entry.kind === 'dispatch' && entry.actor === 'test-client'));
    assert.ok(entries.some(entry => entry.kind === 'execution.start' && entry.attemptId));
    assert.ok(entries.some(entry => entry.kind === 'operation'));
    assert.ok(entries.some(entry => entry.kind === 'execution.end'));
    const summary = snapshot.traces.find(item => item.traceId === trace);
    assert.equal(summary?.firstExecution.behavior.behaviorClass.name, 'RetailReview');
    assert.equal(summary.firstExecution.behavior.instance, instance);
    assert.equal(summary.firstExecution.eventName, 'Approve');
    assert.equal(new Set(entries.map(entry => entry.entryId)).size, entries.length);
    const root = entries.find(entry => entry.kind === 'execution.start' && entry.behavior.instance === instance);
    assert.ok(root?.spanId);
    assert.equal(root.data?.status, 'captured');
    assert.equal(root.data.event.Total, 125);
    assert.equal(root.data.headers['x-stateflows-dashboard-trace-id'], trace);
    assert.ok(root.data.omittedHeaders.includes('x-stateflows-http-context'));
    assert.ok(!JSON.stringify(root.data).includes(token));
    assert.ok(!JSON.stringify(entries.map(entry => entry.data)).includes(token));
    const embedded = entries.filter(entry => entry.kind === 'execution.start' && entry.ownerId);
    assert.ok(embedded.length > 0, 'embedded executions should record their runtime owner');
    for (const execution of embedded) {
      assert.deepEqual(execution.ownerId, root.behavior);
      assert.ok(execution.parentId, 'embedded executions should record their immediate parent');
    }
    const independent = entries.filter(entry => entry.kind === 'execution.start' && entry.behavior.behaviorClass.name === 'ReviewAudit');
    assert.ok(independent.length > 0);
    assert.ok(independent.every(entry => !entry.ownerId), 'ordinary downstream calls must not become group members');
    const operations = entries.filter(entry => entry.kind === 'operation');
    const event = operations.find(entry => entry.attemptId === root.attemptId && entry.name === 'event');
    assert.equal(event?.parentSpanId, root.spanId);
    const stateEntry = operations.find(entry => entry.attemptId === root.attemptId && entry.name === 'state.entry');
    assert.ok(stateEntry);
    assert.ok(operations.some(entry => entry.name === 'state.entry.action' && entry.parentSpanId === stateEntry.spanId));
    const child = entries.find(entry => entry.kind === 'execution.start' && entry.parentSpanId &&
      operations.some(operation => operation.spanId === entry.parentSpanId && operation.attemptId !== entry.attemptId));
    assert.ok(child, 'a downstream execution should belong to the operation that sent it');
    for (const operation of operations) {
      const end = entries.find(entry => entry.kind === 'operation.end' && entry.spanId === operation.spanId);
      assert.ok(end, `missing end for ${operation.name}`);
      assert.ok(['Succeeded', 'Passed', 'Rejected'].includes(end.outcome));
      assert.ok(end.durationMilliseconds >= 0);
    }
    assert.ok((await call(trace, randomUUID())).ok);
    const updated = (await api('traces/')).traces.find(item => item.traceId === trace);
    assert.deepEqual(updated.firstExecution, summary.firstExecution);
    assert.ok(updated.executions > summary.executions);
  } finally {
    await api('traces/pause', { method: 'POST', expected: 204 });
  }
  assert.ok((await call(paused, randomUUID())).ok);
  assert.ok(!(await api(`traces/?traceId=${paused}`)).entries.some(entry => entry.traceId === paused));
  await api('traces/', { credential: null, expected: 401 });
  await api('traces/resume', { method: 'POST', credential: null, expected: 401 });
});

test('trusted trace parent header requires a valid trace and links the execution', async () => {
  const trace = randomUUID();
  const parent = randomUUID();
  const target = randomUUID();
  const call = headers => fetch(`${host}/stateflows-dashboard/stateMachines/RetailReview/${target}/approve`, {
    method: 'POST', headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify({ event: { total: 125 } })
  });
  assert.equal((await call({ 'x-stateflows-dashboard-parent-span-id': parent })).status, 400);
  assert.equal((await call({ 'x-stateflows-dashboard-trace-id': trace, 'x-stateflows-dashboard-parent-span-id': 'invalid' })).status, 400);
  await api('traces/resume', { method: 'POST', expected: 204 });
  try {
    assert.ok((await call({ 'x-stateflows-dashboard-trace-id': trace, 'x-stateflows-dashboard-parent-span-id': parent })).ok);
    const entries = (await api(`traces/?traceId=${trace}`)).entries;
    const execution = entries.find(entry => entry.kind === 'execution.start' && entry.behavior.instance === target);
    assert.equal(execution?.parentSpanId, parent);
  } finally {
    await api('traces/pause', { method: 'POST', expected: 204 });
  }
});

test('pausing collection marks in-flight executions incomplete', async () => {
  const trace = randomUUID();
  const target = scope('StateMachine', 'RetailReview');
  await api('traces/resume', { method: 'POST', expected: 204 });
  const { id } = await arm(target);
  let pending;
  try {
    pending = fetch(`${host}/stateflows-dashboard/stateMachines/RetailReview/${target.instance}/approve`, {
      method: 'POST', headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json',
        'x-stateflows-dashboard-trace-id': trace }, body: JSON.stringify({ event: { total: 125 } })
    });
    const state = await waitFor(id, view => view.status === 'paused');
    await api('traces/pause', { method: 'POST', expected: 204 });
    await cmd(id, 'continue', state.pause.id);
    assert.ok((await pending).ok);
    const entries = (await api(`traces/?traceId=${trace}`)).entries;
    const started = entries.find(entry => entry.kind === 'execution.start' && entry.behavior.instance === target.instance);
    assert.ok(started);
    assert.ok(entries.some(entry => entry.kind === 'execution.interrupted' && entry.attemptId === started.attemptId));
    assert.ok(!entries.some(entry => entry.kind === 'execution.end' && entry.attemptId === started.attemptId));
    const operation = entries.find(entry => entry.kind === 'operation' && entry.attemptId === started.attemptId);
    assert.ok(operation);
    assert.ok(!entries.some(entry => entry.kind === 'operation.end' && entry.spanId === operation.spanId));
  } finally {
    await api('traces/pause', { method: 'POST', expected: 204 });
    await detach(id);
    await pending;
  }
});

async function* liveUpdates(id, signal) {
  const response = await fetch(`${host}${base}live/${id}/stream`, {
    headers: { Authorization: `Bearer ${token}` }, signal
  });
  assert.equal(response.status, 200);
  assert.match(response.headers.get('content-type'), /^text\/event-stream/);
  let rest = '';
  for await (const chunk of response.body.pipeThrough(new TextDecoderStream())) {
    const lines = (rest + chunk).split('\n');
    rest = lines.pop();
    for (const line of lines) if (line.startsWith('data: ')) yield JSON.parse(line.slice(6));
  }
}

async function waitFor(id, predicate) {
  for (let i = 0; i < 50; i++) {
    const view = await api(`live/${id}`);
    if (predicate(view)) return view;
    await setTimeout(60);
  }
  assert.fail('Debugger did not reach the expected state.');
}

test('the package owns and protects generated behavior APIs and their document', async () => {
  assert.ok(token, 'Run the Dashboard example with Stateflows__Dashboard__AccessToken and use the same token here.');
  const review = scope('StateMachine', 'RetailReview');
  for (const credential of [null, 'invalid-dashboard-token']) {
    await api('behavior-openapi.json', { credential, expected: 401 });
    await invoke(review, 'stateMachines', 'initialize', {}, { credential, expected: 401 });
  }
  await status(review, 404);
  const document = await api('behavior-openapi.json');
  assert.ok(document.paths['/stateflows-dashboard/stateMachines/RetailReview/{instance}/approve'].post);
  assert.ok(Object.keys(document.paths).every(path => path.startsWith('/stateflows-dashboard')));
  await api('v1.json', { expected: 404 });
  await request(`/demo/reviews/retail/${review.instance}/initialize`, { method: 'POST', expected: 404 });
});

test('discovery respects authorization, registration versions and stateless actions', async () => {
  await api('definitions', { credential: null, expected: 401 });
  await api('recordings', { expected: 404 });
  const catalog = await api('definitions');
  const example = catalog.machines.filter(model => model.name === 'WholesaleReview');
  assert.deepEqual(example.map(model => model.version).sort(), [1, 2]);
  const embedded = catalog.activities.filter(model => model.name.includes('Awaiting approval.do'));
  assert.equal(embedded.length, 2);
  assert.ok(embedded.every(model => model.embedded));
  assert.equal((await instances(scope('Action', 'StatelessReceipt'))).coverage, 'stateless');

  const v1 = scope('StateMachine', 'WholesaleReview', 1);
  const v2 = scope('StateMachine', 'WholesaleReview', 2);
  await status(v1, 404);
  assert.equal((await send(v1, 'initialize')).statusText, 'Initialized');
  assert.equal((await send(v2, 'initialize')).statusText, 'Initialized');
  const old = await instances(v1);
  const current = await instances(v2);
  assert.ok(old.instances.some(row => row.instance === v1.instance));
  assert.ok(!old.instances.some(row => row.instance === v2.instance));
  assert.ok(current.instances.some(row => row.instance === v2.instance));
  assert.ok(!current.instances.some(row => row.instance === v1.instance));
  const moved = await status({ ...v2, version: 1 });
  assert.equal(moved.version, 2);
  assert.equal(moved.states, null);
});

test('visualizer showcases restore parallel checks and route all incident types', async () => {
  const release = scope('StateMachine', 'ReleaseCoordination');
  assert.equal((await send(release, 'initialize')).statusText, 'Initialized');
  for (const step of ['startChecks', 'pauseRelease', 'resumeRelease']) {
    assert.equal((await send(release, step)).statusText, 'Consumed');
  }
  assert.deepEqual((await status(release)).states.toSorted(),
    ['Parallel checks', 'Preparing release', 'Quality pending', 'Security pending']);
  await send(release, 'passQualityCheck');
  assert.ok((await status(release)).states.includes('Security pending'));
  await send(release, 'passSecurityCheck');
  assert.deepEqual((await status(release)).states, ['Preparing release', 'Ready to publish']);
  await send(release, 'publishRelease');
  assert.equal((await status(release)).status, 'Finalized');

  for (const [classification, expected] of [['critical', 'Emergency response'],
    ['security', 'Security response'], ['operations', 'Operations response']]) {
    const incident = scope('StateMachine', 'IncidentTriage');
    await send(incident, 'initialize');
    assert.equal((await send(incident, 'classifyIncident', {
      event: { critical: classification === 'critical', securityRelated: classification === 'security' }
    })).statusText, 'Consumed');
    assert.deepEqual((await status(incident)).states, [expected]);
    await send(incident, 'resolveIncident');
    assert.equal((await status(incident)).status, 'Finalized');
  }
});

test('SSE pushes renewals and multiple breakpoints without extending pauses', async () => {
  const review = scope('StateMachine', 'RetailReview');
  assert.equal((await send(review, 'initialize')).statusText, 'Initialized');
  const catalog = await api('definitions');
  const machine = catalog.machines.find(model => model.name === review.name);
  const approved = machine.states.find(state => state.name === 'Approved');
  const transition = machine.transitions.find(edge => edge.targetId === approved.id);
  const guard = { operation: 'transition.guard', elementId: transition.id };
  const { id } = await arm(review);
  const heartbeat = options => api(`live/${id}/heartbeat`, { method: 'POST', expected: 204, ...options });
  const controller = new AbortController();
  const updates = liveUpdates(id, AbortSignal.any([controller.signal, AbortSignal.timeout(20000)]));
  async function next(predicate) {
    for (;;) {
      const { value, done } = await updates.next();
      assert.equal(done, false, 'Debugger stream closed before the expected snapshot');
      if (predicate(value)) return value;
    }
  }
  let attached = true;
  try {
    await api(`live/${id}/stream`, { credential: null, expected: 401 });
    await heartbeat({ credential: null, expected: 401 });
    await api(`live/${randomUUID()}/stream`, { expected: 404 });
    assert.deepEqual((await next(() => true)).breakpoints, [{ operation: 'event', elementId: null }]);
    await changeBreakpoint(id, guard.operation, 'unknown', true, 400);
    await changeBreakpoint(id, guard.operation, guard.elementId, true);
    const both = [{ operation: 'event', elementId: null }, guard];
    assert.deepEqual((await next(view => view.breakpoints.length === 2)).breakpoints, both);
    assert.equal((await send({ ...review, instance: randomUUID() }, 'initialize')).statusText, 'Initialized');
    const delivery = send(review, 'approve');
    void delivery.catch(() => {});
    const { pause: first, expiresAt } = await next(view => view.pause);
    assert.equal(first.operation.name, 'event');
    assert.ok(first.values.some(item => item.name === 'approvalLimit' && item.value === 1000));
    await heartbeat();
    const renewed = await next(view => Date.parse(view.expiresAt) > Date.parse(expiresAt));
    assert.deepEqual(renewed.pause, first);
    assert.deepEqual(renewed.breakpoints, both);
    await status(review, 409);
    await cmd(id, 'continue', first.id);
    const { pause: second, breakpoints } = await next(view => view.pause && view.pause.id !== first.id);
    assert.equal(second.operation.attemptId, first.operation.attemptId);
    assert.equal(second.operation.name, 'transition.guard');
    assert.deepEqual(breakpoints, both);
    await cmd(id, 'continue', first.id, 404);
    await changeBreakpoint(id, 'event', null, false);
    assert.deepEqual((await next(view => view.breakpoints.length === 1)).breakpoints, [guard]);
    await cmd(id, 'step', second.id);
    const { pause: third } = await next(view => view.pause && view.pause.id !== second.id);
    assert.equal(third.operation.attemptId, first.operation.attemptId);
    await cmd(id, 'continue', third.id);
    assert.equal((await delivery).statusText, 'Consumed');
    assert.deepEqual((await status(review)).states, ['Approved']);
    assert.deepEqual((await next(view => view.status === 'armed')).breakpoints, [guard]);
    await changeBreakpoint(id, 'event', null, true);
    const pending = invoke(review, 'stateMachines', 'approve', { event: { total: 125 } }, { expected: 409 });
    void pending.catch(() => {});
    await next(view => view.pause?.operation.name === 'event');
    await detach(id);
    attached = false;
    assert.equal(await next(view => view === null), null);
    await heartbeat({ expected: 404 });
    await pending;
  } finally {
    await updates.return();
    controller.abort();
    if (attached) await detach(id);
  }
});

test('a fresh multi-version instance pauses on initialization, guards, effects, and empty entry actions', async () => {
  const review = scope('StateMachine', 'WholesaleReview', 2);
  const catalog = await api('definitions');
  const machine = catalog.machines.find(model => model.name === review.name && model.version === review.version);
  const approved = machine.states.find(state => state.name === 'Approved');
  const transition = machine.transitions.find(edge => edge.targetId === approved.id);
  await status(review, 404);
  const { id } = await arm(review, 'state.entry', machine.initialStateId);
  try {
    await status(review, 404);
    await changeBreakpoint(id, 'state.entry', approved.id, true);
    await changeBreakpoint(id, 'transition.guard', transition.id, true);
    await changeBreakpoint(id, 'transition.effect', transition.id, true);
    const initialize = invoke(review, 'stateMachines', 'initialize', {}, { version: undefined });
    void initialize.catch(() => {});
    const { pause: initial } = await waitFor(id, view => view.pause);
    assert.equal(initial.operation.elementId, machine.initialStateId);
    await cmd(id, 'continue', initial.id);
    assert.equal((await initialize).statusText, 'Initialized');

    const delivery = invoke(review, 'stateMachines', 'approve', { event: { total: 125 } }, { version: undefined });
    void delivery.catch(() => {});
    let previous = initial;
    for (const [operation, elementId] of [['transition.guard', transition.id], ['transition.effect', transition.id],
      ['state.entry', approved.id]]) {
      const { pause } = await waitFor(id, view => view.pause && view.pause.id !== previous.id);
      assert.equal(pause.operation.name, operation);
      assert.equal(pause.operation.elementId, elementId);
      await cmd(id, 'continue', pause.id);
      previous = pause;
    }
    assert.equal((await delivery).statusText, 'Consumed');
  } finally { await detach(id); }
});

test('breakpoints can be armed against another version and never stop the running version', async () => {
  const current = scope('StateMachine', 'WholesaleReview', 2);
  const legacy = { ...current, version: 1 };
  await send(legacy, 'initialize');
  const { id } = await arm(current);
  try {
    assert.equal((await status(current)).version, 1);
    await invoke(legacy, 'stateMachines', 'finalize', {}, { version: undefined });
    const snapshot = await api(`live/${id}`);
    assert.equal(snapshot.status, 'armed');
    assert.equal(snapshot.reason, null);
  } finally { await detach(id); }
});

test('individual actions step in order and one hosted do breakpoint stops at startup and finalization', async () => {
  const review = scope('StateMachine', 'RetailReview');
  const catalog = await api('definitions');
  const machine = catalog.machines.find(model => model.name === review.name);
  const state = machine.states.find(item => item.id === machine.initialStateId);
  assert.equal(state.entryActionIds.length, 2);
  assert.equal(state.exitActionIds.length, 2);
  const { id } = await arm(review, 'state.entry.action', state.entryActionIds[0]);
  let previous;
  async function hit(name, elementId) {
    const { pause } = await waitFor(id, view => view.pause && view.pause.id !== previous?.id);
    assert.equal(pause.operation.name, name);
    assert.equal(pause.operation.elementId, elementId);
    previous = pause;
    return pause;
  }
  try {
    await changeBreakpoint(id, 'state.do', state.id, true);
    await changeBreakpoint(id, 'state.exit', state.id, true);
    const initialization = send(review, 'initialize');
    void initialization.catch(() => {});
    const first = await hit('state.entry.action', state.entryActionIds[0]);
    await cmd(id, 'step', first.id);
    const second = await hit('state.entry.action', state.entryActionIds[1]);
    assert.equal(second.operation.attemptId, first.operation.attemptId);
    await cmd(id, 'continue', second.id);
    const hosted = await hit('state.do', state.id);
    assert.equal(hosted.operation.attemptId, first.operation.attemptId);
    await cmd(id, 'continue', hosted.id);
    assert.equal((await initialization).statusText, 'Initialized');

    const delivery = send(review, 'approve');
    void delivery.catch(() => {});
    const finalize = await hit('state.do', state.id);
    assert.notEqual(finalize.operation.attemptId, hosted.operation.attemptId);
    await cmd(id, 'continue', finalize.id);
    const exit = await hit('state.exit', state.id);
    assert.equal(exit.operation.attemptId, finalize.operation.attemptId);
    await cmd(id, 'step', exit.id);
    const firstExit = await hit('state.exit.action', state.exitActionIds[0]);
    await cmd(id, 'step', firstExit.id);
    const secondExit = await hit('state.exit.action', state.exitActionIds[1]);
    assert.equal(secondExit.operation.attemptId, exit.operation.attemptId);
    await cmd(id, 'continue', secondExit.id);
    assert.equal((await delivery).statusText, 'Consumed');
  } finally { await detach(id); }
});

test('a transition without an effect handler can pause before execution', async () => {
  const review = scope('StateMachine', 'RetailReview');
  const catalog = await api('definitions');
  const machine = catalog.machines.find(model => model.name === review.name);
  const otherwise = machine.transitions.find(edge => edge.isElse);
  const { id } = await arm(review, 'transition.effect', otherwise.id);
  try {
    await send(review, 'initialize');
    const delivery = send(review, 'approve', { event: { total: 1250 } });
    void delivery.catch(() => {});
    const { pause } = await waitFor(id, view => view.pause);
    assert.equal(pause.operation.name, 'transition.effect');
    assert.equal(pause.operation.elementId, otherwise.id);
    await cmd(id, 'continue', pause.id);
    assert.equal((await delivery).statusText, 'Consumed');
    assert.deepEqual((await status(review)).states, ['Manual review']);
  } finally { await detach(id); }
});

test('entity mutations and permitted field writes pause without exposing the entity object', async () => {
  const counter = scope('Entity', 'ReviewCounter');
  await count(counter);
  const catalog = await api('definitions');
  const entity = catalog.entities.find(model => model.name === counter.name);
  const mutation = entity.members.find(member => member.kind === 'mutation');
  const field = entity.members.find(member => member.kind === 'field' && member.name === 'Count');
  for (const [target, member, operation] of [
    ['entity.mutation', mutation, count], ['entity.field', field, writeCount]
  ]) {
    const { id } = await arm(counter, target, member.id);
    try {
      const delivery = operation(counter);
      void delivery.catch(() => {});
      const { pause } = await waitFor(id, view => view.pause);
      assert.equal(pause.operation.elementId, member.id);
      assert.deepEqual(pause.values, operation === count ? [] :
        [{ name: 'Count', source: 'requested field write', status: 'available', value: 5 }]);
      await cmd(id, 'continue', pause.id);
      assert.equal((await delivery).statusText, 'Consumed');
    } finally { await detach(id); }
  }
  assert.deepEqual((await status(counter)).values,
    [{ name: 'Count', source: 'entity field read', status: 'available', value: 5 }]);
});

test('activity pauses expire safely', async () => {
  const activity = scope('Activity', 'ReviewAudit');
  await audit(activity);
  assert.ok(Array.isArray((await status(activity)).activeNodes));
  const catalog = await api('definitions');
  const nodes = catalog.activities.find(model => model.name === activity.name).nodes;
  const attach = await arm(activity);
  try {
    const delivery = audit(activity);
    void delivery.catch(() => {});
    const { pause: first } = await waitFor(attach.id, view => view.pause);
    await cmd(attach.id, 'step', first.id);
    const { pause: input } = await waitFor(attach.id, view => view.pause && view.pause.id !== first.id);
    assert.equal(input.operation.attemptId, first.operation.attemptId);
    assert.equal(input.operation.elementId, nodes.find(node => node.kind === 'InputPin').id);
    await cmd(attach.id, 'step', input.id);
    const { pause: flow } = await waitFor(attach.id, view => view.pause && view.pause.id !== input.id);
    assert.equal(flow.operation.name, 'flow.activate');
    await cmd(attach.id, 'step', flow.id);
    const { pause: action } = await waitFor(attach.id, view => view.pause && view.pause.id !== flow.id);
    assert.equal(action.operation.attemptId, first.operation.attemptId);
    assert.equal(action.operation.elementId, nodes.find(node => node.name === 'Register audit').id);
    await delivery;
    const resumed = await waitFor(attach.id, view => view.status === 'armed');
    assert.equal(resumed.reason, 'pause expired');
    assert.deepEqual(resumed.breakpoints, [{ operation: 'event', elementId: null }]);
    const next = audit(activity);
    void next.catch(() => {});
    const { pause } = await waitFor(attach.id, view => view.pause);
    assert.notEqual(pause.operation.attemptId, first.operation.attemptId);
    await cmd(attach.id, 'continue', pause.id);
    await next;
  } finally { await detach(attach.id); }
});

test('a plain activity flow can pause before activation', async () => {
  const activity = scope('Activity', 'ReviewAudit');
  const catalog = await api('definitions');
  const { flows } = catalog.activities.find(model => model.name === activity.name);
  const [flow] = flows;
  const { id } = await arm(activity, 'flow.activate', flow.id);
  try {
    const delivery = audit(activity);
    void delivery.catch(() => {});
    const { pause } = await waitFor(id, view => view.pause);
    assert.equal(pause.operation.name, 'flow.activate');
    assert.equal(pause.operation.elementId, flow.id);
    await cmd(id, 'continue', pause.id);
    assert.equal((await delivery).statusText, 'Consumed');
  } finally { await detach(id); }
});

test('an action-backed AI agent is discoverable and can pause and step without a model service', async () => {
  const agent = scope('AIAgent', 'ReviewAssistant');
  const catalog = await api('definitions');
  assert.equal(catalog.actions.find(item => item.name === agent.name).type, agent.type);
  assert.equal((await assist(agent)).statusText, 'Consumed');
  assert.ok((await instances(agent)).instances.some(row => row.instance === agent.instance));
  const { id } = await arm(agent, 'action.invoke');
  try {
    const delivery = assist(agent);
    void delivery.catch(() => {});
    const { pause } = await waitFor(id, view => view.pause);
    assert.equal(pause.operation.name, 'action.invoke');
    await cmd(id, 'step', pause.id);
    assert.equal((await delivery).statusText, 'Consumed');
    assert.match((await waitFor(id, view => view.status === 'armed')).reason, /execution ended/);
  } finally { await detach(id); }
});
