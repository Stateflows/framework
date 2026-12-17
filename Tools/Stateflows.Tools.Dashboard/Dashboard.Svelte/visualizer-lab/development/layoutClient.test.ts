import { describe, expect, test } from 'vitest';
import { LayoutClient } from '../../src/visualizer/layoutClient.js';
import type { DiagramDocument, DiagramLayout, DiagramPresentation } from '../../src/visualizer/model.js';

const document: DiagramDocument = {
  id: 'machine', name: 'Machine', version: 1, family: 'stateMachine',
  nodes: [{ id: 'state', label: 'State', kind: 'State' }], edges: []
};
function result(): DiagramLayout {
  return {
    nodes: [{ id: 'state', label: 'State', kind: 'State', position: { x: 10, y: 20 },
      width: 100, height: 60, container: false, hiddenCount: 0 }],
    edges: [], durationMs: 42
  };
}
class TestWorker {
  requests: { id: number; document: DiagramDocument; presentation: DiagramPresentation }[] = [];
  terminated = false;
  onmessage: ((event: MessageEvent<{ id: number; layout?: DiagramLayout; error?: string }>) => void) | null = null;
  onerror: ((event: ErrorEvent) => void) | null = null;
  postMessage(message: typeof this.requests[number]) { this.requests.push(message); }
  terminate() { this.terminated = true; }
  respond(response: { layout?: DiagramLayout; error?: string } = { layout: result() }) {
    this.onmessage?.(new MessageEvent('message', { data: { id: this.requests.at(-1)!.id, ...response } }));
  }
}
function setup() {
  const workers: TestWorker[] = [];
  const client = new LayoutClient(() => {
    const worker = new TestWorker();
    workers.push(worker);
    return worker;
  });
  return { client, workers };
}

describe('layout request coordination', () => {
  test('coalesces equivalent inputs, reuses idle workers, and caches isolated results', async () => {
    const { client, workers } = setup();
    const pending = client.request(document, {});
    expect(client.request(structuredClone(document), { direction: 'RIGHT', collapsedIds: [] })).toBe(pending);
    expect(workers[0].requests).toHaveLength(1);
    workers[0].respond();
    const layout = await pending;
    layout.nodes[0].position.x = 999;
    const cached = await client.request(document, {});
    expect(cached.nodes[0].position.x).toBe(10);
    expect(cached.durationMs).toBe(0);
    cached.nodes[0].position.x = 777;
    expect((await client.request(document, {})).nodes[0].position.x).toBe(10);
    const next = client.request(document, { direction: 'DOWN' });
    expect(workers).toHaveLength(1);
    workers[0].respond();
    await next;
    client.dispose();
    expect(workers[0].terminated).toBe(true);
  });

  test('terminates obsolete work, ignores its late response, and cancels work on cached revisits', async () => {
    const { client, workers } = setup();
    const first = client.request(document, {});
    const canceled = expect(first).rejects.toMatchObject({ name: 'AbortError' });
    const second = client.request(document, { direction: 'DOWN' });
    await canceled;
    expect(workers[0].terminated).toBe(true);
    workers[0].respond({ error: 'late error' });
    workers[1].respond();
    expect(await second).toEqual(result());
    const third = client.request(document, {});
    const canceledAgain = expect(third).rejects.toMatchObject({ name: 'AbortError' });
    expect((await client.request(document, { direction: 'DOWN' })).durationMs).toBe(0);
    await canceledAgain;
    expect(workers).toHaveLength(2);
    expect(workers[1].terminated).toBe(true);
    client.dispose();
  });

  test.each<DiagramPresentation>([
    { direction: 'DOWN' }, { routing: 'SPLINES' }, { stateOrdering: 'PRESERVE_DEFINITION' },
    { collapsedIds: ['state'] }, { collapsedOperationIds: ['state'] }, { collapsedSubstateIds: ['state'] }
  ])('does not reuse layouts across presentation changes: %j', async presentation => {
    const { client, workers } = setup();
    const first = client.request(document, {});
    workers[0].respond();
    await first;
    const next = client.request(document, presentation);
    expect(workers[0].requests).toHaveLength(2);
    workers[0].respond();
    await next;
    client.dispose();
  });

  test('invalidates same-ID definitions when their content changes', async () => {
    const { client, workers } = setup();
    const first = client.request(document, {});
    workers[0].respond();
    await first;
    const changed = { ...document, nodes: [{ ...document.nodes[0], label: 'Longer state label' }] };
    const next = client.request(changed, {});
    expect(workers[0].requests).toHaveLength(2);
    workers[0].respond();
    await next;
    client.dispose();
  });

  test('bounds the cache and refreshes recently used entries', async () => {
    const { client, workers } = setup();
    for (let index = 0; index < 8; index++) {
      const pending = client.request({ ...document, id: String(index) }, {});
      workers[0].respond();
      await pending;
    }
    await client.request({ ...document, id: '0' }, {});
    const ninth = client.request({ ...document, id: '8' }, {});
    workers[0].respond();
    await ninth;
    await client.request({ ...document, id: '0' }, {});
    expect(workers[0].requests).toHaveLength(9);
    const evicted = client.request({ ...document, id: '1' }, {});
    expect(workers[0].requests).toHaveLength(10);
    workers[0].respond();
    await evicted;
    client.dispose();
  });

  test.each([{ error: 'Invalid definition' }, {}])('reports failures and never caches them: %j', async response => {
    const { client, workers } = setup();
    const first = client.request(document, {});
    workers[0].respond(response);
    await expect(first).rejects.toThrow(response.error ?? 'The layout worker returned no layout.');
    const retry = client.request(document, {});
    expect(workers[0].requests).toHaveLength(2);
    workers[0].respond();
    await retry;
    client.dispose();
  });

  test('recovers after worker creation fails and rejects work after disposal', async () => {
    let failed = false;
    const worker = new TestWorker();
    const client = new LayoutClient(() => {
      if (!failed) { failed = true; throw new Error('Worker could not start'); }
      return worker;
    });
    await expect(client.request(document, {})).rejects.toThrow('Worker could not start');
    const retry = client.request(document, {});
    const canceled = expect(retry).rejects.toMatchObject({ name: 'AbortError' });
    client.dispose();
    await canceled;
    expect(worker.terminated).toBe(true);
    await expect(client.request(document, {})).rejects.toThrow('disposed');
  });

  test('reports worker crashes, discards the failed worker, and allows retries', async () => {
    const { client, workers } = setup();
    const pending = client.request(document, {});
    workers[0].onerror?.(Object.assign(new Event('error'), {
      message: 'Worker crashed', filename: '', lineno: 0, colno: 0, error: null
    }));
    await expect(pending).rejects.toThrow('Worker crashed');
    expect(workers[0].terminated).toBe(true);
    const retry = client.request(document, {});
    workers[1].respond();
    await retry;
    client.dispose();
  });
});
