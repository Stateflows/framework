import { expect, test } from 'vitest';
import { crossingIndicators, roundedPath, routedPath } from '../../src/visualizer/edgePath.js';
import type { LayoutEdge, Point } from '../../src/visualizer/model.js';

test('renders polylines and smooth cubic routes distinctly without moving endpoints', () => {
  const points = [{ x: 0, y: 0 }, { x: 10, y: 0 }, { x: 20, y: 30 }, { x: 40, y: 30 }];
  expect(routedPath(points, 'POLYLINE')).toBe('M 0 0 L 10 0 L 20 30 L 40 30');
  const spline = routedPath(points, 'SPLINES');
  expect(spline).toContain(' C ');
  expect(spline).toMatch(/^M 0 0 .* L 40 30$/);
  expect(spline).not.toMatch(/NaN|undefined/);
  expect(routedPath([], 'SPLINES')).toBe('');
  expect(routedPath([{ x: 0, y: 0 }, { x: 40, y: 0 }], 'SPLINES')).toBe('M 0 0 L 40 0');
});

test('rounds bends while preserving transition endpoints', () => {
  expect(roundedPath([{ x: 0, y: 0 }, { x: 40, y: 0 }, { x: 40, y: 40 }]))
    .toBe('M 0 0 L 32 0 Q 40 0 40 8 L 40 40');
});

test('limits rounding to half the shortest adjacent segment', () => {
  expect(roundedPath([{ x: 0, y: 0 }, { x: 4, y: 0 }, { x: 4, y: 2 }, { x: 8, y: 2 }]))
    .toBe('M 0 0 L 3 0 Q 4 0 4 1 L 4 1 Q 4 2 5 2 L 8 2');
});

test('handles straight, duplicate and empty routes without invalid coordinates', () => {
  expect(roundedPath([])).toBe('');
  expect(roundedPath([{ x: 1, y: 2 }])).toBe('M 1 2');
  expect(roundedPath([{ x: 0, y: 0 }, { x: 0, y: 0 }, { x: 10, y: 0 }, { x: 20, y: 0 }]))
    .toBe('M 0 0 L 10 0 L 20 0');
});

function edge(id: string, points: Point[], routing: LayoutEdge['routing'] = 'ORTHOGONAL'): LayoutEdge {
  return { id, source: `${id}-source`, target: `${id}-target`, visibleSource: `${id}-source`,
    visibleTarget: `${id}-target`, hiddenEndpoints: false, label: '', kind: 'transition', paths: [points], routing };
}

test.each(['ORTHOGONAL', 'POLYLINE', 'SPLINES'] as const)('gaps one line at perpendicular crossings: %s', routing => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }], routing);
  const down = edge('down', [{ x: 100, y: -50 }, { x: 100, y: 50 }], routing);
  const crossings = crossingIndicators([across, down]);
  expect(routedPath(across.paths[0], routing, crossings.get('across')![0]))
    .toBe('M 0 0 L 200 0');
  expect(routedPath(down.paths[0], routing, crossings.get('down')![0]))
    .toBe('M 100 -50 L 100 -3 M 100 3 L 100 50');
  expect(crossingIndicators([across]).get('across')).toEqual([[]]);
});

test('does not gap parallel lines, endpoint contacts or rounded bends', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }]);
  const parallel = edge('parallel', [{ x: 0, y: 2 }, { x: 200, y: 2 }]);
  const endpoint = edge('endpoint', [{ x: 0, y: -50 }, { x: 0, y: 0 }]);
  const bend = edge('bend', [{ x: 195, y: -50 }, { x: 195, y: 0 }, { x: 250, y: 0 }]);
  for (const crossing of crossingIndicators([across, parallel, endpoint, bend]).values())
    expect(crossing).toEqual([[]]);
});

test('gaps the vertical line when the horizontal crossing is near an endpoint', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }]);
  const down = edge('down', [{ x: 40, y: -100 }, { x: 40, y: 100 }]);
  const crossings = crossingIndicators([across, down]);
  expect(routedPath(down.paths[0], down.routing, crossings.get('down')![0]))
    .toBe('M 40 -100 L 40 -3 M 40 3 L 40 100');
  expect(routedPath(across.paths[0], across.routing, crossings.get('across')![0]))
    .toBe('M 0 0 L 200 0');
});

test('leaves crossings unchanged when neither endpoint run has room for a gap', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 30, y: 0 }]);
  const down = edge('down', [{ x: 15, y: -15 }, { x: 15, y: 15 }]);
  expect([...crossingIndicators([across, down]).values()]).toEqual([[[]], [[]]]);
});

test('preserves the uninterrupted endpoint run on the other line', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }]);
  const down = edge('down', [{ x: 100, y: -12 }, { x: 100, y: 200 }]);
  const crossings = crossingIndicators([across, down]);
  expect(crossings.get('down')).toEqual([[]]);
  expect(routedPath(across.paths[0], across.routing, crossings.get('across')![0]))
    .toBe('M 0 0 L 97 0 M 103 0 L 200 0');
});

test('indicates crossings close to a rounded bend without breaking the endpoint run', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }]);
  const down = edge('down', [{ x: 40, y: -14 }, { x: 100, y: -14 }, { x: 100, y: 16 }]);
  const crossings = crossingIndicators([across, down]);
  expect(crossings.get('down')).toEqual([[]]);
  expect(routedPath(across.paths[0], across.routing, crossings.get('across')![0]))
    .toBe('M 0 0 L 97 0 M 103 0 L 200 0');
});

test('merges nearby gaps on the same line', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }]);
  const second = edge('second', [{ x: 0, y: 4 }, { x: 200, y: 4 }]);
  const down = edge('down', [{ x: 100, y: -100 }, { x: 100, y: 100 }]);
  const crossings = crossingIndicators([across, second, down]);
  expect(routedPath(down.paths[0], down.routing, crossings.get('down')![0]))
    .toBe('M 100 -100 L 100 -3 M 100 7 L 100 100');
  expect(crossings.get('across')).toEqual([[]]);
  expect(crossings.get('second')).toEqual([[]]);
});

test('extends an existing gap instead of breaking both lines at a nearby crossing', () => {
  const across = edge('across', [{ x: 0, y: 0 }, { x: 200, y: 0 }]);
  const first = edge('first', [{ x: 100, y: -12 }, { x: 100, y: 100 }]);
  const second = edge('second', [{ x: 102, y: -100 }, { x: 102, y: 100 }]);
  const crossings = crossingIndicators([across, first, second]);
  expect(routedPath(across.paths[0], across.routing, crossings.get('across')![0]))
    .toBe('M 0 0 L 97 0 M 105 0 L 200 0');
  expect(crossings.get('first')).toEqual([[]]);
  expect(crossings.get('second')).toEqual([[]]);
});

test('orders multiple crossings correctly in reversed paths', () => {
  const across = edge('across', [{ x: 300, y: 0 }, { x: 0, y: 0 }]);
  const first = edge('first', [{ x: 100, y: 50 }, { x: 100, y: -50 }]);
  const second = edge('second', [{ x: 200, y: 50 }, { x: 200, y: -50 }]);
  const crossings = crossingIndicators([first, across, second]);
  expect(routedPath(across.paths[0], across.routing, crossings.get('across')![0]))
    .toBe('M 300 0 L 0 0');
  expect(routedPath(first.paths[0], first.routing, crossings.get('first')![0]))
    .toBe('M 100 50 L 100 3 M 100 -3 L 100 -50');
});
