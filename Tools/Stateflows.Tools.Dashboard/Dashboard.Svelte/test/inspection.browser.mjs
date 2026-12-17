import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { test } from 'node:test';
import { chromium } from 'playwright';

test('API client tabs retain independent state across dashboard navigation', { timeout: 90000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const backend = process.env.INSPECTION_TEST_BACKEND_URL ?? host;
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token);
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  const page = await browser.newPage({ viewport: { width: 1700, height: 1000 } });
  const instance = randomUUID();
  const other = randomUUID();
  const route = id => `#type=StateMachine&name=WholesaleReview&version=1&tab=instances&instance=${id}`;
  const headers = { authorization: `Bearer ${token}` };
  try {
    page.setDefaultTimeout(20000);
    await page.goto(`${host}/stateflows/inspection/${route(instance)}`);
    await page.evaluate(() => localStorage.setItem('stateflows.inspection.apiClientWindow',
      JSON.stringify({ width: 1100, height: 600, x: 550, y: 180 })));
    await page.getByLabel('Dashboard access token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('button', { name: 'API client', exact: true }).click();
    const panel = page.getByRole('dialog', { name: /API client/ });
    const tabs = panel.getByRole('tablist', { name: 'API clients', exact: true });
    const endpoints = panel.getByRole('navigation', { name: 'API endpoints', exact: true });
    await endpoints.getByText('Initialize', { exact: true }).click();
    await panel.getByRole('tab', { name: 'Auth', exact: true }).click();
    await panel.getByPlaceholder('Token', { exact: true }).filter({ visible: true }).fill('tab-one-draft');
    await panel.getByRole('button', { name: 'Hide sidebar', exact: true }).click();
    await panel.getByRole('button', { name: 'New client', exact: true }).click();
    await endpoints.waitFor();
    assert.equal(await tabs.getByRole('tab').count(), 2);
    await panel.getByRole('tab', { name: 'Auth', exact: true }).click();
    assert.equal(await panel.getByPlaceholder('Token', { exact: true }).filter({ visible: true }).inputValue(), '');
    await tabs.getByRole('tab').first().click();
    await endpoints.waitFor({ state: 'hidden' });
    assert.equal(await panel.getByPlaceholder('Token', { exact: true }).filter({ visible: true }).inputValue(), 'tab-one-draft');
    await panel.getByRole('button', { name: /^Send (POST|request)/i }).first().waitFor();
    await page.evaluate(hash => { location.hash = hash; }, route(other));
    await page.getByRole('heading', { name: other, exact: true }).waitFor();
    await page.getByRole('button', { name: 'API client', exact: true }).click();
    await tabs.getByRole('tab', { name: new RegExp(other) }).waitFor();
    assert.equal(await tabs.getByRole('tab').count(), 3);
    await tabs.getByRole('tab').first().click();
    await page.evaluate(() => { location.hash = '#view=traces'; });
    await page.getByRole('heading', { name: 'Traces', exact: true }).waitFor();
    await panel.waitFor();
    await page.request.post(`${backend}/stateflows/inspection/api/v1/traces/resume`, { headers });
    const response = page.waitForResponse(item => item.request().method() === 'POST' &&
      new URL(item.url()).pathname === `/stateflows-dashboard/stateMachines/WholesaleReview/${instance}/initialize`);
    await panel.getByRole('button', { name: /^Send (POST|request)/i }).first().click();
    assert.ok((await response).ok());
    const snapshot = await (await page.request.get(`${backend}/stateflows/inspection/api/v1/traces/`, { headers })).json();
    const trace = snapshot.traces.find(item => item.behaviors.some(behavior => behavior.instance === instance));
    assert.ok(trace);
    await page.evaluate(id => { location.hash = `#view=traces&trace=${id}`; }, trace.traceId);
    await page.getByRole('tree', { name: 'Trace hierarchy' }).waitFor();
    assert.equal(await tabs.getByRole('tab').count(), 3);
    await panel.getByRole('button', { name: 'Close tab', exact: true }).click();
    assert.equal(await tabs.getByRole('tab').count(), 2);
    await endpoints.waitFor();
    await panel.getByRole('button', { name: 'Close API client', exact: true }).click();
    await panel.waitFor({ state: 'hidden' });
    await page.getByRole('button', { name: 'API clients (2)', exact: true }).click();
    await panel.waitFor();
    assert.equal(await tabs.getByRole('tab').count(), 2);
    await panel.getByRole('button', { name: 'Close tab', exact: true }).click();
    await panel.getByRole('button', { name: 'Close tab', exact: true }).click();
    await panel.waitFor({ state: 'hidden' });
    assert.equal(await page.getByRole('button', { name: /^API clients \(/ }).count(), 0);
  } finally {
    await page.request.post(`${backend}/stateflows/inspection/api/v1/traces/pause`, { headers });
    await browser.close();
  }
});

test('trace workspace shows live execution, sequence and operation details', { timeout: 90000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const backend = process.env.INSPECTION_TEST_BACKEND_URL ?? host;
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token);
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  try {
    page.setDefaultTimeout(20000);
    await page.request.post(`${backend}/stateflows/inspection/api/v1/traces/pause`, { headers: { authorization: `Bearer ${token}` } });
    await page.goto(`${host}/stateflows/inspection/`);
    await page.getByLabel('Dashboard access token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('link', { name: /Traces/ }).click();
    await page.getByRole('button', { name: 'Resume collection' }).click();
    const trace = randomUUID();
    const instance = randomUUID();
    const response = await page.request.post(`${backend}/stateflows-dashboard/stateMachines/RetailReview/${instance}/approve`, {
      headers: { authorization: `Bearer ${token}`, 'x-stateflows-dashboard-trace-id': trace,
        'x-stateflows-dashboard-parent-span-id': randomUUID(),
        'x-stateflows-dashboard-external-actor-id': 'test-client' },
      data: { event: { total: 125 } }
    });
    assert.ok(response.ok());
    const traceRow = page.getByRole('list', { name: 'Trace history' }).getByRole('button',
      { name: new RegExp(`RetailReview · ${instance} · Approve`) });
    await traceRow.waitFor();
    assert.ok(!(await traceRow.innerText()).includes(trace));
    const traceFilter = page.getByLabel('Filter traces');
    await traceFilter.fill(trace);
    await traceRow.waitFor();
    await traceFilter.fill('Approve');
    await traceRow.waitFor();
    await traceRow.click();
    const tree = page.getByRole('tree', { name: 'Trace hierarchy' });
    const root = tree.getByRole('treeitem', { name: new RegExp(`^StateMachine · RetailReview · ${instance} ·.*Parent not available`) });
    await root.locator('[data-part="branch-control"]').first().click();
    const sequence = page.getByRole('group', { name: 'Observed communication sequence', exact: true });
    await sequence.waitFor();
    const details = page.getByRole('region', { name: 'Trace details' });
    const eventData = details.getByLabel('Event contents', { exact: true });
    assert.equal(JSON.parse(await eventData.innerText()).Total, 125);
    const headersData = details.getByLabel('Event headers', { exact: true });
    assert.equal(JSON.parse(await headersData.innerText())['x-stateflows-dashboard-trace-id'], trace);
    assert.ok(!(await headersData.innerText()).includes(token));
    const rootBar = sequence.getByRole('button', { name: new RegExp(`^Execution Approve · StateMachine · RetailReview · ${instance} ·`) });
    await rootBar.focus();
    await rootBar.press(' ');
    assert.equal(await rootBar.getAttribute('aria-pressed'), 'true');
    assert.equal(await root.getAttribute('aria-selected'), 'true');
    await sequence.getByRole('button', { name: 'Participant External · test-client', exact: true }).click();
    await details.getByRole('heading', { name: 'Participant', exact: true }).waitFor();
    await details.getByText('External actor: test-client', { exact: true }).waitFor();
    assert.equal(await tree.getByRole('treeitem', { selected: true }).count(), 0);
    const message = sequence.getByRole('button', { name: 'Message Approve · receipt observed', exact: true });
    await message.focus();
    await message.press('Enter');
    await details.getByText('Receipt: Observed', { exact: true }).waitFor();
    assert.equal(await message.getAttribute('aria-pressed'), 'true');
    assert.equal(await root.getAttribute('aria-selected'), 'true');
    assert.equal(JSON.parse(await eventData.innerText()).Total, 125);
    await details.getByRole('button', { name: 'Execution details', exact: true }).click();
    assert.equal(await rootBar.getAttribute('aria-pressed'), 'true');
    await root.getByRole('button', { name: new RegExp(`^StateMachine · RetailReview · ${instance} ·.*Parent not available`) }).first().press('ArrowDown');
    await tree.getByRole('treeitem', { name: 'event', exact: true, selected: true }).first().waitFor();
    await details.getByRole('heading', { name: 'event', exact: true }).waitFor();
    await page.keyboard.press('ArrowUp');
    await eventData.waitFor();
    await sequence.waitFor();
    await page.keyboard.press('ArrowDown');
    await page.getByRole('region', { name: 'Trace details' }).getByRole('heading', { name: 'event', exact: true }).waitFor();
    const eventBranch = tree.getByRole('treeitem', { name: 'event', exact: true }).first();
    await eventBranch.getByRole('treeitem', { name: 'state.entry', exact: true }).first().waitFor();
    const entryBranch = eventBranch.getByRole('treeitem', { name: 'state.entry', exact: true }).first();
    await entryBranch.getByRole('treeitem', { name: 'state.entry.action', exact: true }).first().waitFor();
    await eventBranch.getByRole('button', { name: 'Collapse event', exact: true }).first().click();
    await eventBranch.getByRole('treeitem', { name: 'state.entry', exact: true }).first().waitFor({ state: 'hidden' });
    const later = randomUUID();
    assert.ok((await page.request.post(`${backend}/stateflows-dashboard/stateMachines/RetailReview/${later}/approve`, {
      headers: { authorization: `Bearer ${token}`, 'x-stateflows-dashboard-trace-id': trace },
      data: { event: { total: 125 } }
    })).ok());
    await tree.getByRole('treeitem', { name: new RegExp(`^StateMachine · RetailReview · ${later} ·`) }).waitFor();
    await eventBranch.getByRole('button', { name: 'Expand event', exact: true }).first().click();
    await tree.getByRole('treeitem', { name: /^Activity · ReviewAudit ·/ }).first()
      .locator('[data-part="branch-control"]').first().click();
    await sequence.waitFor();
    await tree.getByRole('treeitem', { name: 'state.entry', exact: true }).first()
      .locator('[data-part="branch-control"]').first().click();
    await page.getByRole('region', { name: 'Trace details' }).getByRole('heading', { name: 'state.entry' }).waitFor();
    await page.getByRole('button', { name: 'Pause collection' }).click();
    page.once('dialog', dialog => dialog.accept());
    await page.getByRole('button', { name: 'Clear', exact: true }).click();
    await page.getByText('No matching traces have been collected.', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Resume collection' }).waitFor();
  } finally {
    await page.request.post(`${backend}/stateflows/inspection/api/v1/traces/pause`, { headers: { authorization: `Bearer ${token}` } });
    await browser.close();
  }
});

test('sequence activations reveal nested executions and keep incomplete and unreceived observations inspectable', { timeout: 45000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token);
  const traceId = randomUUID();
  const instance = randomUUID();
  const behavior = { behaviorClass: { type: 'StateMachine', name: 'RetailReview' }, instance };
  const observation = (entryId, kind, time, extra = {}) => ({
    traceId, entryId, kind, timestamp: new Date(Date.UTC(2026, 0, 1, 0, 0, 0, time)).toISOString(), ...extra
  });
  const entries = [
    observation('root', 'execution.start', 0, { attemptId: 'root', spanId: 'root', behavior, version: 1, name: 'RootEvent', actor: 'client' }),
    observation('event', 'operation', 5, { attemptId: 'root', spanId: 'event', parentSpanId: 'root', name: 'event' }),
    observation('child', 'execution.start', 10, { attemptId: 'child', spanId: 'child', parentSpanId: 'event', behavior, version: 1, sender: behavior, name: 'ChildEvent' }),
    observation('child-end', 'execution.end', 20, { attemptId: 'child', outcome: 'Consumed' }),
    observation('open', 'execution.start', 25, { attemptId: 'open', spanId: 'open', behavior, version: 1, name: 'OpenEvent' }),
    observation('root-end', 'execution.end', 30, { attemptId: 'root', outcome: 'Consumed' }),
    observation('unreceived', 'dispatch', 40, { behavior: { ...behavior, instance: 'unobserved' }, sender: behavior, name: 'UnreceivedEvent' })
  ];
  const snapshot = { enabled: false, evicted: 0, failures: 0, entries, traces: [{
    traceId, lastObserved: entries.at(-1).timestamp, executions: 3, behaviors: [behavior],
    firstExecution: { behavior, eventName: 'RootEvent' }
  }] };
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  try {
    page.setDefaultTimeout(12000);
    await page.route('**/stateflows/inspection/api/v1/traces/**', route =>
      route.request().method() === 'GET' && new URL(route.request().url()).pathname.endsWith('/traces/')
        ? route.fulfill({ json: snapshot }) : route.continue());
    await page.goto(`${host}/stateflows/inspection/#view=traces&trace=${traceId}`);
    await page.getByLabel('Dashboard access token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    const sequence = page.getByRole('group', { name: 'Observed communication sequence', exact: true });
    const tree = page.getByRole('tree', { name: 'Trace hierarchy' });
    const details = page.getByRole('region', { name: 'Trace details' });
    await sequence.waitFor();
    assert.equal(await sequence.locator('[data-sequence-kind="execution"]').count(), 3);
    const root = tree.getByRole('treeitem', { name: /RootEvent/ });
    const child = tree.getByRole('treeitem', { name: /ChildEvent/ });
    await tree.getByRole('button', { name: 'Collapse event', exact: true }).click();
    await child.waitFor({ state: 'hidden' });
    await root.locator('[data-part="branch-control"]').first().click();
    const childBar = sequence.getByRole('button', { name: /^Execution ChildEvent ·/ });
    const rootBar = sequence.getByRole('button', { name: /^Execution RootEvent ·/ });
    assert.ok(Number(await childBar.locator('rect').getAttribute('x')) > Number(await rootBar.locator('rect').getAttribute('x')));
    await childBar.focus();
    await childBar.press('Enter');
    await child.waitFor();
    assert.equal(await child.getAttribute('aria-selected'), 'true');
    assert.equal(await childBar.getAttribute('aria-pressed'), 'true');
    await details.getByRole('heading', { name: 'ChildEvent', exact: true }).waitFor();
    await details.getByText('Duration: 10.00 ms', { exact: true }).waitFor();
    const unreceived = sequence.getByRole('button', { name: 'Message UnreceivedEvent · receipt not observed', exact: true });
    await unreceived.locator('text').click();
    await details.getByText('Receipt: Not observed', { exact: true }).waitFor();
    assert.equal(await tree.getByRole('treeitem', { selected: true }).count(), 0);
    assert.equal(await details.getByRole('button', { name: 'Execution details', exact: true }).count(), 0);
    await sequence.getByRole('button', { name: `Participant StateMachine · RetailReview · ${instance}`, exact: true }).click();
    await details.getByText(`Instance: ${instance}`, { exact: true }).waitFor();
    await details.getByText('Executions: 3', { exact: true }).waitFor();
    const open = sequence.getByRole('button', { name: /^Execution OpenEvent ·/ });
    assert.equal(await open.getAttribute('data-status'), 'incomplete');
    await open.locator('rect').click({ position: { x: 4, y: 35 } });
    await details.getByText('Outcome: End not observed (running or incomplete)', { exact: true }).waitFor();
    assert.equal(await open.getAttribute('aria-pressed'), 'true');
  } finally {
    await browser.close();
  }
});

test('behavioral groups preserve boundary messages and keep the horizontal scrollbar at the visible pane bottom', { timeout: 60000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const backend = process.env.INSPECTION_TEST_BACKEND_URL ?? host;
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token);
  const traceId = randomUUID(), instance = randomUUID();
  const owner = { behaviorClass: { type: 'StateMachine', name: 'RetailReview' }, instance };
  const child = { behaviorClass: { type: 'Action', name: 'OwnedChild' }, instance: 'child-one' };
  const outside = { behaviorClass: { type: 'Action', name: 'Independent' }, instance: 'outside' };
  const observation = (entryId, kind, time, extra = {}) => ({
    traceId, entryId, kind, timestamp: new Date(Date.UTC(2026, 0, 1, 0, 0, 0, time)).toISOString(), ...extra
  });
  const entries = [
    observation('root', 'execution.start', 0, { attemptId: 'root', spanId: 'root', behavior: owner, version: 1, name: 'RootEvent', actor: 'client' }),
    observation('root-operation', 'operation', 1, { attemptId: 'root', spanId: 'root-operation', parentSpanId: 'root', behavior: owner, version: 1, name: 'event' }),
    observation('child', 'execution.start', 10, { attemptId: 'child', parentSpanId: 'root-operation', behavior: child, ownerId: owner, parentId: owner, sender: owner, name: 'InternalEvent' }),
    observation('child-end', 'execution.end', 11, { attemptId: 'child', outcome: 'Consumed' }),
    ...Array.from({ length: 20 }, (_, index) => observation(`internal-${index}`, 'dispatch', 15 + index,
      { behavior: child, sender: owner, name: `InternalMessage${index}` })),
    observation('outbound', 'dispatch', 50, { behavior: outside, sender: child, name: 'OutboundEvent' }),
    observation('inbound', 'execution.start', 60, { attemptId: 'inbound', behavior: child, ownerId: owner, parentId: owner, sender: outside, name: 'InboundEvent' }),
    observation('inbound-end', 'execution.end', 70, { attemptId: 'inbound', outcome: 'Consumed' }),
    observation('root-end', 'execution.end', 80, { attemptId: 'root', outcome: 'Consumed' })
  ];
  const snapshot = { enabled: false, evicted: 0, failures: 0, entries, traces: [{
    traceId, lastObserved: entries.at(-1).timestamp, executions: 3, behaviors: [owner, child, outside],
    firstExecution: { behavior: owner, eventName: 'RootEvent' }
  }] };
  const browser = await chromium.launch({
    executablePath: process.env.INSPECTION_CHROMIUM, ignoreDefaultArgs: ['--hide-scrollbars']
  });
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  const headers = { authorization: `Bearer ${token}` };
  try {
    page.setDefaultTimeout(15000);
    await page.route('**/stateflows/inspection/api/v1/traces/**', route =>
      route.request().method() === 'GET' && new URL(route.request().url()).pathname.endsWith('/traces/')
        ? route.fulfill({ json: snapshot }) : route.continue());
    await page.goto(`${host}/stateflows/inspection/#view=traces&trace=${traceId}`);
    await page.getByLabel('Dashboard access token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    const sequence = page.getByRole('group', { name: 'Observed communication sequence', exact: true });
    const viewport = page.getByRole('region', { name: 'Sequence diagram viewport', exact: true });
    const details = page.getByRole('region', { name: 'Trace details', exact: true });
    const geometry = () => viewport.evaluate(element => ({
      bottom: element.getBoundingClientRect().bottom, height: element.clientHeight,
      viewportHeight: innerHeight, scrollHeight: element.scrollHeight,
      scrollWidth: element.scrollWidth, width: element.clientWidth,
      horizontalScrollbar: element.offsetHeight - element.clientHeight,
      scrollbarWidth: getComputedStyle(element).scrollbarWidth,
      overflowX: getComputedStyle(element).overflowX
    }));
    await sequence.waitFor();
    const before = await geometry();
    assert.ok(before.scrollHeight > before.height && before.scrollWidth > before.width);
    assert.equal(before.overflowX, 'scroll');
    assert.ok(before.horizontalScrollbar >= 12, JSON.stringify(before));
    assert.ok(before.bottom <= before.viewportHeight && before.height > 100);
    await viewport.evaluate(element => { element.scrollTop = element.scrollHeight; element.scrollLeft = element.scrollWidth; });
    assert.equal((await geometry()).bottom, before.bottom);
    assert.ok(await viewport.evaluate(element => element.scrollLeft > 0 && element.scrollTop > 0));
    const groupLabel = `StateMachine · RetailReview · ${instance}`;
    const collapse = sequence.getByRole('button', { name: `Collapse behavioral group ${groupLabel}`, exact: true });
    await collapse.click();
    const expand = sequence.getByRole('button', { name: `Expand behavioral group ${groupLabel}`, exact: true });
    assert.equal(await expand.getAttribute('aria-expanded'), 'false');
    await sequence.locator('foreignObject').getByText('2 behaviors · 21 internal messages hidden', { exact: true }).waitFor();
    assert.equal(await sequence.getByRole('button', { name: /^Message Internal/ }).count(), 0);
    assert.equal(await sequence.getByRole('button', { name: /^Execution InternalEvent/ }).count(), 0);
    const outbound = sequence.getByRole('button', { name: 'Message OutboundEvent · receipt not observed', exact: true });
    await outbound.locator('text').click();
    await details.getByText('From: Action · OwnedChild · child-one', { exact: true }).waitFor();
    await details.getByText('To: Action · Independent · outside', { exact: true }).waitFor();
    const inbound = sequence.getByRole('button', { name: 'Message InboundEvent · receipt observed', exact: true });
    await inbound.focus();
    await inbound.press('Enter');
    await details.getByText('To: Action · OwnedChild · child-one', { exact: true }).waitFor();
    assert.equal(await expand.getAttribute('aria-expanded'), 'false');
    const lateChild = { ...child, instance: 'child-two' };
    entries.push(
      observation('late', 'execution.start', 90, { attemptId: 'late', behavior: lateChild, ownerId: owner, parentId: owner, sender: owner, name: 'LateInternal' }),
      observation('late-outbound', 'dispatch', 95, { behavior: outside, sender: lateChild, name: 'LateOutbound' }));
    snapshot.traces[0].executions++;
    assert.ok((await page.request.post(`${backend}/stateflows/inspection/api/v1/traces/resume`, { headers })).ok());
    await sequence.locator('foreignObject').getByText('3 behaviors · 22 internal messages hidden', { exact: true }).waitFor();
    await sequence.getByRole('button', { name: 'Message LateOutbound · receipt not observed', exact: true }).waitFor();
    assert.equal(await expand.getAttribute('aria-expanded'), 'false');
    assert.equal(await inbound.getAttribute('aria-pressed'), 'true');
    const tree = page.getByRole('tree', { name: 'Trace hierarchy', exact: true });
    await tree.getByRole('button', { name: 'event', exact: true }).click();
    await page.getByRole('region', { name: 'Trace diagram', exact: true }).getByRole('heading', { name: 'RetailReview v1', exact: true }).waitFor();
    await tree.getByRole('treeitem', { name: /RootEvent/ }).locator('[data-part="branch-control"]').first().click();
    assert.equal(await expand.getAttribute('aria-expanded'), 'false');
    await expand.focus();
    await expand.press(' ');
    await sequence.getByRole('button', { name: 'Participant Action · OwnedChild · child-two', exact: true }).waitFor();
    await sequence.getByRole('button', { name: `Behavioral group ${groupLabel}`, exact: true }).click();
    await details.getByRole('heading', { name: 'Behavioral group', exact: true }).waitFor();
    await details.getByText('Behaviors: 3', { exact: true }).waitFor();
    await sequence.getByRole('button', { name: `Collapse behavioral group ${groupLabel}`, exact: true }).click();
    await tree.getByRole('treeitem', { name: /InternalEvent/ }).click();
    await sequence.getByRole('button', { name: /^Execution InternalEvent ·/ }).waitFor();
    assert.equal(await sequence.getByRole('button', { name: `Collapse behavioral group ${groupLabel}`, exact: true }).getAttribute('aria-expanded'), 'true');
    await sequence.getByRole('button', { name: `Collapse behavioral group ${groupLabel}`, exact: true }).click();
    await details.getByRole('heading', { name: 'Behavioral group', exact: true }).waitFor();
    assert.equal(await tree.getByRole('treeitem', { selected: true }).count(), 0);
    for (const size of [{ width: 2600, height: 900 }, { width: 1100, height: 600 }, { width: 390, height: 844 }]) {
      await page.setViewportSize(size);
      const current = await geometry();
      assert.equal(current.overflowX, 'scroll');
      assert.ok(current.bottom <= current.viewportHeight && current.height > 0);
      assert.ok(current.horizontalScrollbar >= 12);
      if (size.width === 2600) assert.ok(current.scrollWidth <= current.width);
    }
  } finally {
    await page.request.post(`${backend}/stateflows/inspection/api/v1/traces/pause`, { headers });
    await browser.close();
  }
});

test('the dashboard reconnects on refresh and forgets a rejected session token', { timeout: 45000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token, 'Use the token from the running Dashboard example.');
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(12000);
    const input = page.getByLabel('Dashboard access token');
    const catalog = page.getByRole('heading', { name: 'Registered behaviors' });
    await page.goto(`${host}/stateflows/inspection/`);
    await input.fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('link', { name: /Behaviors/ }).click();
    await catalog.waitFor();
    const header = page.getByRole('banner');
    const palette = () => page.locator('html').evaluate(root => getComputedStyle(root).getPropertyValue('--color-primary-500'));
    const initialPalette = await palette();
    assert.equal(await page.locator('html').evaluate(root => getComputedStyle(root).backgroundColor), 'rgb(36, 36, 36)');
    await header.getByRole('button', { name: 'Theme: Stateflows' }).press('Enter');
    const themes = page.getByRole('menu', { name: 'Skeleton themes' });
    await themes.getByRole('menuitemradio', { name: 'Stateflows', checked: true }).waitFor();
    await themes.getByRole('menuitemradio', { name: 'Dracula' }).click();
    await header.getByRole('button', { name: 'Theme: Dracula' }).waitFor();
    assert.notEqual(await palette(), initialPalette);
    await page.reload();
    await catalog.waitFor();
    await header.getByRole('button', { name: 'Theme: Dracula' }).waitFor();
    assert.equal(await page.locator('html').getAttribute('data-theme'), 'dracula');
    assert.equal(await input.count(), 0);

    const authHeaders = [];
    await page.route('**/api/v1/definitions', route => {
      authHeaders.push('authorization' in route.request().headers());
      return route.fulfill({ status: 401 });
    });
    await page.reload();
    await input.waitFor();
    assert.equal(await input.inputValue(), '');
    await page.reload();
    await input.waitFor();
    assert.deepEqual(authHeaders, [true, false]);
  } finally {
    await browser.close();
  }
});

