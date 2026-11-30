import { expect, test } from '@playwright/test';
import { minimumEndpointRun } from '../src/lib/edgePath.js';

const models = [
  'AssistanceHoursProcess', 'BackgroundCleanerStateMachine', 'BinderProcess',
  'DeviationProcess', 'DossierProcess', 'ExecutionsProcess', 'FeesProcess',
  'DemandForCareProcess', 'PatientJournalProcess', 'Identification', 'PersonalProcess'
];
const layoutTimeout = 20_000;

test('crossing gaps update when a transition is filtered', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('combobox', { name: 'Model', exact: true }).selectOption({ label: 'DeviationProcess v1' });
  await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
  const gaps = () => page.locator('.svelte-flow__edge-path').evaluateAll(paths =>
    paths.map(path => ({ id: path.id, count: path.getAttribute('d')!.match(/ M /g)?.length ?? 0 })));
  await expect(page.locator('.svelte-flow__edge-path').first()).toBeAttached();
  const before = await gaps();
  expect(before.some(path => path.count > 0)).toBe(true);
  const layouts = await page.getByTestId('layout-count').innerText();
  await page.locator('.trigger-filter summary').click();
  const trigger = page.locator('.trigger-options').getByRole('checkbox', { name: 'Abandon', exact: true });
  await trigger.uncheck();
  await expect.poll(async () => (await gaps()).some(path =>
    path.count < (before.find(original => original.id === path.id)?.count ?? 0))).toBe(true);
  await trigger.check();
  await expect.poll(gaps).toEqual(before);
  await expect(page.getByTestId('layout-count')).toHaveText(layouts);
});

test('aligns initial states and preserves perpendicular endpoint runs', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('combobox', { name: 'Model', exact: true }).selectOption({ label: 'DossierProcess v1' });
  await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
  const geometry = await page.locator('.canvas').evaluate((canvas, minimumRun) => {
    const initialOffsets = [...canvas.querySelectorAll<HTMLElement>('.shape[data-kind="Initial"]')].map(initial => {
      const targetId = JSON.parse(initial.dataset.elementId!)[1];
      const target = [...canvas.querySelectorAll<HTMLElement>('.shape')].find(node => node.dataset.elementId === targetId)!;
      const a = initial.getBoundingClientRect(), b = target.getBoundingClientRect();
      return Math.abs(a.top + a.height / 2 - b.top - b.height / 2);
    });
    const departures = [2, 3].map(index => {
      const path = canvas.querySelector<SVGPathElement>(
        `.svelte-flow__edge[data-id="transition:21:VerificationSucceeded:${index}"] .svelte-flow__edge-path`)!;
      const start = path.getPointAtLength(0);
      const end = path.getPointAtLength(path.getTotalLength());
      function straightRun(origin: DOMPoint, backwards: boolean) {
        const at = (distance: number) => path.getPointAtLength(backwards ? path.getTotalLength() - distance : distance);
        const next = at(1);
        const dx = Math.sign(next.x - origin.x), dy = Math.sign(next.y - origin.y);
        let deviation = 0;
        for (let distance = 1; distance <= minimumRun; distance++) {
          const point = at(distance);
          deviation = Math.max(deviation, Math.hypot(
            point.x - origin.x - dx * distance, point.y - origin.y - dy * distance));
        }
        return { dx, dy, deviation };
      }
      const source = canvas.querySelector<HTMLElement>('[data-element-id="vertex:21:VerificationSucceeded"]')!
        .getBoundingClientRect();
      const inverse = path.getScreenCTM()!.inverse();
      const a = new DOMPoint(source.left, source.top).matrixTransform(inverse);
      const b = new DOMPoint(source.right, source.bottom).matrixTransform(inverse);
      const departure = straightRun(start, false);
      const normal = departure.dx === 1 && Math.abs(start.x - b.x) < 0.1 ||
        departure.dx === -1 && Math.abs(start.x - a.x) < 0.1 ||
        departure.dy === 1 && Math.abs(start.y - b.y) < 0.1 ||
        departure.dy === -1 && Math.abs(start.y - a.y) < 0.1;
      return { normal, sourceDeviation: departure.deviation, targetDeviation: straightRun(end, true).deviation };
    });
    return { initialOffsets, departures };
  }, minimumEndpointRun);
  expect(geometry.initialOffsets.length).toBeGreaterThan(0);
  expect(geometry.initialOffsets.every(offset => offset < 0.1)).toBe(true);
  expect(geometry.departures.every(item => item.normal && item.sourceDeviation < 0.1 && item.targetDeviation < 0.1)).toBe(true);
});

test('parallel transition strokes remain separated in complex production diagrams', async ({ page }) => {
  await page.goto('/');
  for (const name of ['DeviationProcess', 'DossierProcess', 'ExecutionsProcess']) {
    await page.getByRole('combobox', { name: 'Model', exact: true }).selectOption({ label: `${name} v1` });
    await expect(page.locator('.visualizer .toolbar strong')).toHaveText(name);
    for (const direction of ['RIGHT', 'DOWN']) for (const routing of ['ORTHOGONAL', 'POLYLINE', 'SPLINES']) {
      for (const [label, value] of [['Flow direction', direction], ['Transition routing', routing]]) {
        const control = page.getByRole('combobox', { name: label, exact: true });
        if (await control.inputValue() !== value) {
          const count = await page.getByTestId('layout-count').innerText();
          await control.selectOption(value);
          await expect(page.getByTestId('layout-count')).not.toHaveText(count, { timeout: layoutTimeout });
        }
      }
      await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
      const overlaps = await page.locator('.svelte-flow__edge-path').evaluateAll(paths => {
        const segments: { id: string; x: number; y: number; endX: number; endY: number }[] = [];
        const curves = new Map<string, string>(), overlaps: string[] = [];
        for (const path of paths) {
          let x = 0, y = 0;
          for (const command of path.getAttribute('d')!.match(/[MLQC][^MLQC]*/g)!) {
            const values = [...command.matchAll(/-?\d+(?:\.\d+)?(?:e[+-]?\d+)?/gi)].map(match => Number(match[0]));
            const endX = values.at(-2)!, endY = values.at(-1)!;
            if (command[0] === 'L') segments.push({ id: path.id, x, y, endX, endY });
            if (command[0] === 'Q' || command[0] === 'C') {
              const key = [x, y, ...values].map(value => Math.round(value * 1_000_000)).join(':');
              const previous = curves.get(key);
              if (previous && previous !== path.id) overlaps.push(`${previous} / ${path.id} curve`);
              curves.set(key, path.id);
            }
            x = endX; y = endY;
          }
        }
        for (let index = 0; index < segments.length; index++) for (let otherIndex = index + 1; otherIndex < segments.length; otherIndex++) {
          const a = segments[index], b = segments[otherIndex];
          if (a.id === b.id || (a.y === a.endY) !== (b.y === b.endY)) continue;
          const horizontal = a.y === a.endY;
          if (Math.abs(horizontal ? a.y - b.y : a.x - b.x) >= 2.5) continue;
          const overlap = horizontal
            ? Math.min(Math.max(a.x, a.endX), Math.max(b.x, b.endX)) - Math.max(Math.min(a.x, a.endX), Math.min(b.x, b.endX))
            : Math.min(Math.max(a.y, a.endY), Math.max(b.y, b.endY)) - Math.max(Math.min(a.y, a.endY), Math.min(b.y, b.endY));
          if (overlap > 0.01) overlaps.push(`${a.id} / ${b.id}`);
        }
        return overlaps;
      });
      expect(overlaps, `${name} ${direction} ${routing}`).toEqual([]);
    }
  }
});