test('the instance picker opens existing and new IDs, and Scalar keeps the selected scope', { timeout: 90000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token);
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    page.setDefaultTimeout(15000);
    const existing = randomUUID();
    const candidate = randomUUID();
    const headers = { authorization: `Bearer ${token}` };
    const backend = process.env.INSPECTION_TEST_BACKEND_URL ?? host;
    const behavior = '/stateflows-dashboard/stateMachines/WholesaleReview';
    const seedUrl = `${backend}${behavior}/${existing}/initialize`;
    assert.equal((await page.request.post(seedUrl, { data: {} })).status(), 401);
    const seeded = await page.request.post(seedUrl, { headers: { ...headers, 'x-stateflows-behavior-version': '1' }, data: {} });
    assert.ok(seeded.ok());
    await page.goto(`${host}/stateflows/inspection/index.html#type=StateMachine&name=WholesaleReview&version=1&tab=instances`);
    const fieldStyle = field => field.evaluate(element => {
      const { borderTop, fontSize, outline, outlineOffset } = getComputedStyle(element);
      return { borderTop, fontSize, outline, outlineOffset };
    });
    const accessToken = page.getByLabel('Dashboard access token');
    const idleStyle = await fieldStyle(accessToken);
    await accessToken.fill(token);
    const focusedStyle = await fieldStyle(accessToken);
    assert.notEqual(focusedStyle.borderTop, idleStyle.borderTop);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('link', { name: existing, exact: true }).waitFor();
    await page.getByRole('button', { name: 'Show instances' }).click();
    await page.getByRole('option', { name: existing, exact: true }).click();
    await page.getByRole('heading', { name: existing, exact: true }).waitFor();
    assert.doesNotMatch(await page.getByRole('navigation', { name: 'Breadcrumb', exact: true }).innerText(), new RegExp(existing));
    const diagram = page.getByRole('region', { name: 'Diagram', exact: true });
    const diagramBadge = diagram.locator('[data-status="active"]').filter({ hasText: 'Legacy review' })
      .locator('[data-observation-badge]');
    const treeBadge = page.getByRole('treeitem', { name: 'Legacy review', exact: true })
      .locator('[data-observation-badge]');
    await diagramBadge.waitFor();
    await treeBadge.waitFor();
    assert.equal(await treeBadge.innerText(), 'active');
    assert.equal(await treeBadge.innerText(), await diagramBadge.innerText());

    const picker = page.getByRole('combobox', { name: 'Instance ID' });
    assert.deepEqual(await fieldStyle(picker), idleStyle);
    await picker.fill(candidate);
    assert.deepEqual(await fieldStyle(picker), focusedStyle);
    await page.getByRole('option', { name: `Open "${candidate}"`, exact: true }).waitFor();
    await picker.press('Enter');
    await page.getByRole('heading', { name: candidate, exact: true }).waitFor();
    assert.equal(await picker.inputValue(), candidate);
    await treeBadge.waitFor({ state: 'hidden' });
    const statusUrl = `${host}/stateflows/inspection/api/v1/status?type=StateMachine&name=WholesaleReview&version=1&instance=${candidate}`;
    assert.equal((await page.request.get(statusUrl, { headers })).status(), 404);
    const entry = diagram.getByRole('button', { name: 'Add breakpoint Legacy review state.entry', exact: true });
    await entry.click();
    await page.getByText('1 breakpoint armed.', { exact: true }).waitFor();
    assert.equal((await page.request.get(statusUrl, { headers })).status(), 404);
    await page.getByRole('button', { name: 'Detach', exact: true }).click();
    const hash = new URL(page.url()).hash;
    await page.getByRole('button', { name: 'API client', exact: true }).click();
    const panel = page.getByRole('dialog', { name: /API client.*WholesaleReview v1/ });
    const endpoints = panel.getByRole('navigation', { name: 'API endpoints', exact: true });
    await endpoints.waitFor({ timeout: 45000 });
    const panelHeader = panel.locator('[data-part="header"]');
    const close = panelHeader.getByRole('button', { name: 'Close API client', exact: true });
    const toggle = panelHeader.getByRole('button', { name: 'Hide sidebar', exact: true });
    const endpointSearch = panelHeader.getByRole('button', { name: 'Search endpoints', exact: true });
    const title = panelHeader.locator('[data-part="title"]');
    await toggle.waitFor();
    const [toggleBox, searchBox, titleBox, closeBox] = await Promise.all([
      toggle.boundingBox(), endpointSearch.boundingBox(), title.boundingBox(), close.boundingBox()
    ]);
    assert.ok(toggleBox.x < searchBox.x && searchBox.x < titleBox.x && titleBox.x < closeBox.x);
    assert.deepEqual([toggleBox.width, toggleBox.height, toggleBox.y], [closeBox.width, closeBox.height, closeBox.y]);
    assert.deepEqual([searchBox.width, searchBox.height, searchBox.y], [closeBox.width, closeBox.height, closeBox.y]);
    const background = button => button.evaluate(element => getComputedStyle(element).backgroundColor);
    assert.equal(await background(toggle), await background(close));
    assert.equal(await close.innerText(), '');
    assert.equal(await close.locator('svg').count(), 1);
    assert.equal(await panel.getByRole('button', { name: 'Close Client', exact: true }).count(), 0);
    assert.doesNotMatch(await endpoints.innerText(), /RetailReview|ReleaseCoordination|\bApprove\b|\/stateflows-dashboard\//);
    assert.equal(new URL(page.url()).hash, hash);
    assert.equal(await endpoints.getByRole('button', { name: 'Search', exact: true }).count(), 0);
    const treeTop = await endpoints.locator('.scalar-sidebar-items').first().boundingBox();
    assert.equal(treeTop.y - (await endpoints.boundingBox()).y, 6);
    const searchInput = endpoints.getByPlaceholder(/Search/);
    const group = expanded => endpoints.getByRole('button', { expanded })
      .filter({ hasText: /Wholesale\s*Review/i });
    await group(true).click();
    await group(false).click();
    await group(true).waitFor();
    assert.equal(await searchInput.count(), 0);
    assert.equal(await endpointSearch.getAttribute('aria-expanded'), 'false');
    await endpointSearch.click();
    const searchTop = await endpoints.locator('label').filter({ has: page.getByPlaceholder(/Search/) }).boundingBox();
    assert.equal(searchTop.y - (await endpoints.boundingBox()).y, 6);
    await group(true).click();
    await group(false).waitFor();
    assert.ok(await searchInput.isVisible());
    await group(false).press('Enter');
    await group(true).waitFor();
    assert.ok(await searchInput.isVisible());
    assert.equal(await endpointSearch.getAttribute('aria-expanded'), 'true');
    await searchInput.fill('initialize');
    await endpoints.getByText('Initialize', { exact: true }).click();
    await searchInput.waitFor({ state: 'hidden' });
    const scalarColors = await panel.locator('.scalar-app').first().evaluate(element => {
      const style = getComputedStyle(element);
      return [
        ['--scalar-background-1', '--color-surface-950'],
        ['--scalar-border-color', '--color-surface-800'],
        ['--scalar-sidebar-item-active-background', '--sfv-selection'],
        ['--scalar-button-1', '--color-primary-500']
      ].map(([scalar, skeleton]) => style.getPropertyValue(scalar).trim() === style.getPropertyValue(skeleton).trim());
    });
    assert.deepEqual(scalarColors, [true, true, true, true]);
    const address = panel.locator('[data-addressbar-part="url"]');
    assert.deepEqual(await address.evaluate(element => {
      const path = element.querySelector('span.whitespace-nowrap');
      return {
        overflow: getComputedStyle(element).overflowX,
        truncation: getComputedStyle(path).textOverflow,
        serverVisible: element.querySelector('button.scalar-button')?.getClientRects().length > 0
      };
    }), { overflow: 'hidden', truncation: 'ellipsis', serverVisible: false });
    const activeEndpoint = endpoints.locator('[aria-current="page"]');
    assert.equal(await background(activeEndpoint), 'rgb(19, 138, 189)');
    const grip = panel.locator('[data-part="resize-trigger"][data-axis="se"]');
    const dragResize = async (dx, dy) => {
      const { x, y, width, height } = await grip.boundingBox();
      await page.mouse.move(x + width / 2, y + height / 2);
      await page.mouse.down();
      await page.mouse.move(x + width / 2 + dx, y + height / 2 + dy, { steps: 5 });
      await page.mouse.up();
    };
    await dragResize(-600, -550);
    assert.equal(await panel.evaluate(element => element.offsetWidth), 500);
    assert.equal(await panel.evaluate(element => element.offsetHeight), 300);
    await dragResize(100, 70);
    assert.ok(await panel.evaluate(element => element.offsetWidth > 500 && element.offsetHeight > 300));
    const beforeMove = await panel.boundingBox();
    const dragHandle = panelHeader.locator('[data-part="drag-trigger"]');
    const handle = await dragHandle.boundingBox();
    await page.mouse.move(handle.x + handle.width / 2, handle.y + handle.height / 2);
    await page.mouse.down();
    await page.mouse.move(handle.x + handle.width / 2 + 60, handle.y + handle.height / 2 + 45, { steps: 5 });
    await page.mouse.up();
    const movedBounds = await panel.boundingBox();
    assert.ok(movedBounds.x > beforeMove.x && movedBounds.y > beforeMove.y);
    await dragResize(500, 350);
    const savedBounds = await panel.boundingBox();
    const send = panel.getByRole('button', { name: /^Send (POST|request)/i }).filter({ visible: true }).first();
    assert.equal(await background(send), 'rgb(0, 137, 191)');
    const sent = () => page.waitForResponse(response => response.request().method() === 'POST' &&
      new URL(response.url()).pathname === `${behavior}/${candidate}/initialize`);
    const authenticated = sent();
    await send.click();
    const response = await authenticated;
    assert.ok(response.ok());
    assert.ok(response.request().headers().authorization === `Bearer ${token}`, 'Scalar should reuse the active dashboard credential.');
    assert.equal(response.request().headers()['x-stateflows-behavior-version'], '1');
    await diagramBadge.waitFor();
    await treeBadge.waitFor();
    await close.click();
    await panel.waitFor({ state: 'hidden' });
    await page.getByRole('button', { name: 'API clients (1)', exact: true }).click();
    assert.deepEqual(await panel.boundingBox(), savedBounds);
    assert.equal(new URL(page.url()).hash, hash);
    await panelHeader.getByRole('button', { name: 'Hide sidebar', exact: true }).click();
    await endpoints.waitFor({ state: 'hidden' });
    await endpointSearch.waitFor({ state: 'hidden' });
    await panel.getByRole('tab', { name: 'Auth', exact: true }).click();
    assert.equal(await panel.getByPlaceholder('Token', { exact: true }).inputValue(), '');
    await panelHeader.getByRole('button', { name: 'Show sidebar', exact: true }).click();
    await endpoints.waitFor();
    await endpointSearch.click();
    const searchField = endpoints.getByPlaceholder(/Search/);
    await searchField.and(page.locator(':focus')).waitFor();
    await endpointSearch.click();
    await searchField.waitFor({ state: 'hidden' });
    await close.click();
    await panel.waitFor({ state: 'hidden' });
    await page.goBack();
    await page.getByRole('heading', { name: existing, exact: true }).waitFor();
    await page.reload();
    await page.getByRole('button', { name: 'API client', exact: true }).click();
    await panel.waitFor();
    assert.deepEqual(await panel.boundingBox(), savedBounds);
  } finally {
    await browser.close();
  }
});

test('the catalog opens both visualizer showcases and renders their UML elements', { timeout: 45000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token, 'Use the token from the running Dashboard example.');
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(12000);
    await page.goto(`${host}/stateflows/inspection/index.html`);
    await page.getByLabel('Dashboard access token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('link', { name: /Behaviors/ }).click();
    const diagram = page.getByRole('region', { name: 'Diagram', exact: true });
    const catalog = page.getByRole('table', { name: 'Root behaviors' });
    const searchStyle = search => search.evaluate(input => {
      const { borderTop, fontSize } = getComputedStyle(input);
      const icon = input.parentElement.querySelector('.search-input-icon');
      return { borderTop, fontSize, hasIcon: icon?.getBoundingClientRect().width > 0 };
    });
    const catalogSearchStyle = await searchStyle(page.getByRole('searchbox', { name: 'Filter behaviors' }));
    const release = catalog.getByRole('link', { name: /ReleaseCoordination/ });
    const linkStyle = () => release.evaluate(link => {
      const { color, textDecorationLine } = getComputedStyle(link);
      return [color, textDecorationLine];
    });
    assert.deepEqual(await linkStyle(), ['rgb(255, 255, 255)', 'none']);
    await release.hover();
    assert.deepEqual(await linkStyle(), ['rgb(237, 191, 0)', 'none']);
    await release.click();
    const structurePane = page.getByRole('region', { name: 'Structure', exact: true });
    const structureSearch = structurePane.getByRole('searchbox', { name: 'Search structure' });
    const paneStyle = await structurePane.evaluate(pane => ({
      borderTop: getComputedStyle(pane).borderTop,
      fontSize: getComputedStyle(pane.querySelector('h2')).fontSize
    }));
    assert.deepEqual(catalogSearchStyle, { ...paneStyle, hasIcon: true });
    assert.deepEqual(await searchStyle(structureSearch), catalogSearchStyle);
    await structureSearch.focus();
    assert.equal((await searchStyle(structureSearch)).borderTop, '1px solid rgb(77, 77, 77)');
    assert.deepEqual(await structureSearch.evaluate(input => {
      const { outline, outlineOffset } = getComputedStyle(input);
      return [outline, outlineOffset];
    }), ['rgb(77, 77, 77) solid 1px', '-1px']);
    await structureSearch.fill('Parallel');
    const treeRows = structurePane.getByRole('tree').locator('[data-part="item"], [data-part="branch-control"]')
      .filter({ visible: true });
    const focused = page.locator(':focus');
    const activeTreeRow = structurePane.locator('[data-search-active]');
    await structureSearch.press('ArrowDown');
    await treeRows.first().and(activeTreeRow).waitFor();
    await structureSearch.and(focused).waitFor();
    await page.keyboard.press('ArrowDown');
    await treeRows.nth(1).and(activeTreeRow).waitFor();
    await page.keyboard.type(' checks');
    assert.equal(await structureSearch.inputValue(), 'Parallel checks');
    await activeTreeRow.waitFor({ state: 'detached' });
    await structureSearch.press('ArrowUp');
    await treeRows.last().and(activeTreeRow).waitFor();
    assert.match(await activeTreeRow.textContent(), /Parallel checks/);
    assert.equal(await structureSearch.getAttribute('aria-activedescendant'), await activeTreeRow.getAttribute('id'));
    assert.equal(await activeTreeRow.getAttribute('data-selected'), null);
    await page.keyboard.press('Enter');
    await activeTreeRow.and(structurePane.locator('[data-selected]')).waitFor();
    await diagram.locator('[data-kind="OrthogonalState"].selected').waitFor();
    await structureSearch.and(focused).waitFor();
    await structureSearch.fill('no matching states');
    await structurePane.getByText('No matching structure elements.', { exact: true }).waitFor();
    await structureSearch.press('ArrowDown');
    await structureSearch.and(focused).waitFor();
    await structureSearch.clear();
    await diagram.locator('.svelte-flow__pane').dispatchEvent('click');
    await diagram.locator('[data-kind="OrthogonalState"].selected').waitFor({ state: 'detached' });
    const switcher = page.getByRole('radiogroup', { name: 'Version workspace' });
    const indicator = switcher.locator('[data-part="indicator"]');
    assert.equal(await indicator.evaluate(element => getComputedStyle(element).backgroundColor), 'rgb(19, 138, 189)');
    const instances = switcher.locator('[data-part="item-text"]').filter({ hasText: /^Instances$/ });
    const preparation = page.locator('[data-scope="tree-view"][data-part="branch-control"]').filter({
      has: page.getByText('Preparing release', { exact: true })
    });
    await preparation.hover();
    const treeHover = await preparation.evaluate(item => getComputedStyle(item).backgroundColor);
    assert.notEqual(treeHover, 'rgba(0, 0, 0, 0)');
    await instances.hover();
    assert.deepEqual(await instances.evaluate(text => [
      getComputedStyle(text.closest('[data-part="item"]')).backgroundColor,
      getComputedStyle(text).color
    ]), [treeHover, 'rgb(255, 255, 255)']);
    for (const kind of ['InitialCompositeState', 'OrthogonalState', 'Fork', 'Join', 'History', 'FinalState']) {
      await diagram.locator(`[data-kind="${kind}"]`).first().waitFor();
    }
    const simpleFill = await diagram.locator('[data-kind="State"]:not(.diagram-container)').first()
      .evaluate(state => getComputedStyle(state).backgroundColor);
    const orthogonal = diagram.locator('[data-kind="OrthogonalState"]');
    const regionDivider = await orthogonal.evaluate(state => {
      const viewport = state.closest('.svelte-flow__viewport');
      const scale = new DOMMatrixReadOnly(getComputedStyle(viewport).transform).d;
      const bounds = state.getBoundingClientRect();
      const regions = [...viewport.querySelectorAll('[data-kind="Region"]')].map(region => region.getBoundingClientRect());
      const firstTop = Math.min(...regions.filter(region =>
        region.top > bounds.top && region.bottom <= bounds.bottom &&
        region.left >= bounds.left && region.right <= bounds.right).map(region => region.top));
      return Math.round((firstTop - bounds.top) / scale);
    });
    for (const kind of ['InitialCompositeState', 'OrthogonalState']) {
      const { fill, gradient, origin, headingHeight } = await diagram.locator(`[data-kind="${kind}"]`).evaluate(state => {
        const { backgroundColor, backgroundImage, backgroundOrigin } = getComputedStyle(state);
        return { fill: backgroundColor, gradient: backgroundImage, origin: backgroundOrigin, headingHeight: getComputedStyle(state.querySelector('.heading')).height };
      });
      const stop = kind === 'OrthogonalState' ? `${regionDivider}px` : headingHeight;
      assert.equal(fill, 'rgb(36, 36, 36)');
      assert.equal(origin, kind === 'OrthogonalState' ? 'border-box' : 'padding-box');
      assert.equal(gradient, `linear-gradient(${simpleFill} ${stop}, rgba(0, 0, 0, 0) ${stop})`);
    }
    const composite = diagram.locator('[data-kind="InitialCompositeState"]');
    assert.deepEqual(await composite.evaluate(state => {
      const bounds = state.getBoundingClientRect();
      const wrapper = state.parentElement.getBoundingClientRect();
      return [getComputedStyle(state).maxWidth, bounds.width - wrapper.width, bounds.height - wrapper.height];
    }), ['none', 0, 0], 'The painted composite must cover its entire layout and click target.');
    const collapseOffset = () => composite.evaluate(state => {
      const bounds = state.getBoundingClientRect();
      const button = state.querySelector(':scope > :is(.operations, .substates) .collapse-toggle').getBoundingClientRect();
      return [button.top - bounds.top, bounds.right - button.right];
    });
    const unselectedOffset = await collapseOffset();
    await composite.locator(':scope > .heading > .label').click();
    await diagram.locator('[data-kind="InitialCompositeState"].selected').waitFor();
    assert.deepEqual(await collapseOffset(), unselectedOffset);
    assert.ok(await composite.evaluate(state => {
      const frame = getComputedStyle(state.parentElement, '::after');
      return frame.borderTopColor === 'rgb(19, 138, 189)' &&
        parseFloat(frame.borderTopWidth) > parseFloat(getComputedStyle(state).borderTopWidth);
    }));
    await orthogonal.locator(':scope > .heading > .label').click();
    await diagram.locator('[data-kind="OrthogonalState"].selected').waitFor();
    const selectedFill = await orthogonal.evaluate(state => {
      const { backgroundColor, backgroundImage, backgroundOrigin } = getComputedStyle(state);
      return { backgroundColor, backgroundImage, backgroundOrigin };
    });
    assert.equal(selectedFill.backgroundColor, 'rgb(19, 138, 189)');
    assert.equal(selectedFill.backgroundOrigin, 'border-box, border-box');
    assert.ok(selectedFill.backgroundImage.includes(
      `linear-gradient(rgba(0, 0, 0, 0) ${regionDivider}px, rgb(36, 36, 36) ${regionDivider}px)`));
    const regionBorderColors = () => diagram.locator('.uml.region').evaluateAll(regions =>
      regions.map(region => [region.classList.contains('region-separator'), getComputedStyle(region).borderTopColor]));
    const selectedBorders = await regionBorderColors();
    assert.ok(selectedBorders.some(([internal, color]) => !internal && color === 'rgb(19, 138, 189)'));
    assert.ok(selectedBorders.some(([internal, color]) => internal && color === 'rgb(102, 102, 102)'));
    const orthogonalSelection = diagram.locator('[data-kind="OrthogonalState"].selected');
    const rootCrumb = diagram.getByRole('navigation', { name: 'Structure path' })
      .locator('[aria-current="location"]').getByText('ReleaseCoordination', { exact: true });
    for (const deselect of [
      () => diagram.locator('.svelte-flow__pane').dispatchEvent('click'),
      () => orthogonal.locator('..').press('Escape')
    ]) {
      await orthogonal.locator(':scope > .heading > .label').click();
      await orthogonalSelection.waitFor();
      await deselect();
      await orthogonalSelection.waitFor({ state: 'detached' });
      await rootCrumb.waitFor();
      assert.ok((await regionBorderColors()).every(([, color]) => color === 'rgb(102, 102, 102)'));
    }
    const preparationSelection = page.locator('[data-part="branch-control"][data-selected]').getByText('Preparing release', { exact: true });
    const selectedComposite = diagram.locator('[data-kind="InitialCompositeState"].selected');
    for (const target of ['substates of Preparing release', 'Preparing release']) {
      await orthogonal.locator(':scope > .heading > .label').click();
      await diagram.locator('[data-kind="OrthogonalState"].selected').waitFor();
      await composite.getByRole('button', { name: `Collapse ${target}`, exact: true }).click();
      await orthogonal.waitFor({ state: 'detached' });
      await selectedComposite.waitFor();
      await preparationSelection.waitFor();
      await composite.getByRole('button', { name: `Expand ${target}`, exact: true }).press('Enter');
      await orthogonal.waitFor();
      await selectedComposite.waitFor();
      await preparationSelection.waitFor();
    }
    const internalTransition = diagram.locator('.edge-label').filter({ hasText: 'StartChecks' });
    const internalTransitionId = await internalTransition.getAttribute('data-edge-id');
    await diagram.locator(`.svelte-flow__edge[data-id="${internalTransitionId}"] .svelte-flow__edge-interaction`).dispatchEvent('click');
    await diagram.locator('.edge-label.selected').filter({ hasText: 'StartChecks' }).waitFor();
    await composite.getByRole('button', { name: 'Collapse Preparing release', exact: true }).click();
    await internalTransition.waitFor({ state: 'detached' });
    await selectedComposite.waitFor();
    await composite.getByRole('button', { name: 'Expand Preparing release', exact: true }).click();
    await internalTransition.waitFor();
    await diagram.locator('.shape > .heading > .label').filter({ hasText: /^Quality passed$/ }).click();
    const structurePath = diagram.getByRole('navigation', { name: 'Structure path' });
    const crumbs = structurePath.locator('li');
    const current = structurePath.locator('[aria-current="location"]');
    await current.getByText('Quality passed', { exact: true }).waitFor();
    await structurePath.evaluate(nav => { nav.style.width = '1000px'; });
    await crumbs.nth(1).waitFor();
    await crumbs.nth(2).waitFor();
    await structurePath.evaluate(nav => {
      const list = nav.querySelector('ol');
      const second = list.children[1].getBoundingClientRect().width;
      const width = Array.from(list.children).reduce((sum, item) => sum + item.getBoundingClientRect().width, 0);
      const gap = parseFloat(getComputedStyle(list).columnGap);
      nav.style.width = `${width + (list.children.length - 1) * gap + nav.clientWidth - list.clientWidth - second / 2}px`;
    });
    await crumbs.nth(1).waitFor({ state: 'hidden' });
    await crumbs.nth(2).waitFor();
    await structurePath.evaluate(nav => { nav.style.width = '200px'; });
    await crumbs.nth(2).waitFor({ state: 'hidden' });
    await crumbs.first().waitFor();
    await current.waitFor();
    assert.ok(await structurePath.evaluate(nav => {
      const row = nav.querySelector('ol');
      const visible = [...row.children].filter(item => getComputedStyle(item).visibility === 'visible');
      return visible.every(item => Math.abs(item.getBoundingClientRect().top - visible[0].getBoundingClientRect().top) < 1);
    }));
    await structurePath.evaluate(nav => { nav.style.width = '1000px'; });
    await crumbs.nth(1).waitFor();
    await crumbs.nth(2).waitFor();
    await structurePath.evaluate(nav => { nav.style.removeProperty('width'); });
    const selectMarker = async (kind, shape, clickTarget = shape) => {
      const marker = diagram.locator(`[data-kind="${kind}"]`);
      await marker.locator(`svg:first-of-type > ${clickTarget}`).click();
      await diagram.locator(`[data-kind="${kind}"].selected`).waitFor();
      const colors = await marker.locator(`svg:first-of-type > ${shape}`).evaluate(element => {
        const { fill, stroke } = getComputedStyle(element);
        return [fill, stroke];
      });
      await marker.locator('.selection-contour').waitFor({ state: 'hidden' });
      return colors;
    };
    const history = diagram.locator('[data-kind="History"]');
    const historyGlyph = history.locator('svg:first-of-type > text');
    assert.equal(await historyGlyph.evaluate(text => getComputedStyle(text).fill), 'rgb(102, 102, 102)');
    const blue = 'rgb(19, 138, 189)';
    assert.deepEqual(await selectMarker('History', 'circle', 'text'), [blue, blue]);
    assert.ok((await regionBorderColors()).every(([, color]) => color === 'rgb(102, 102, 102)'));
    assert.equal(await historyGlyph.evaluate(text => getComputedStyle(text).fill), 'rgb(8, 15, 19)');
    assert.deepEqual(await selectMarker('Fork', 'rect'), [blue, 'none']);
    assert.deepEqual(await selectMarker('Join', 'rect'), [blue, 'none']);
    await page.getByRole('link', { name: 'Behaviors', exact: true }).click();
    await catalog.getByRole('link', { name: /IncidentTriage/ }).click();
    for (const kind of ['Junction', 'Choice', 'FinalState']) {
      await diagram.locator(`[data-kind="${kind}"]`).waitFor();
    }
    assert.deepEqual(await selectMarker('Junction', 'circle'), [blue, blue]);
    assert.deepEqual(await selectMarker('Choice', 'path'), [blue, blue]);
    const finalState = diagram.locator('[data-kind="FinalState"]');
    const circleColors = () => finalState.locator('svg:first-of-type > circle').evaluateAll(circles =>
      circles.map(circle => {
        const { fill, stroke } = getComputedStyle(circle);
        return [fill, stroke];
      }));
    assert.deepEqual(await circleColors(), [['none', 'rgb(102, 102, 102)'], ['rgb(102, 102, 102)', 'rgb(102, 102, 102)']]);
    await page.getByRole('treeitem', { name: 'Resolved', exact: true }).click();
    await diagram.locator('[data-kind="FinalState"].selected').waitFor();
    assert.deepEqual(await circleColors(), [['none', 'rgb(19, 138, 189)'], ['rgb(19, 138, 189)', 'rgb(19, 138, 189)']]);
    await finalState.locator('.selection-contour').waitFor({ state: 'hidden' });
  } finally { await browser.close(); }
});