for (const name of models) {
  test(`production definition renders and interacts: ${name}`, async ({ page, request }) => {
    const errors: string[] = [];
    page.on('pageerror', error => errors.push(error.message));
    const definitions = await (await request.get('/api/definitions')).json();
    expect(definitions.machines.some((machine: { name: string }) => machine.name === 'ProcessBase')).toBe(false);
    const machine = definitions.machines.find((machine: { name: string }) => machine.name === name);
    expect(machine).toBeDefined();
    await page.goto('/');
    await page.getByRole('combobox', { name: 'Model', exact: true }).selectOption({ label: `${name} v1` });
    await expect(page.locator('.visualizer .toolbar strong')).toHaveText(name);
    await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
    for (const ordering of ['AUTOMATIC', 'PREFER_DEFINITION', 'PRESERVE_DEFINITION']) {
      const orderControl = page.getByRole('combobox', { name: 'State ordering', exact: true });
      if (await orderControl.inputValue() !== ordering) {
        const count = await page.getByTestId('layout-count').innerText();
        await orderControl.selectOption(ordering);
        await expect(page.getByTestId('layout-count')).not.toHaveText(count, { timeout: layoutTimeout });
      }
      for (const direction of ['RIGHT', 'DOWN']) {
        for (const routing of ['ORTHOGONAL', 'POLYLINE', 'SPLINES']) {
          for (const [label, value] of [['Flow direction', direction], ['Transition routing', routing]]) {
            const control = page.getByRole('combobox', { name: label, exact: true });
            if (await control.inputValue() !== value) {
              const count = await page.getByTestId('layout-count').innerText();
              await control.selectOption(value);
              await expect(page.getByTestId('layout-count')).not.toHaveText(count, { timeout: layoutTimeout });
            }
          }
          await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
          await expect(page.locator('.shape:not([data-kind="Region"]):not([data-kind="Initial"])')).toHaveCount(machine.states.length);
          const relationships: { child: string; parent: string }[] =
            machine.states.filter((state: { regionId: string | null }) => state.regionId)
            .map((state: { id: string; regionId: string }) => ({
              child: state.id,
              parent: machine.regions.find((region: { id: string }) => region.id === state.regionId).stateId
            }));
          const outsideParents = await page.locator('.canvas').evaluate((canvas, pairs) =>
            pairs.filter(({ child, parent }) => {
              const childBox = canvas.querySelector<HTMLElement>(`[data-element-id="${child}"]`)!.getBoundingClientRect();
              const parentBox = canvas.querySelector<HTMLElement>(`[data-element-id="${parent}"]`)!.getBoundingClientRect();
              return childBox.left < parentBox.left - 1 || childBox.right > parentBox.right + 1 ||
                childBox.top < parentBox.top - 1 || childBox.bottom > parentBox.bottom + 1;
            }), relationships);
          expect(outsideParents, `${ordering} ${direction} ${routing}`).toEqual([]);
          const routes = await page.locator('.svelte-flow__edge-path').evaluateAll(paths =>
            paths.map(path => ({ d: path.getAttribute('d'), length: (path as SVGPathElement).getTotalLength() })));
          expect(routes.every(route => route.d && !/NaN|undefined/.test(route.d) && route.length > 0)).toBe(true);
          if (name === 'DeviationProcess' && ordering === 'PREFER_DEFINITION' && direction === 'RIGHT' && routing === 'ORTHOGONAL') {
            const centeredGroups = await page.locator('.canvas').evaluate((canvas, sources) =>
              sources.flatMap(({ id, edges }) => {
                const groups = new Map<number, { center: number; coordinates: number[] }>();
                for (const edge of edges) {
                  const path = canvas.querySelector<SVGPathElement>(`.svelte-flow__edge[data-id="${edge}"] .svelte-flow__edge-path`)!;
                  const rect = canvas.querySelector<HTMLElement>(`[data-element-id="${id}"]`)!.getBoundingClientRect();
                  const inverse = path.getScreenCTM()!.inverse();
                  const a = new DOMPoint(rect.left, rect.top).matrixTransform(inverse);
                  const b = new DOMPoint(rect.right, rect.bottom).matrixTransform(inverse);
                  const point = path.getPointAtLength(0);
                  const distances = [Math.abs(point.x - b.x), Math.abs(point.y - b.y),
                    Math.abs(point.x - a.x), Math.abs(point.y - a.y)];
                  const side = distances.indexOf(Math.min(...distances));
                  const group = groups.get(side) ?? { center: side % 2 ? (a.x + b.x) / 2 : (a.y + b.y) / 2,
                    coordinates: [] };
                  group.coordinates.push(side % 2 ? point.x : point.y);
                  groups.set(side, group);
                }
                return [...groups.values()];
              }), ['vertex:20:PreparingExamination', 'vertex:21:VerificationSucceeded'].map((id): { id: string; edges: string[] } => ({
                id, edges: machine.transitions.filter((edge: { sourceId: string }) => edge.sourceId === id)
                  .map((edge: { id: string }) => edge.id)
              })));
            expect(centeredGroups.length).toBeGreaterThan(0);
            for (const group of centeredGroups) {
              expect(group.coordinates.reduce((sum, coordinate) => sum + coordinate, 0) / group.coordinates.length)
                .toBeCloseTo(group.center, 0);
              const sorted = [...group.coordinates].sort((a, b) => a - b);
              expect(sorted.slice(1).every((coordinate, index) => coordinate - sorted[index] >= 8)).toBe(true);
            }
            const loop = await page.locator('.canvas').evaluate(canvas => {
              const path = canvas.querySelector<SVGPathElement>('.svelte-flow__edge[data-id="transition:13:Archivisation:3"] .svelte-flow__edge-path')!;
              const commands = path.getAttribute('d')!.match(/[MLQ][^MLQ]*/g)!;
              const numbers = (command: string) => [...command.matchAll(/-?\d+(?:\.\d+)?(?:e[+-]?\d+)?/gi)]
                .map(match => Number(match[0]));
              const start = numbers(commands[0]);
              const end = numbers(commands.at(-1)!);
              const corners = commands.filter(command => command[0] === 'Q').map(numbers);
              const shape = canvas.querySelector<HTMLElement>('[data-element-id="vertex:19:ArchivisationFailed"]')!;
              const rect = shape.getBoundingClientRect();
              const inverse = path.getScreenCTM()!.inverse();
              const left = new DOMPoint(rect.left, rect.top).matrixTransform(inverse);
              const right = new DOMPoint(rect.right, rect.bottom).matrixTransform(inverse);
              const vertical = Math.min(Math.abs(end.at(-2)! - left.x), Math.abs(end.at(-2)! - right.x)) < 0.1;
              return {
                corners: corners.length,
                first: Math.hypot(corners[0][0] - start[0], corners[0][1] - start[1]),
                width: Math.hypot(corners[1][0] - corners[0][0], corners[1][1] - corners[0][1]),
                last: Math.hypot(end.at(-2)! - corners[1][0], end.at(-1)! - corners[1][1]),
                targetOffset: vertical
                  ? Math.abs(end.at(-1)! - (left.y + right.y) / 2) / (right.y - left.y)
                  : Math.abs(end.at(-2)! - (left.x + right.x) / 2) / (right.x - left.x)
              };
            });
            expect(loop.corners).toBe(2);
            expect(loop.first).toBeGreaterThanOrEqual(15.6);
            expect(loop.width).toBeGreaterThanOrEqual(11.9);
            expect(loop.last).toBeGreaterThanOrEqual(15.6);
            expect(loop.targetOffset).toBeLessThan(0.2);
            await page.locator('.svelte-flow__edge[data-id="transition:15:FilesGeneration:4"] .svelte-flow__edge-interaction')
              .dispatchEvent('click');
            const endpointRuns = await page.locator('.canvas').evaluate(canvas => {
              const path = canvas.querySelector<SVGPathElement>('.svelte-flow__edge[data-id="transition:15:FilesGeneration:4"] .svelte-flow__edge-path')!;
              const commands = path.getAttribute('d')!.match(/[MLQ][^MLQ]*/g)!;
              const values = (command: string) => [...command.matchAll(/-?\d+(?:\.\d+)?(?:e[+-]?\d+)?/gi)]
                .map(match => Number(match[0]));
              const first = values(commands[0]);
              const firstEnd = values(commands[1]);
              const lastStart = values(commands.at(-2)!);
              const last = values(commands.at(-1)!);
              const marker = document.querySelector<SVGMarkerElement>('marker.svelte-flow__arrowhead')!;
              const arrow = marker.querySelector<SVGGraphicsElement>('polyline')!;
              const arrowLength = arrow.getBBox().width * Number(marker.getAttribute('markerWidth')) /
                marker.viewBox.baseVal.width * parseFloat(getComputedStyle(path).strokeWidth);
              const inverse = path.getScreenCTM()!.inverse();
              function bounds(id: string) {
                const rect = canvas.querySelector<HTMLElement>(`[data-element-id="${id}"]`)!.getBoundingClientRect();
                const a = new DOMPoint(rect.left, rect.top).matrixTransform(inverse);
                const b = new DOMPoint(rect.right, rect.bottom).matrixTransform(inverse);
                return { left: a.x, right: b.x, top: a.y, bottom: b.y };
              }
              function normal(point: number[], other: number[], box: ReturnType<typeof bounds>) {
                return Math.abs(point[0] - other[0]) < 0.1 &&
                  Math.min(Math.abs(point[1] - box.top), Math.abs(point[1] - box.bottom)) < 0.1 ||
                  Math.abs(point[1] - other[1]) < 0.1 &&
                  Math.min(Math.abs(point[0] - box.left), Math.abs(point[0] - box.right)) < 0.1;
              }
              const beforeEnd = lastStart.slice(-2);
              return {
                first: Math.hypot(first[0] - firstEnd[0], first[1] - firstEnd[1]),
                last: Math.hypot(last[0] - beforeEnd[0], last[1] - beforeEnd[1]),
                arrowLength,
                sourceNormal: normal(first, firstEnd, bounds('vertex:15:FilesGeneration')),
                targetNormal: normal(last, beforeEnd, bounds('vertex:11:Examination'))
              };
            });
            expect(endpointRuns.sourceNormal && endpointRuns.targetNormal).toBe(true);
            expect(endpointRuns.first).toBeGreaterThanOrEqual(endpointRuns.arrowLength * 2 - 0.01);
            expect(endpointRuns.last).toBeGreaterThanOrEqual(endpointRuns.arrowLength * 2 - 0.01);
            const clearances = await page.locator('.canvas').evaluate(canvas => {
              const path = canvas.querySelector<SVGPathElement>('.svelte-flow__edge[data-id="transition:15:FilesGeneration:4"] .svelte-flow__edge-path')!;
              const neighbour = canvas.querySelector<SVGPathElement>('.svelte-flow__edge[data-id="transition:15:FilesGeneration:3"] .svelte-flow__edge-path')!;
              const inverse = path.getScreenCTM()!.inverse();
              function bounds(id: string) {
                const rect = canvas.querySelector<HTMLElement>(`[data-element-id="${id}"]`)!.getBoundingClientRect();
                const a = new DOMPoint(rect.left, rect.top).matrixTransform(inverse);
                const b = new DOMPoint(rect.right, rect.bottom).matrixTransform(inverse);
                return { left: a.x, right: b.x, top: a.y, bottom: b.y };
              }
              function cornerDistance(point: DOMPoint, box: ReturnType<typeof bounds>) {
                return Math.min(...[box.left, box.right].flatMap(x =>
                  [box.top, box.bottom].map(y => Math.hypot(point.x - x, point.y - y))));
              }
              const source = bounds('vertex:15:FilesGeneration');
              const target = bounds('vertex:11:Examination');
              let distance = Infinity;
              const length = neighbour.getTotalLength();
              for (let at = 0; at <= length; at += 1) {
                const point = neighbour.getPointAtLength(at);
                distance = Math.min(distance, Math.hypot(Math.max(target.left - point.x, 0, point.x - target.right),
                  Math.max(target.top - point.y, 0, point.y - target.bottom)));
              }
              return { source: cornerDistance(path.getPointAtLength(0), source),
                target: cornerDistance(path.getPointAtLength(path.getTotalLength()), target), neighbour: distance };
            });
            expect(clearances.source).toBeGreaterThanOrEqual(23.9);
            expect(clearances.target).toBeGreaterThanOrEqual(23.9);
            expect(clearances.neighbour).toBeGreaterThanOrEqual(11.9);
          }
          if (name === 'DossierProcess' && ordering === 'PREFER_DEFINITION' && direction === 'RIGHT' && routing === 'ORTHOGONAL') {
            const source = machine.states.find((state: { name: string }) => state.name === 'VerificationSucceeded');
            expect(source).toBeDefined();
            const outgoing = machine.transitions.filter((edge: { sourceId: string }) => edge.sourceId === source.id);
            expect(outgoing).toHaveLength(4);
            for (const transition of outgoing) {
              const geometry = await page.locator(`.svelte-flow__edge[data-id="${transition.id}"] .svelte-flow__edge-path`)
                .evaluate((element, endpoints) => {
                  const path = element as SVGPathElement;
                  const inverse = path.getScreenCTM()!.inverse();
                  function bounds(id: string) {
                    const node = document.querySelector(`[data-element-id="${id}"]`)!;
                    const rect = node.getBoundingClientRect();
                    const start = new DOMPoint(rect.left, rect.top).matrixTransform(inverse);
                    const end = new DOMPoint(rect.right, rect.bottom).matrixTransform(inverse);
                    return { left: start.x, right: end.x, top: start.y, bottom: end.y };
                  }
                  const source = bounds(endpoints.source);
                  const target = bounds(endpoints.target);
                  const length = path.getTotalLength();
                  const start = path.getPointAtLength(0);
                  const end = path.getPointAtLength(length);
                  return { source, target, length, start: { x: start.x, y: start.y }, end: { x: end.x, y: end.y } };
                }, { source: source.id, target: transition.targetId });
              for (const [point, box] of [[geometry.start, geometry.source], [geometry.end, geometry.target]] as const) {
                expect(point.x).toBeGreaterThanOrEqual(box.left - 0.1);
                expect(point.x).toBeLessThanOrEqual(box.right + 0.1);
                expect(point.y).toBeGreaterThanOrEqual(box.top - 0.1);
                expect(point.y).toBeLessThanOrEqual(box.bottom + 0.1);
                expect(Math.min(Math.abs(point.x - box.left), Math.abs(point.x - box.right),
                  Math.abs(point.y - box.top), Math.abs(point.y - box.bottom))).toBeLessThan(0.1);
              }
              expect(geometry.length).toBeLessThan(
                Math.abs(geometry.start.x - geometry.end.x) + Math.abs(geometry.start.y - geometry.end.y) + 200);
            }
            const endpointDistances = await page.locator('.canvas').evaluate(canvas => {
              const pairs = [
                ['transition:21:ConfirmationSucceeded:1', 'transition:17:ConfirmationEmpty:3', false],
                ['transition:21:VerificationSucceeded:2', 'transition:21:VerificationSucceeded:3', true],
                ['transition:17:VerificationEmpty:0', 'transition:11:Examination:1', false]
              ] as const;
              return pairs.map(([first, second, source]) => {
                function endpoint(id: string) {
                  const path = canvas.querySelector<SVGPathElement>(`.svelte-flow__edge[data-id="${id}"] .svelte-flow__edge-path`)!;
                  return path.getPointAtLength(source ? 0 : path.getTotalLength());
                }
                const a = endpoint(first), b = endpoint(second);
                return Math.hypot(a.x - b.x, a.y - b.y);
              });
            });
            expect(endpointDistances.every(distance => distance >= 8)).toBe(true);
          }
          await expect(page.locator('.workspace > [role="alert"]')).toHaveCount(0);
        }
      }
    }
    await page.getByRole('checkbox', { name: 'Enable breakpoints' }).check();
    const layouts = await page.getByTestId('layout-count').innerText();
    await page.getByRole('textbox', { name: 'Find diagram element' }).fill('Ongoing');
    await page.getByRole('button', { name: 'Find', exact: true }).click();
    await expect(page.locator('.shape.focused')).toHaveCount(machine.states.filter((state: { name: string }) =>
      state.name.toLowerCase().includes('ongoing')).length);
    await page.getByRole('button', { name: 'Clear focus', exact: true }).click();
    await page.locator('.trigger-filter summary').click();
    const trigger = page.locator('.trigger-options input[type="checkbox"]').first();
    await trigger.uncheck();
    await expect(page.getByTestId('layout-count')).toHaveText(layouts);
    await page.getByRole('button', { name: 'Show all triggers', exact: true }).click();
    await page.locator('.trigger-filter summary').click();
    await expect(page.locator('.state-breakpoint')).toHaveCount(machine.states.length);
    for (const edge of machine.transitions as { id: string }[])
      await expect(page.locator('.transition-site').getByRole('button', {
        name: `Add breakpoint ${edge.id} transition.guard`, exact: true
      })).toHaveCount(1);
    const operation = page.locator('.operation-row').first();
    if (await operation.count()) {
      await operation.press('Enter');
      await expect(operation).toHaveAttribute('aria-pressed', 'true');
    }
    const collapse = page.locator('.shape .heading > .collapse-toggle').first();
    if (await collapse.count()) {
      await page.getByRole('button', { name: 'Fit View', exact: true }).click();
      await collapse.click({ force: true });
      await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
      await page.getByRole('button', { name: 'Expand all scopes', exact: true }).click();
      await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
    }
    const embedded = page.getByRole('button', { name: /^Open (Activity|Action|StateMachine) / }).first();
    if (await embedded.count()) {
      await embedded.press('Enter');
      await expect(page.locator('.canvas')).toHaveAttribute('data-layout-ready', 'true', { timeout: layoutTimeout });
      await expect(page.locator('.visualizer .toolbar strong')).not.toHaveText(name);
    }
    expect(errors).toEqual([]);
    await expect(page.locator('.workspace > [role="alert"]')).toHaveCount(0);
  });
}