test('the browser navigates root definitions, synchronizes the tree and diagram, and steps an existing instance', { timeout: 55000 }, async () => {
  const host = process.env.INSPECTION_TEST_URL ?? 'http://127.0.0.1:5189';
  const token = process.env.Stateflows__Dashboard__AccessToken;
  assert.ok(token, 'Use the token from the running Dashboard example.');
  const browser = await chromium.launch({ executablePath: process.env.INSPECTION_CHROMIUM });
  try {
    const page = await browser.newPage({ viewport: { width: 1800, height: 1050 } });
    page.setDefaultTimeout(12000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    const button = name => page.getByRole('button', { name, exact: true });
    const tree = page.getByRole('tree', { name: 'Behavior structure' });
    const selectedNode = name => tree.getByRole('treeitem', { name, selected: true });
    const hasSelectionStyle = row => row.evaluate(element => {
      const style = getComputedStyle(element);
      const accent = style.getPropertyValue('--sfv-selection').trim();
      const color = document.createElement('span');
      color.style.color = accent;
      element.append(color);
      const borderColor = getComputedStyle(color).color;
      color.remove();
      return style.backgroundColor === borderColor && style.color !== borderColor &&
        style.boxShadow === 'none';
    });
    const header = page.getByRole('banner');
    const breadcrumbs = header.getByRole('navigation', { name: 'Breadcrumb', exact: true });
    const viewSwitcher = header.getByRole('radiogroup', { name: 'Version workspace' });
    const diagram = page.getByRole('region', { name: 'Diagram', exact: true });
    const structurePath = diagram.getByRole('navigation', { name: 'Structure path' });
    const currentCrumb = structurePath.locator('[aria-current="location"]');
    const separatorsAlign = path => path.locator('li').evaluateAll(crumbs => crumbs.length > 1 &&
      crumbs.every((crumb, index) => {
        const separators = crumb.querySelectorAll(':scope > svg[aria-hidden="true"]');
        if (index === 0) return separators.length === 0;
        if (separators.length !== 1 || !separators[0].nextElementSibling) return false;
        const separator = separators[0].getBoundingClientRect();
        const label = separators[0].nextElementSibling.getBoundingClientRect();
        return separator.right < label.left &&
          Math.abs(separator.top + separator.height / 2 - label.top - label.height / 2) < 1;
      }));
    const details = page.getByRole('region', { name: 'Selected element' });
    const instance = randomUUID();
    const send = async command => {
      const response = await fetch(`${host}/stateflows-dashboard/stateMachines/RetailReview/${instance}/${command}`, {
        method: 'POST', headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
        body: JSON.stringify(command === 'approve' ? { event: { total: 125 } } : {}), signal: AbortSignal.timeout(15000)
      });
      assert.equal(response.status, command === 'initialize' ? 201 : 200);
      return (await response.json()).statusText;
    };
    assert.equal(await send('initialize'), 'Initialized');
    await page.route('**/api/v1/definitions', async route => {
      const response = await route.fetch();
      if (!response.ok()) return route.fulfill({ response });
      const catalog = await response.json();
      for (const machine of catalog.machines) {
        if (machine.name !== 'WholesaleReview') continue;
        for (const state of machine.states) {
          if (state.behaviorType === 'Activity') state.behaviorImplementation = null;
        }
      }
      await route.fulfill({ response, json: catalog });
    });
    await page.route('**/api/v1/instances?*', route => {
      const query = new URL(route.request().url()).searchParams;
      if (query.get('name') !== 'WholesaleReview') return route.continue();
      if (query.get('version') === '1') return route.fulfill({ json: { coverage: 'available', instances: [] } });
      if (query.get('version') !== '2') return route.continue();
      const secondPage = query.get('offset') === '16';
      return route.fulfill({ json: {
        coverage: secondPage ? 'available' : 'partial',
        instances: [{ instance: secondPage ? 'second' : 'first', status: 'Initialized', observedAt: new Date().toISOString() }],
        unknown: secondPage ? 0 : 1,
        nextOffset: secondPage ? null : 16
      } });
    });
    await page.goto(`${host}/stateflows/inspection/`);
    await page.getByLabel('Dashboard access token').fill(token);
    await button('Connect').click();
    await page.getByRole('link', { name: /Behaviors/ }).click();
    const list = page.getByRole('table', { name: 'Root behaviors' });
    await list.waitFor();
    const focused = page.locator(':focus');
    await page.keyboard.press('Control+f');
    await page.getByRole('searchbox', { name: 'Filter behaviors' }).and(focused).waitFor();
    const headerHeight = (await header.boundingBox()).height;
    const logo = header.getByRole('img', { name: 'Stateflows' });
    await logo.evaluate(image => image.decode());
    await list.getByRole('rowgroup').filter({ hasText: 'AI agents' }).getByRole('link', { name: /ReviewAssistant/ }).waitFor();
    assert.equal(await page.getByRole('link', { name: /Awaiting approval\.do/ }).count(), 0);
    assert.ok((await page.locator('main').boundingBox()).width >= 1790);
    const wholesale = version => new RegExp(`WholesaleReview\\s*v${version}`);
    await list.getByRole('row', { name: wholesale(1) }).getByRole('cell', { name: '0', exact: true }).waitFor();
    await list.getByRole('row', { name: wholesale(2) }).getByRole('cell', { name: '2 confirmed (partial)' }).waitFor();
    await list.getByRole('row', { name: /RetailReview/ }).getByRole('cell', { name: '1', exact: true }).waitFor();
    await list.getByRole('row', { name: /StatelessReceipt/ }).getByRole('cell', { name: '0 (stateless)' }).waitFor();
    await list.getByRole('link', { name: wholesale(2) }).click();
    await viewSwitcher.waitFor();
    const search = page.getByRole('searchbox', { name: 'Search structure' });
    await page.keyboard.press('Control+f');
    await search.and(focused).waitFor();
    await search.fill('WholesaleReview.Approved.do');
    const doAction = tree.getByRole('button', { name: 'do', exact: true });
    assert.equal(await doAction.locator('[data-icon-kind="Action"] > title').textContent(), 'Do action');
    await tree.getByRole('treeitem', { name: 'ApprovalReceipt', exact: true }).waitFor();
    await doAction.click();
    assert.equal(await currentCrumb.locator('[data-icon-kind="Action"] > title').textContent(), 'Do action');
    assert.ok(await hasSelectionStyle(diagram.locator('.operation-row.operation-selected')));
    const openReceipt = diagram.getByRole('button', { name: /Open Action WholesaleReview\.Approved/ });
    assert.equal(await openReceipt.locator('svg > title').textContent(), 'Do action');
    await search.fill('WholesaleReview.Awaiting approval.do');
    await tree.getByRole('treeitem', { name: 'Activity', exact: true }).waitFor();
    await page.goBack();
    await list.waitFor();
    await list.getByRole('link', { name: /RetailReview/ }).click();
    await tree.waitFor();
    assert.equal(await tree.evaluate(node => getComputedStyle(node).display), 'flex');
    assert.equal(await tree.evaluate(node => node.clientWidth === node.parentElement.clientWidth), true);
    await search.fill('does not exist');
    await page.getByRole('status').filter({ hasText: 'No matching structure elements.' }).waitFor();
    await search.fill('RetailReview.Awaiting approval.do.initial');
    await tree.getByRole('treeitem', { name: 'initial', exact: true }).waitFor();
    await tree.getByRole('treeitem', { name: 'PrepareReview', exact: true }).waitFor();
    assert.equal(await tree.getByRole('treeitem', { name: 'Approved', exact: true }).count(), 0);
    await search.clear();
    assert.equal(await breadcrumbs.locator('li').count(), 3);
    const behaviorCrumb = breadcrumbs.locator('[aria-current="page"]');
    await behaviorCrumb.getByText('RetailReview', { exact: true }).waitFor();
    assert.equal(await behaviorCrumb.locator('.badge').textContent(), 'v1');
    assert.equal(await behaviorCrumb.locator('[data-icon-kind="StateMachine"] > title').textContent(), 'State machine');
    assert.ok(await separatorsAlign(breadcrumbs), 'Header chevrons align with their labels.');
    const headingBounds = await breadcrumbs.boundingBox();
    const switcherBounds = await viewSwitcher.boundingBox();
    assert.equal((await header.boundingBox()).height, headerHeight);
    assert.ok((await logo.boundingBox()).x >= switcherBounds.x + switcherBounds.width);
    assert.ok(switcherBounds.x >= headingBounds.x + headingBounds.width &&
      switcherBounds.y < headingBounds.y + headingBounds.height);
    await diagram.locator('.edge-label').first().waitFor();
    assert.ok(await diagram.evaluate(pane => {
      const state = pane.querySelector('.shape.uml:not(.marker, .region, .selected)');
      const arrow = pane.querySelector('.transition-arrow');
      const edge = arrow.parentElement.querySelector('.svelte-flow__edge-path');
      const initialMarker = pane.querySelector('.marker[data-kind="Initial"] .solid');
      const border = getComputedStyle(state).borderTopColor;
      return getComputedStyle(edge).stroke === border && getComputedStyle(arrow).stroke === border &&
        getComputedStyle(initialMarker).fill === border && getComputedStyle(initialMarker).stroke === border &&
        getComputedStyle(pane.querySelector('.edge-label')).color === getComputedStyle(state.querySelector('.label')).color;
    }));
    await tree.getByRole('treeitem', { name: 'Manual review', exact: true }).click();
    const selectedState = diagram.locator('.shape.uml.selected');
    assert.ok(await selectedState.evaluate(state => {
      const style = getComputedStyle(state);
      const heading = state.querySelector('.heading');
      return style.outlineStyle === 'none' && style.outlineOffset === '0px' &&
        style.boxShadow === 'none' && style.borderBottomColor === 'rgba(0, 0, 0, 0)' &&
        style.backgroundColor === 'rgb(19, 138, 189)' && getComputedStyle(heading, '::before').content === 'none';
    }));
    const awaiting = tree.getByRole('treeitem', { name: 'Awaiting approval', exact: true });
    const awaitingRow = awaiting.getByRole('button', { name: 'Awaiting approval', exact: true });
    await awaitingRow.click();
    await selectedNode('Awaiting approval').waitFor();
    assert.ok(await hasSelectionStyle(awaitingRow));
    assert.ok(await selectedState.evaluate(state => {
      const heading = state.querySelector('.heading');
      const operations = state.querySelector('.operations');
      const { outlineStyle, borderTopColor, borderTopWidth, backgroundColor, backgroundImage, backgroundClip } = getComputedStyle(state);
      const unselected = state.closest('.visualizer').querySelector('.shape.uml:not(.marker, .region, .selected)');
      const { backgroundColor: headingBackground } = getComputedStyle(heading);
      const toggle = getComputedStyle(heading.querySelector('.collapse-toggle'));
      const frame = getComputedStyle(state.parentElement, '::after');
      const selection = 'rgb(19, 138, 189)';
      return outlineStyle === 'none' && borderTopColor === 'rgba(0, 0, 0, 0)' &&
        borderTopWidth === getComputedStyle(unselected).borderTopWidth &&
        frame.borderTopColor === selection && parseFloat(frame.borderTopWidth) > parseFloat(borderTopWidth) &&
        backgroundColor === selection && backgroundClip === 'padding-box, border-box' &&
        backgroundImage.includes('rgba(0, 0, 0, 0) 38px, rgb(48, 48, 48) 38px') &&
        headingBackground === 'rgba(0, 0, 0, 0)' &&
        toggle.borderTopColor === toggle.color && toggle.color === 'rgb(8, 15, 19)' &&
        getComputedStyle(operations).borderTopColor === selection &&
        getComputedStyle(operations).backgroundColor === 'rgba(0, 0, 0, 0)';
    }));
    assert.equal(await awaiting.getAttribute('aria-expanded'), 'false');
    await awaitingRow.focus();
    await awaitingRow.press('ArrowRight');
    assert.equal(await awaiting.getAttribute('aria-expanded'), 'true');
    await awaitingRow.press('ArrowDown');
    await page.waitForFunction(() => document.activeElement?.closest('[role="treeitem"]')?.getAttribute('aria-selected') === 'true');
    assert.notEqual(await currentCrumb.innerText(), 'Awaiting approval');
    await page.keyboard.press('ArrowUp');
    await selectedNode('Awaiting approval').waitFor();
    assert.equal(await awaitingRow.locator('[data-icon-kind="InitialState"] > title').textContent(), 'Initial state');
    await details.getByRole('heading', { name: 'Awaiting approval' }).waitFor();
    await awaiting.locator('[data-part="branch-control"]').filter({
      has: page.locator('[data-icon-kind="transition"]')
    }).first().click();
    const transitionLabel = diagram.locator('.edge-label.selected');
    assert.ok(await hasSelectionStyle(transitionLabel));
    assert.ok(await transitionLabel.evaluate(label => parseFloat(getComputedStyle(label).borderRadius) > 0));
    assert.equal(await transitionLabel.evaluate(label => getComputedStyle(label).fontWeight), '400');
    assert.deepEqual(await transitionLabel.evaluate(label => {
      const { paddingInlineStart, paddingInlineEnd } = getComputedStyle(label);
      return [paddingInlineStart, paddingInlineEnd];
    }), ['6px', '6px']);
    const openActivity = diagram.getByRole('button', { name: /Open Activity RetailReview/ });
    const diagramGlyph = await openActivity.locator('svg > path').getAttribute('d');
    assert.equal(await openActivity.locator('svg > title').textContent(), 'Do activity');
    assert.equal(await diagram.locator('.visualizer .toolbar').count(), 0);
    const fillsViewport = () => diagram.evaluate(pane => {
      const main = pane.closest('main');
      const visualizer = pane.querySelector('.visualizer');
      const paneBottom = pane.getBoundingClientRect().bottom;
      const outerPadding = parseFloat(getComputedStyle(main).paddingBottom);
      const innerPadding = parseFloat(getComputedStyle(pane).paddingBottom);
      return Math.abs(innerHeight - paneBottom - outerPadding) < 2 &&
        Math.abs(paneBottom - visualizer.getBoundingClientRect().bottom - innerPadding) < 2;
    });
    assert.ok(await fillsViewport(), 'The desktop visualizer fills the remaining height.');
    await openActivity.click();
    await currentCrumb.getByText('PrepareReview', { exact: true }).waitFor();
    await structurePath.getByRole('button', { name: 'Awaiting approval', exact: true }).waitFor();
    await structurePath.getByRole('button', { name: 'do', exact: true }).waitFor();
    assert.ok(await separatorsAlign(structurePath), 'Structure chevrons align with their labels.');
    assert.deepEqual(await structurePath.locator('[data-icon-kind]').evaluateAll(
      icons => icons.map(icon => icon.getAttribute('data-icon-kind'))
    ), ['StateMachine', 'InitialState', 'Activity', 'Activity']);
    assert.deepEqual(await structurePath.locator('[data-icon-kind] > title').allTextContents(),
      ['State machine', 'Initial state', 'Do activity', 'Activity']);
    await selectedNode('PrepareReview').waitFor();
    const hosted = tree.getByRole('treeitem', { name: 'PrepareReview', exact: true });
    const hostedRow = hosted.getByRole('button', { name: 'PrepareReview', exact: true });
    assert.equal(await hostedRow.locator('[data-icon-kind="Activity"] > path').getAttribute('d'), diagramGlyph);
    assert.notEqual(await tree.locator('[data-icon-kind="StateMachine"] > path').getAttribute('d'), diagramGlyph);
    await hosted.getByRole('button', { name: 'Expand PrepareReview', exact: true }).click();
    assert.equal(await hosted.getAttribute('aria-expanded'), 'true');
    const initial = hosted.getByRole('treeitem', { name: 'initial', exact: true });
    await initial.getByRole('button', { name: 'Expand initial', exact: true }).click();
    assert.equal(await initial.locator('[data-icon-kind="control"] > title').textContent(), 'Control flow');
    assert.ok(await hosted.evaluate(node => {
      const { borderTopWidth, backgroundColor } = getComputedStyle(node);
      return parseFloat(borderTopWidth) === 0 && backgroundColor !== 'rgba(0, 0, 0, 0)' &&
        node.contains(node.querySelector('[role="group"] [role="treeitem"]'));
    }));
    const entity = tree.getByRole('treeitem', { name: 'Entity Checklist count', exact: true });
    const branchTint = node => getComputedStyle(node).backgroundColor;
    assert.notEqual(await hosted.evaluate(branchTint), await entity.evaluate(branchTint));
    const guide = hosted.locator('[data-part="branch-indent-guide"]').first();
    assert.ok(await guide.evaluate(node => Number(getComputedStyle(node).zIndex) > 0));
    await entity.getByRole('button', { name: 'Entity Checklist count', exact: true }).click();
    await entity.getByRole('button', { name: 'Expand Entity Checklist count', exact: true }).click();
    assert.equal(await entity.getByRole('treeitem', { name: 'Count', exact: true }).locator('[data-icon-kind="field"]').count(), 1);
    await currentCrumb.getByText('Entity Checklist count', { exact: true }).waitFor();
    await entity.getByRole('treeitem', { name: 'Count', exact: true }).click();
    assert.ok(await hasSelectionStyle(selectedNode('Count')));
    await structurePath.getByRole('button', { name: 'PrepareReview', exact: true }).click();
    await hosted.waitFor();
    await diagram.locator('.svelte-flow__node').filter({ hasText: 'Collect checklist' }).click({ position: { x: 16, y: 10 } });
    await selectedNode('Collect checklist').waitFor();
    await currentCrumb.getByText('Collect checklist', { exact: true }).waitFor();
    assert.doesNotMatch(await diagram.locator('.shape.selected').evaluate(node => getComputedStyle(node).boxShadow),
      /25px 5px/);
    assert.equal(await currentCrumb.locator('[data-icon-kind="Action"] > title').textContent(), 'Action');
    await details.getByRole('heading', { name: 'Collect checklist' }).waitFor();
    await page.setViewportSize({ width: 700, height: 900 });
    assert.equal((await header.boundingBox()).height, headerHeight);
    assert.ok(await fillsViewport(), 'The mobile visualizer fills the remaining height.');
    const panes = page.getByRole('radiogroup', { name: 'Workspace panes' });
    await page.keyboard.press('Control+f');
    await search.and(focused).waitFor();
    await selectedNode('Collect checklist').waitFor();
    await panes.getByText('details', { exact: true }).click();
    await details.getByRole('heading', { name: 'Collect checklist' }).waitFor();
    await page.setViewportSize({ width: 1800, height: 1050 });
    const definitionView = viewSwitcher.getByRole('radio', { name: 'Definition', checked: true });
    const instancesView = viewSwitcher.getByRole('radio', { name: 'Instances', checked: true });
    const instanceLink = page.getByRole('link', { name: instance, exact: true });
    await definitionView.press('ArrowRight');
    await instancesView.waitFor({ state: 'attached' });
    await instanceLink.waitFor();
    await page.goBack();
    await definitionView.waitFor({ state: 'attached' });
    await page.goForward();
    await instancesView.waitFor({ state: 'attached' });
    await instanceLink.click();
    await page.getByRole('heading', { name: instance, exact: true }).waitFor();
    assert.equal(await header.getByRole('combobox', { name: 'Instance ID' }).inputValue(), instance);
    assert.equal(await breadcrumbs.getByText(instance, { exact: true }).count(), 0);
    await breadcrumbs.getByRole('link', { name: /RetailReview\s*v1/ }).waitFor();
    const awaitingBadge = tree.getByRole('treeitem', { name: 'Awaiting approval', exact: true })
      .locator('[data-observation-badge]');
    await awaitingBadge.waitFor();
    assert.equal(await page.getByRole('region', { name: 'Current instance state' }).count(), 0);
    assert.equal(await page.getByRole('region', { name: 'Live debugging' }).count(), 0);
    const step = header.getByRole('button', { name: 'Step', exact: true });
    const resume = header.getByRole('button', { name: 'Continue', exact: true });
    assert.equal(await step.isEnabled(), false);
    const liveGets = [];
    const liveWrites = [];
    page.on('request', request => {
      const { pathname, search } = new URL(request.url());
      if (!pathname.includes('/api/v1/live/')) return;
      if (request.method() === 'GET') liveGets.push({ pathname, search });
      else if (!pathname.endsWith('/heartbeat')) liveWrites.push(request.method());
    });
    const guardPart = diagram.locator('.guard-part').filter({ hasNotText: 'else' });
    const guard = guardPart.getByRole('button', { name: /Add breakpoint.*transition\.guard/ });
    await guard.click();
    await page.getByText('1 breakpoint armed.', { exact: true }).waitFor();
    const armedGuard = guardPart.getByRole('button', { name: /Remove breakpoint.*transition\.guard/, pressed: true });
    const beforeEvent = button('Before event processing');
    await beforeEvent.click();
    await page.getByText('2 breakpoints armed.', { exact: true }).waitFor();
    const writesBeforeReload = liveWrites.length;
    const renewal = page.waitForResponse(response => response.url().endsWith('/heartbeat') && response.status() === 204);
    await page.reload();
    const renewedPath = new URL((await renewal).url()).pathname;
    assert.equal(renewedPath, liveGets[0].pathname.replace(/\/stream$/, '/heartbeat'));
    await page.getByText('2 breakpoints armed.', { exact: true }).waitFor();
    await armedGuard.waitFor();
    await page.getByRole('button', { name: 'Before event processing', pressed: true }).waitFor();
    await awaitingBadge.waitFor();
    await diagram.getByRole('button', { name: 'Add breakpoint Awaiting approval state.do', exact: true }).waitFor();
    assert.equal(await diagram.getByRole('button', { name: /Add breakpoint Awaiting approval: entry [12].*state\.entry\.action/ }).count(), 2);
    assert.equal(liveWrites.length, writesBeforeReload, 'Reload should not detach, re-arm, or edit the session.');
    const approvedRow = tree.getByRole('treeitem', { name: 'Approved', exact: true });
    await approvedRow.click();
    const selectedApproved = diagram.locator('.shape.selected').filter({ hasText: 'Approved' });
    await selectedApproved.waitFor();
    const delivery = send('approve');
    void delivery.catch(() => {});
    await page.getByText(/Paused execution.*· event ·/).waitFor({ timeout: 7000 });
    await resume.click({ timeout: 7000 });
    await page.getByText(/Paused execution.*transition\.guard/).waitFor({ timeout: 7000 });
    const pausedEdge = diagram.locator('.edge-label.focused');
    await pausedEdge.waitFor();
    assert.equal(await pausedEdge.evaluate(node => getComputedStyle(node).outlineColor), 'rgb(237, 191, 0)');
    assert.equal(await approvedRow.getAttribute('aria-selected'), 'true');
    assert.ok(await selectedApproved.isVisible());
    await beforeEvent.click();
    await page.getByRole('button', { name: 'Before event processing', pressed: false }).waitFor();
    await armedGuard.waitFor();
    await step.click({ timeout: 7000 });
    await page.getByText(/Paused execution.*· state\.do ·/).waitFor({ timeout: 7000 });
    await diagram.locator('.operation-row.focused[data-operation="state.do"]').waitFor();
    await step.click({ timeout: 7000 });
    await page.getByText(/Paused execution.*· state\.exit ·/).waitFor({ timeout: 7000 });
    await diagram.locator('.shape.focused').filter({ hasText: 'Awaiting approval' }).waitFor();
    assert.equal(await diagram.locator('.operation-row.focused').count(), 0, 'State exit must not highlight action rows.');
    await step.click({ timeout: 7000 });
    await page.getByText(/Paused execution.*· state\.exit\.action ·/).waitFor({ timeout: 7000 });
    const focusedAction = diagram.locator('.operation-row.focused');
    await focusedAction.waitFor();
    assert.equal(await focusedAction.getAttribute('data-operation'), 'state.exit.action');
    await resume.click({ timeout: 7000 });
    assert.equal(await delivery, 'Consumed');
    await pausedEdge.waitFor({ state: 'hidden' });
    await page.getByRole('status').filter({ hasText: /Initialized.*Approved/ }).waitFor();
    await armedGuard.waitFor();
    await button('Detach').click();
    await guard.waitFor();
    await page.reload();
    await tree.getByRole('treeitem', { name: 'Approved', exact: true }).locator('[data-observation-badge]').waitFor();
    await guard.waitFor();
    assert.equal(liveGets.length, 2, 'Only the initial subscription and the reload should request debugger status.');
    assert.deepEqual(liveGets[1], liveGets[0], 'Reload should reconnect to the same existing session.');
    assert.match(liveGets[0].pathname, /\/stream$/);
    assert.equal(liveGets[0].search, '');
    await awaitingBadge.waitFor({ state: 'hidden' });
    assert.deepEqual(errors, []);
  } finally { await browser.close(); }
});
