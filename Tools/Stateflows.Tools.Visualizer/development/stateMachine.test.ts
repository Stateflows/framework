import { describe, expect, test } from 'vitest';
import { fromAction, fromActivity, fromStateMachine, type StateMachineDefinition } from '../src/lib/adapters.js';
import { dimensions, layoutDiagram } from '../src/lib/layout.js';
import { sameBreakpointTarget, stateMachineView, transitionText, searchElements, triggerNames } from '../src/lib/stateMachine.js';
import type { DiagramDocument, LayoutEdge, LayoutNode, Point } from '../src/lib/model.js';
import { crossingIndicators, routeGeometry, routedPath, selectedTransitionStrokeWidth, transitionArrowLength } from '../src/lib/edgePath.js';
import { refineTransitionRoutes, transitionLabelSize } from '../src/lib/transitionRouting.js';

test('activity adapters retain behavior-call navigation and streaming output metadata', () => {
  const diagram = fromActivity({
    name: 'caller', version: 1, flows: [],
    nodes: [
      { id: 'call', name: 'agent', kind: 'CallBehaviorAction', parentId: null,
        pinTokenType: null, eventName: null, options: 0, behaviorType: 'AIAgent',
        behaviorName: 'embedded-agent', behaviorImplementation: 'DemoAgent', registeredForEmbedding: true },
      { id: 'output', name: 'result', kind: 'OutputPin', parentId: null,
        pinTokenType: 'AgenticMessage', eventName: null, options: 0, streamingOutput: true }
    ]
  });
  expect(diagram.nodes[0].kind).toBe('CallBehaviorAction');
  expect(diagram.nodes[0].embeddedBehavior).toEqual({ type: 'AIAgent', name: 'embedded-agent' });
  expect(diagram.nodes[0].details).toContain('call / DemoAgent');
  expect(diagram.nodes[1].details).toEqual(['AgenticMessage', 'streaming output']);
});

function routingScene(boxes: (Point & { id: string; width: number; height: number; parentId?: string })[], paths: Point[][], isLocal = true, label = '') {
  const bounds = new Map(boxes.map(box => [box.id, box]));
  const nodes: LayoutNode[] = boxes.map(box => ({
    ...box, label: box.id, kind: boxes.some(child => child.parentId === box.id) ? 'CompositeState' : 'State',
    notation: 'stateMachine', position: { x: box.x, y: box.y }, container: false, hiddenCount: 0
  }));
  const edge: LayoutEdge = { id: 'edge', source: 'source', target: 'target', visibleSource: 'source', visibleTarget: 'target',
    hiddenEndpoints: false, label, kind: 'transition', paths, isLocal };
  refineTransitionRoutes(nodes, [edge], bounds, new Map([['target', boxes.some(box => box.parentId === 'target') ? 80 : 0]]));
  return edge;
}

function pathLength(points: readonly Point[]) {
  return points.slice(1).reduce((sum, point, index) => sum + Math.hypot(point.x - points[index].x, point.y - points[index].y), 0);
}

function expectSeparatedTracks(edges: readonly LayoutEdge[]) {
  const segments = edges.flatMap(edge => edge.paths.flatMap(path =>
    routeGeometry(path, edge.routing ?? 'ORTHOGONAL').segments.map(segment => ({ id: edge.id, ...segment }))));
  for (let index = 0; index < segments.length; index++) for (const other of segments.slice(index + 1)) {
    const segment = segments[index];
    if (segment.id === other.id) continue;
    const horizontal = segment.start.y === segment.end.y;
    if (horizontal !== (other.start.y === other.end.y)) continue;
    const across = horizontal ? 'y' : 'x', along = horizontal ? 'x' : 'y';
    if (Math.abs(segment.start[across] - other.start[across]) >= selectedTransitionStrokeWidth) continue;
    const overlap = Math.min(Math.max(segment.start[along], segment.end[along]), Math.max(other.start[along], other.end[along])) -
      Math.max(Math.min(segment.start[along], segment.end[along]), Math.min(other.start[along], other.end[along]));
    expect(overlap, `${segment.id} overlaps ${other.id}`).toBeLessThanOrEqual(0.000001);
  }
}

describe('UML state machine notation', () => {
  test.each([false, true])('separates parallel tracks in simple and obstacle-search routes: obstacle=%s', obstacle => {
    const boxes = obstacle ? [
      { id: 'source', x: 0, y: 300, width: 180, height: 80 },
      { id: 'target', x: 900, y: 300, width: 180, height: 80 },
      { id: 'obstacle', x: 300, y: 0, width: 480, height: 650 }
    ] : [
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 600, y: 200, width: 180, height: 80 },
      { id: 'other-source', x: 0, y: 200, width: 180, height: 80 },
      { id: 'other-target', x: 600, y: 0, width: 180, height: 80 }
    ];
    const bounds = new Map(boxes.map(box => [box.id, box]));
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = [['source', 'target'], obstacle ? ['source', 'target'] : ['other-source', 'other-target']]
      .map(([source, target], index) => {
        const a = bounds.get(source)!, b = bounds.get(target)!;
        return { id: `edge-${index}`, source, target, visibleSource: source, visibleTarget: target,
          hiddenEndpoints: false, label: '', kind: 'transition',
          paths: [[{ x: a.x + a.width, y: a.y + a.height / 2 }, { x: b.x, y: b.y + b.height / 2 }]] };
      });
    expect(refineTransitionRoutes(nodes, edges, bounds, new Map())).toEqual([]);
    expectSeparatedTracks(edges);
    expect(edges.some(edge => edge.paths[0].length > 4)).toBe(true);
  });

  test('keeps perpendicular crossings instead of detouring otherwise straight transitions', () => {
    const boxes = [
      { id: 'left', x: 0, y: 200, width: 180, height: 80 },
      { id: 'right', x: 900, y: 200, width: 180, height: 80 },
      { id: 'top', x: 420, y: 0, width: 180, height: 80 },
      { id: 'bottom', x: 420, y: 500, width: 180, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = [
      { id: 'horizontal', source: 'left', target: 'right', visibleSource: 'left', visibleTarget: 'right',
        hiddenEndpoints: false, label: '', kind: 'transition', paths: [[{ x: 180, y: 240 }, { x: 900, y: 240 }]] },
      { id: 'vertical', source: 'top', target: 'bottom', visibleSource: 'top', visibleTarget: 'bottom',
        hiddenEndpoints: false, label: '', kind: 'transition', paths: [[{ x: 510, y: 80 }, { x: 510, y: 500 }]] }
    ];
    expect(refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map())).toEqual([]);
    expect(edges.every(edge => edge.paths[0].length === 2)).toBe(true);
    expectSeparatedTracks(edges);
    expect(crossingIndicators(edges).get('vertical')![0]).toHaveLength(1);
  });

  test('aliases the first entry breakpoint to its state header, but keeps other handlers independent', () => {
    const header = { elementId: 'state', operation: 'state.entry' };
    const first = { ...header, actionIndex: 0 };
    expect(sameBreakpointTarget(header, first)).toBe(true);
    expect(sameBreakpointTarget(first, { ...header, actionIndex: null })).toBe(true);
    expect(sameBreakpointTarget(header, { ...header, actionIndex: 1 })).toBe(false);
    expect(sameBreakpointTarget(first, { ...first, elementId: 'other' })).toBe(false);
    expect(sameBreakpointTarget({ ...header, operation: 'state.exit' },
      { ...first, operation: 'state.exit' })).toBe(false);
    expect(sameBreakpointTarget({ ...first, operation: 'state.exit' },
      { ...first, operation: 'state.exit' })).toBe(true);
  });
  test('moves state attachments away from corners even when the original route is short', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 240, height: 100 },
      { id: 'target', x: 400, y: 200, width: 240, height: 100 }
    ], [[{ x: 230, y: 100 }, { x: 230, y: 150 }, { x: 410, y: 150 }, { x: 410, y: 200 }]]);
    const path = edge.paths[0];
    for (const [point, x, y] of [[path[0], 0, 0], [path.at(-1)!, 400, 200]] as const)
      expect(Math.min(...[x, x + 240].flatMap(cx => [y, y + 100].map(cy =>
        Math.hypot(point.x - cx, point.y - cy))))).toBeGreaterThanOrEqual(24);
  });
  test('keeps a transition clear of an unrelated neighbouring state', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 600, y: 0, width: 180, height: 80 },
      { id: 'neighbour', x: 280, y: 48, width: 200, height: 80 }
    ], [[{ x: 180, y: 40 }, { x: 600, y: 40 }]]);
    for (let index = 1; index < edge.paths[0].length; index++) {
      const a = edge.paths[0][index - 1], b = edge.paths[0][index];
      expect(Math.max(a.x, b.x) > 268 && Math.min(a.x, b.x) < 492 &&
        Math.max(a.y, b.y) > 36 && Math.min(a.y, b.y) < 140).toBe(false);
    }
  });
  test('reports insufficient clearance when nearby states leave no valid departure', () => {
    const boxes = [
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 600, y: 0, width: 180, height: 80 },
      { id: 'left', x: -100, y: -100, width: 80, height: 280 },
      { id: 'right', x: 200, y: -100, width: 80, height: 280 },
      { id: 'top', x: -20, y: -100, width: 220, height: 80 },
      { id: 'bottom', x: -20, y: 100, width: 220, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edge: LayoutEdge = { id: 'edge', source: 'source', target: 'target', visibleSource: 'source',
      visibleTarget: 'target', hiddenEndpoints: false, label: '', kind: 'transition',
      paths: [[{ x: 180, y: 40 }, { x: 600, y: 40 }]] };
    expect(refineTransitionRoutes(nodes, [edge], new Map(boxes.map(box => [box.id, box])), new Map())).toEqual(['edge']);
  });
  test('normalizes exact trigger names and focuses all search matches independently of selection', () => {
    expect(triggerNames({ id: 'edge', source: 'a', label: '', kind: 'transition',
      triggers: ['Approve', 'Completion', 'Stateflows.Common.Completion'] })).toEqual(['Approve', 'default']);
    const document = stateMachineView({
      id: 'focus', name: 'Focus', family: 'stateMachine', version: 1,
      nodes: [{ id: 'a', label: 'Ready A', kind: 'State', initial: true },
        { id: 'b', label: 'Ready B', kind: 'State' }],
      edges: [{ id: 'ab', source: 'a', target: 'b', label: 'Ready', kind: 'transition' },
        { id: 'internal', source: 'a', label: 'Ready / Audit', kind: 'transition' }]
    });
    expect(searchElements(document, ' ready ')).toHaveLength(4);
    expect(searchElements(document, ' ready ')).toEqual(expect.arrayContaining(['a', 'b', 'ab']));
    expect(searchElements(document, ' ')).toEqual([]);
    expect(searchElements(document, 'missing')).toEqual([]);
  });
  test.each(['RIGHT', 'DOWN'] as const)('preserves definition order within a layer: %s', async direction => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'ordering', name: 'Ordering', family: 'stateMachine', version: 1,
      nodes: [{ id: 'start', label: 'Start', kind: 'State' },
        ...['third', 'first', 'second'].map(id => ({ id, label: id, kind: 'State' }))],
      edges: ['second', 'first', 'third'].map(id => ({
        id: `to-${id}`, source: 'start', target: id, label: '', kind: 'transition' as const
      }))
    }), { direction, stateOrdering: 'PRESERVE_DEFINITION' });
    const axis = direction === 'RIGHT' ? 'y' : 'x';
    const ordered = layout.nodes.filter(node => node.id !== 'start')
      .sort((a, b) => a.position[axis] - b.position[axis]).map(node => node.id);
    expect(ordered).toEqual(['third', 'first', 'second']);
  });
  test.each(['ORTHOGONAL', 'POLYLINE', 'SPLINES'] as const)('layouts render valid %s routes', async routing => {
    const document = stateMachineView({
      id: 'routes', name: 'Routes', family: 'stateMachine', version: 1,
      nodes: [{ id: 'a', label: 'A', kind: 'State', initial: true },
        { id: 'b', label: 'B', kind: 'State' }, { id: 'c', label: 'C', kind: 'State' }],
      edges: [{ id: 'ab', source: 'a', target: 'b', label: 'Go', kind: 'transition' },
        { id: 'ac', source: 'a', target: 'c', label: 'Skip', kind: 'transition' },
        { id: 'bc', source: 'b', target: 'c', label: 'Go', kind: 'transition' }]
    });
    const layout = await layoutDiagram(document, { routing });
    for (const edge of layout.edges) for (const points of edge.paths) {
      const path = routedPath(points, edge.routing);
      expect(path).not.toMatch(/NaN|undefined/);
      expect(path).toContain(`M ${points[0].x} ${points[0].y}`);
    }
  });
  test.each(['RIGHT', 'DOWN'] as const)('allocates centered port groups before routing parallel transitions: %s', async direction => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'port-alignment', name: 'Port alignment', family: 'stateMachine', version: 1,
      nodes: [{ id: 'a', label: 'A', kind: 'State' },
        { id: 'b', label: 'B', kind: 'State', details: ['entry / Work'] },
        { id: 'c', label: 'C', kind: 'State' }],
      edges: [
        { id: 'first', source: 'a', target: 'b', label: 'Go', kind: 'transition' },
        { id: 'second', source: 'a', target: 'b', label: 'Go', kind: 'transition' },
        { id: 'skip', source: 'a', target: 'c', label: 'Go', kind: 'transition' },
        { id: 'next', source: 'b', target: 'c', label: 'Go', kind: 'transition' }
      ]
    }), { direction });
    const crossAxis = direction === 'RIGHT' ? 'y' : 'x';
    const parallel = layout.edges.filter(edge => ['first', 'second'].includes(edge.id));
    for (const edge of parallel) {
      expect(edge.paths).toHaveLength(1);
      expect(edge.paths[0].length).toBeLessThanOrEqual(4);
    }
    expect(parallel[0].paths[0][0][crossAxis]).not.toBe(parallel[1].paths[0][0][crossAxis]);
    for (const node of layout.nodes) {
      expect({ width: node.width, height: node.height }).toEqual(dimensions(node, direction));
      const groups = new Map<number, Point[]>();
      for (const edge of layout.edges) for (const [id, point] of [
        [edge.visibleSource, edge.paths[0][0]], [edge.visibleTarget, edge.paths[0].at(-1)!]
      ] as const) if (id === node.id) {
        const distances = [Math.abs(point.x - node.position.x - node.width), Math.abs(point.y - node.position.y - node.height),
          Math.abs(point.x - node.position.x), Math.abs(point.y - node.position.y)];
        const side = distances.indexOf(Math.min(...distances));
        groups.set(side, [...(groups.get(side) ?? []), point]);
      }
      for (const [side, points] of groups) {
        const axis = side % 2 === 0 ? 'y' : 'x';
        const size = axis === 'y' ? node.height : node.width;
        expect(points.reduce((sum, point) => sum + point[axis], 0) / points.length)
          .toBeCloseTo(node.position[axis] + size / 2);
      }
    }
    for (const edge of layout.edges) {
      for (const [id, point] of [[edge.visibleSource, edge.paths[0][0]],
        [edge.visibleTarget, edge.paths.at(-1)!.at(-1)!]] as const) {
        const node = layout.nodes.find(node => node.id === id)!;
        const axis = Math.min(Math.abs(point.x - node.position.x), Math.abs(point.x - node.position.x - node.width)) < 0.1 ? 'y' : 'x';
        const span = axis === 'y' ? node.height : node.width;
        expect(point[axis]).toBeGreaterThanOrEqual(node.position[axis] + 10);
        expect(point[axis]).toBeLessThanOrEqual(node.position[axis] + span - 10);
      }
    }
  });
  test.each([
    { direction: 'RIGHT', kind: 'History', sourceOnly: false }, { direction: 'DOWN', kind: 'History', sourceOnly: false },
    { direction: 'RIGHT', kind: 'State', sourceOnly: false }, { direction: 'DOWN', kind: 'State', sourceOnly: false },
    { direction: 'RIGHT', kind: 'State', sourceOnly: true }, { direction: 'DOWN', kind: 'State', sourceOnly: true }
  ] as const)('places boundary-only $kind near its external connections: $direction, sourceOnly=$sourceOnly', async ({ direction, kind, sourceOnly }) => {
    const document = stateMachineView({
      id: 'boundary-affinity', name: 'Boundary affinity', family: 'stateMachine', version: 1,
      nodes: [
        { id: 'parent', label: 'Parent', kind: 'CompositeState', initial: !sourceOnly },
        { id: 'first', label: 'First', kind: 'State', parentId: 'parent', initial: true },
        { id: 'last', label: 'Last', kind: 'State', parentId: 'parent' },
        { id: 'target', label: 'Target', kind, parentId: 'parent' },
        { id: 'outside', label: 'Outside', kind: 'State', initial: sourceOnly }
      ],
      edges: [
        { id: 'advance', source: 'first', target: 'last', label: 'Advance', kind: 'transition' },
        { id: 'exit-first', source: sourceOnly ? 'outside' : 'first', target: sourceOnly ? 'first' : 'outside', label: 'Cross', kind: 'transition' },
        { id: 'exit-last', source: sourceOnly ? 'outside' : 'last', target: sourceOnly ? 'last' : 'outside', label: 'Cross', kind: 'transition' },
        { id: 'return', source: sourceOnly ? 'target' : 'outside', target: sourceOnly ? 'outside' : 'target', label: 'Return', kind: 'transition' }
      ]
    });
    const layout = await layoutDiagram(document, { direction });
    const axis = direction === 'RIGHT' ? 'x' : 'y';
    const span = direction === 'RIGHT' ? 'width' : 'height';
    const parent = layout.nodes.find(node => node.id === 'parent')!;
    const target = layout.nodes.find(node => node.id === 'target')!;
    const last = layout.nodes.find(node => node.id === 'last')!;
    if (!sourceOnly)
      expect(target.position[axis] + target[span]).toBeGreaterThanOrEqual(last.position[axis] + last[span]);
    const edge = layout.edges.find(edge => edge.id === 'return')!;
    const points = edge.paths.flat();
    if (sourceOnly)
      expect(Math.max(...points.map(point => point[axis]))).toBeLessThanOrEqual(parent.position[axis] + target.position[axis] + target[span]);
    else
      expect(Math.min(...points.map(point => point[axis]))).toBeGreaterThanOrEqual(parent.position[axis] + target.position[axis]);
    for (let index = 1; index < points.length; index++)
      expect(points[index].x === points[index - 1].x || points[index].y === points[index - 1].y).toBe(true);
    expect(edge.source).toBe(sourceOnly ? 'target' : 'outside');
    expect(edge.target).toBe(sourceOnly ? 'outside' : 'target');
    const outside = layout.nodes.find(node => node.id === 'outside')!;
    for (const [point, bounds] of [
      [sourceOnly ? points.at(-1)! : points[0], { ...outside.position, width: outside.width, height: outside.height }],
      [sourceOnly ? points[0] : points.at(-1)!, { x: parent.position.x + target.position.x, y: parent.position.y + target.position.y,
        width: target.width, height: target.height }]
    ] as const) {
      expect(point.x).toBeGreaterThanOrEqual(bounds.x);
      expect(point.x).toBeLessThanOrEqual(bounds.x + bounds.width);
      expect(point.y).toBeGreaterThanOrEqual(bounds.y);
      expect(point.y).toBeLessThanOrEqual(bounds.y + bounds.height);
      expect(Math.min(Math.abs(point.x - bounds.x), Math.abs(point.x - bounds.x - bounds.width),
        Math.abs(point.y - bounds.y), Math.abs(point.y - bounds.y - bounds.height))).toBeLessThan(0.1);
    }
    expect(edge.labelPosition).toBeDefined();
  });
  test.each(['ORTHOGONAL', 'POLYLINE', 'SPLINES'] as const)('backward cross-scope transitions avoid long boundary detours: %s', async routing => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'facing', name: 'Facing', family: 'stateMachine', version: 1,
      nodes: [
        { id: 'target', label: 'Target', kind: 'CompositeState', initial: true },
        { id: 'work', label: 'Work', kind: 'State', parentId: 'target', initial: true },
        { id: 'scope', label: 'Scope', kind: 'CompositeState' },
        { id: 'first', label: 'First', kind: 'State', parentId: 'scope', initial: true },
        { id: 'source', label: 'Source', kind: 'State', parentId: 'scope' },
        { id: 'done', label: 'Done', kind: 'State' }
      ],
      edges: [
        { id: 'enter', source: 'work', target: 'scope', label: 'Enter', kind: 'transition' },
        { id: 'enter-again', source: 'work', target: 'first', label: 'Enter again', kind: 'transition' },
        { id: 'advance', source: 'first', target: 'source', label: 'Advance', kind: 'transition' },
        { id: 'return', source: 'source', target: 'target', label: 'Return', kind: 'transition' },
        { id: 'finish', source: 'source', target: 'done', label: 'Finish', kind: 'transition' }
      ]
    }), { direction: 'RIGHT', routing });
    const source = layout.nodes.find(node => node.id === 'source')!;
    const scope = layout.nodes.find(node => node.id === 'scope')!;
    const target = layout.nodes.find(node => node.id === 'target')!;
    const sourcePosition = scope.position.x + source.position.x;
    const targetEnd = target.position.x + target.width;
    expect(sourcePosition).toBeGreaterThan(targetEnd);
    const edge = layout.edges.find(edge => edge.id === 'return')!;
    const points = edge.paths.flat();
    expect(pathLength(points)).toBeLessThan(2 * (sourcePosition - targetEnd));
    for (const [point, box] of [
      [points[0], { x: sourcePosition, y: scope.position.y + source.position.y, width: source.width, height: source.height }],
      [points.at(-1)!, { ...target.position, width: target.width, height: target.height }]
    ] as const) {
      expect(Math.min(Math.abs(point.x - box.x), Math.abs(point.x - box.x - box.width),
        Math.abs(point.y - box.y), Math.abs(point.y - box.y - box.height))).toBeLessThan(0.1);
    }
    expect(edge.source).toBe('source');
    expect(edge.target).toBe('target');
    expect(edge.labelPosition).toBeDefined();
    if (routing === 'ORTHOGONAL')
      for (let index = 1; index < points.length; index++)
        expect(points[index].x === points[index - 1].x || points[index].y === points[index - 1].y).toBe(true);
  });
  test('chooses source and target sides independently for diagonal transitions', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 340, y: 200, width: 180, height: 80 }
    ], [[{ x: 180, y: 40 }, { x: 280, y: 40 }, { x: 280, y: 240 }, { x: 340, y: 240 }]]);
    const path = edge.paths[0];
    expect(path[0].x === 180 && path.at(-1)!.y === 200 ||
      path[0].y === 80 && path.at(-1)!.x === 340).toBe(true);
    expect(path).toHaveLength(3);
    expect(pathLength(path)).toBeLessThanOrEqual(410);
    if (path[0].x === 180) {
      expect(path[0].y).toBe(40);
      expect(path.at(-1)!.x).toBeGreaterThanOrEqual(350);
    } else {
      expect(path[0].x).toBeGreaterThanOrEqual(10);
      expect(path.at(-1)!.y).toBeLessThanOrEqual(270);
    }
  });
  test('centers a straight transition on both state borders when space permits', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 400, y: 0, width: 180, height: 80 }
    ], [[{ x: 180, y: 10 }, { x: 400, y: 10 }]]);
    expect(edge.paths[0]).toEqual([{ x: 180, y: 40 }, { x: 400, y: 40 }]);
  });
  test('centers ports on a shared side even when their routes head in opposite directions', () => {
    const boxes = [
      { id: 'source', x: 400, y: 300, width: 240, height: 80 },
      { id: 'left', x: -400, y: 0, width: 180, height: 80 },
      { id: 'right', x: 1400, y: 0, width: 180, height: 80 },
      { id: 'left-blocker', x: 300, y: 295, width: 95, height: 100 },
      { id: 'right-blocker', x: 645, y: 295, width: 95, height: 100 },
      { id: 'bottom-blocker', x: 400, y: 385, width: 240, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = [
      { id: 'left-edge', source: 'source', target: 'left', visibleSource: 'source', visibleTarget: 'left',
        hiddenEndpoints: false, label: '', kind: 'transition',
        paths: [[{ x: 410, y: 300 }, { x: 410, y: 180 }, { x: -310, y: 180 }, { x: -310, y: 80 }]] },
      { id: 'right-edge', source: 'source', target: 'right', visibleSource: 'source', visibleTarget: 'right',
        hiddenEndpoints: false, label: '', kind: 'transition',
        paths: [[{ x: 630, y: 300 }, { x: 630, y: 180 }, { x: 1490, y: 180 }, { x: 1490, y: 80 }]] }
    ];
    refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map());
    const ports = edges.map(edge => edge.paths[0][0]).sort((a, b) => a.x - b.x);
    expect(ports.every(point => point.y === 300)).toBe(true);
    expect(ports[1].x - ports[0].x).toBeGreaterThanOrEqual(12);
    expect(ports[0].x).toBeGreaterThanOrEqual(500);
    expect(ports[1].x).toBeLessThanOrEqual(540);
  });
  test('keeps both rendered endpoint runs clear of the first bend', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 400, y: 200, width: 180, height: 80 }
    ], [[{ x: 180, y: 40 }, { x: 240, y: 40 }, { x: 240, y: 190 },
      { x: 490, y: 190 }, { x: 490, y: 200 }]]);
    const path = edge.paths[0];
    expect(path.length).toBeGreaterThan(2);
    expect(pathLength(path.slice(0, 2)) - 8).toBeGreaterThanOrEqual(2 * transitionArrowLength);
    expect(pathLength(path.slice(-2)) - 8).toBeGreaterThanOrEqual(2 * transitionArrowLength);
    const [start, afterStart] = path;
    const beforeEnd = path.at(-2)!, end = path.at(-1)!;
    expect(start.x === afterStart.x || start.y === afterStart.y).toBe(true);
    expect(end.x === beforeEnd.x || end.y === beforeEnd.y).toBe(true);
  });
  test.each(['ORTHOGONAL', 'POLYLINE', 'SPLINES'] as const)('keeps self-loop endpoints clear: %s', async routing => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'loop', name: 'Loop', family: 'stateMachine', version: 1,
      nodes: [{ id: 'state', label: 'State', kind: 'State' }],
      edges: [{ id: 'loop', source: 'state', target: 'state', label: '', kind: 'transition' }]
    }), { routing });
    const path = layout.edges.find(edge => edge.id === 'loop')!.paths[0];
    const bendAllowance = routing === 'SPLINES' ? 32 : routing === 'ORTHOGONAL' ? 8 : 0;
    for (const oriented of [path, [...path].reverse()]) {
      const run = pathLength(oriented.slice(0, 2));
      const radius = Math.min(bendAllowance, run / 2, pathLength(oriented.slice(1, 3)) / 2);
      expect(run - radius).toBeGreaterThanOrEqual(2 * transitionArrowLength);
    }
  });
  test('centers parallel ports independently of label positions', () => {
    const boxes = [
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 600, y: 0, width: 180, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    function scene(labelY: number, labels = ['Short', 'Longer caption']) {
      const edges: LayoutEdge[] = labels.map((label, index) => ({
        id: `edge-${index}`, source: 'source', target: 'target', visibleSource: 'source', visibleTarget: 'target',
        hiddenEndpoints: false, label, kind: 'transition', labelPosition: { x: 300 + index * 180, y: labelY },
        paths: [[{ x: 180, y: 20 + index * 12 }, { x: 600, y: 20 + index * 12 }]]
      }));
      refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map());
      return edges;
    }
    const edges = scene(40);
    const otherLabels = scene(-60);
    const otherLengths = scene(40, ['A much longer transition caption', 'Go']);
    const ports = edges.map(edge => edge.paths[0][0].y).sort((a, b) => a - b);
    expect(ports[1] - ports[0]).toBeGreaterThanOrEqual(12);
    expect((ports[0] + ports[1]) / 2).toBeCloseTo(40);
    expect(otherLabels.map(edge => edge.paths[0][0].y).sort((a, b) => a - b)).toEqual(ports);
    expect(otherLengths.map(edge => edge.paths)).toEqual(edges.map(edge => edge.paths));
    for (const edge of edges) {
      expect(edge.paths[0]).toHaveLength(2);
      expect(edge.labelPosition).toBeDefined();
      const { width, height } = transitionLabelSize(edge);
      const label = edge.labelPosition!;
      for (const line of edges.map(other => other.paths[0]))
        expect(label.y + height / 2 <= line[0].y || label.y - height / 2 >= line[0].y ||
          label.x + width / 2 <= line[0].x || label.x - width / 2 >= line[1].x).toBe(true);
    }
    const [a, b] = edges;
    const aSize = transitionLabelSize(a), bSize = transitionLabelSize(b);
    expect(Math.abs(a.labelPosition!.x - b.labelPosition!.x) >= (aSize.width + bSize.width) / 2 ||
      Math.abs(a.labelPosition!.y - b.labelPosition!.y) >= (aSize.height + bSize.height) / 2).toBe(true);
  });
  test('finds clear label space beyond nearby obstructed candidates', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 80, width: 40, height: 40 },
      { id: 'target', x: 600, y: 80, width: 40, height: 40 },
      { id: 'upper', x: -500, y: -400, width: 1600, height: 480 },
      { id: 'lower', x: -500, y: 120, width: 1600, height: 480 }
    ], [[{ x: 40, y: 100 }, { x: 600, y: 100 }]], true, 'A constrained transition');
    const label = edge.labelPosition!;
    const { width, height } = transitionLabelSize(edge);
    for (const box of [
      { x: -500, y: -400, width: 1600, height: 480 },
      { x: -500, y: 120, width: 1600, height: 480 }
    ]) {
      expect(label.x + width / 2 <= box.x || label.x - width / 2 >= box.x + box.width ||
        label.y + height / 2 <= box.y || label.y - height / 2 >= box.y + box.height).toBe(true);
    }
  });
  test('widens an external boundary U-turn and leaves room before each turn', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 500, height: 400 },
      { id: 'target', parentId: 'source', x: 24, y: 200, width: 180, height: 80 }
    ], [[{ x: 0, y: 240 }, { x: -8, y: 240 }, { x: -8, y: 242 }, { x: 24, y: 242 }]], false);
    const path = edge.paths[0];
    expect(path).toHaveLength(4);
    expect(pathLength(path.slice(0, 2))).toBeGreaterThanOrEqual(20);
    expect(pathLength(path.slice(-2))).toBeGreaterThanOrEqual(20);
    expect(pathLength(path.slice(1, 3))).toBeGreaterThanOrEqual(20);
  });
  test.each([true, false])('uses nearby ancestor borders while preserving locality: local=%s', isLocal => {
    const edge = routingScene([
      { id: 'target', x: 0, y: 0, width: 500, height: 400 },
      { id: 'source', parentId: 'target', x: 200, y: 300, width: 180, height: 42 }
    ], [isLocal
      ? [{ x: 380, y: 321 }, { x: 480, y: 321 }, { x: 480, y: 200 }, { x: 0, y: 200 }]
      : [{ x: 380, y: 321 }, { x: 524, y: 321 }, { x: 524, y: 424 }, { x: 250, y: 424 }, { x: 250, y: 400 }]
    ], isLocal);
    const path = edge.paths[0];
    expect(pathLength(path)).toBeLessThan(isLocal ? 110 : 220);
    expect(path.some(point => point.x < 0 || point.x > 500 || point.y < 0 || point.y > 400)).toBe(!isLocal);
    expect(path.at(-1)!.y).toBe(400);
    for (let index = 1; index < path.length; index++)
      expect(path[index].x === path[index - 1].x || path[index].y === path[index - 1].y).toBe(true);
  });
  test('independent attachments route around intervening states', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 500, y: 200, width: 180, height: 80 },
      { id: 'blocker', x: 200, y: -40, width: 260, height: 260 }
    ], [[{ x: 180, y: 40 }, { x: 184, y: 40 }, { x: 184, y: -60 }, { x: 700, y: -60 },
      { x: 700, y: 300 }, { x: 480, y: 300 }, { x: 480, y: 240 }, { x: 500, y: 240 }]]);
    const path = edge.paths[0];
    expect(pathLength(path)).toBeLessThan(800);
    for (let index = 1; index < path.length; index++) {
      const a = path[index - 1], b = path[index];
      expect(Math.max(a.x, b.x) > 200 && Math.min(a.x, b.x) < 460 &&
        Math.max(a.y, b.y) > -40 && Math.min(a.y, b.y) < 220).toBe(false);
    }
  });
  test('uses obstacle search when simple routes are blocked, without changing centered ports', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 600, y: 0, width: 180, height: 80 },
      { id: 'blocker', x: 260, y: -120, width: 80, height: 240 }
    ], [[{ x: 180, y: 40 }, { x: 600, y: 40 }]]);
    const path = edge.paths[0];
    expect(path[0]).toEqual({ x: 180, y: 40 });
    expect(path.at(-1)).toEqual({ x: 600, y: 40 });
    expect(path.some(point => point.y <= -132 || point.y >= 132)).toBe(true);
    for (let index = 1; index < path.length; index++) {
      const a = path[index - 1], b = path[index];
      expect(a.x === b.x || a.y === b.y).toBe(true);
      expect(Math.max(a.x, b.x) > 248 && Math.min(a.x, b.x) < 352 &&
        Math.max(a.y, b.y) > -132 && Math.min(a.y, b.y) < 132).toBe(false);
    }
  });
  test('keeps ports centered when a narrow gap would require off-center attachments', () => {
    const edge = routingScene([
      { id: 'source', x: 0, y: 0, width: 180, height: 42 },
      { id: 'target', x: 0, y: 200, width: 180, height: 80 },
      { id: 'blocker', x: 60, y: 62, width: 120, height: 80 }
    ], [[{ x: 180, y: 21 }, { x: 210, y: 21 }, { x: 210, y: 180 },
      { x: 20, y: 180 }, { x: 20, y: 200 }]]);
    const start = edge.paths[0][0], end = edge.paths[0].at(-1)!;
    expect([0, 180]).toContain(start.x);
    expect(start.y).toBe(21);
    expect(end).toEqual({ x: start.x, y: 240 });
    expect(pathLength(edge.paths[0])).toBeLessThan(280);
    for (let index = 1; index < edge.paths[0].length; index++) {
      const a = edge.paths[0][index - 1], b = edge.paths[0][index];
      expect(Math.max(a.x, b.x) > 48 && Math.min(a.x, b.x) < 192 &&
        Math.max(a.y, b.y) > 50 && Math.min(a.y, b.y) < 154).toBe(false);
    }
  });
  test('places captions in clear space beside short ancestor transitions', () => {
    const edge = routingScene([
      { id: 'target', x: 0, y: 0, width: 500, height: 400 },
      { id: 'source', parentId: 'target', x: 200, y: 300, width: 180, height: 42 }
    ], [[{ x: 380, y: 321 }, { x: 480, y: 321 }, { x: 480, y: 200 }, { x: 0, y: 200 }]], true, 'Again');
    expect(pathLength(edge.paths[0])).toBeLessThan(110);
    expect(edge.labelPosition).toBeDefined();
    const label = edge.labelPosition!;
    expect(label.y - 10).toBeGreaterThanOrEqual(80);
    expect(label.x + 42 <= 200 || label.x - 42 >= 380 || label.y + 10 <= 300 || label.y - 10 >= 342).toBe(true);
  });
  test('rerouted parallel transitions retain distinct border ports', () => {
    const boxes = [
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 340, y: 200, width: 180, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = ['first', 'second'].map((id, index) => ({
      id, source: 'source', target: 'target', visibleSource: 'source', visibleTarget: 'target', hiddenEndpoints: false,
      label: '', kind: 'transition', paths: [[{ x: 180, y: 30 + index * 10 }, { x: 280, y: 30 + index * 10 },
        { x: 280, y: 230 + index * 10 }, { x: 340, y: 230 + index * 10 }]]
    }));
    refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map());
    for (const edge of edges) expect(pathLength(edge.paths[0])).toBeLessThan(440);
    expect(edges[0].paths[0][0]).not.toEqual(edges[1].paths[0][0]);
    expect(edges[0].paths[0].at(-1)).not.toEqual(edges[1].paths[0].at(-1));
  });
  test.each([false, true])('separates nearby ports on opposite sides of a boundary: reversed=%s', reversed => {
    const boxes = [
      { id: 'shared', x: 0, y: 0, width: 500, height: 400 },
      { id: 'inside', parentId: 'shared', x: 200, y: 300, width: 180, height: 42 },
      { id: 'outside', x: 200, y: 450, width: 180, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = ['inside', 'outside'].map((other, index) => {
      const points = index === 0 ? [{ x: 250, y: 342 }, { x: 250, y: 400 }]
        : [{ x: 254, y: 400 }, { x: 254, y: 450 }];
      const source = (index === 0) !== reversed ? other : 'shared';
      const target = source === 'shared' ? other : 'shared';
      return { id: other, source, target, visibleSource: source, visibleTarget: target, hiddenEndpoints: false,
        label: '', kind: 'transition', isLocal: index === 0, paths: [reversed ? points.reverse() : points] };
    });
    refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map());
    const ports = edges.map(edge => edge.visibleSource === 'shared' ? edge.paths[0][0] : edge.paths[0].at(-1)!);
    expect(Math.hypot(ports[0].x - ports[1].x, ports[0].y - ports[1].y)).toBeGreaterThanOrEqual(10);
    for (const edge of edges) expect(pathLength(edge.paths[0])).toBeLessThan(120);
  });
  test('avoids a nearby parallel track instead of merely avoiding exact overlap', () => {
    const boxes = [
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 500, y: 0, width: 180, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = [
      { id: 'straight', source: 'source', target: 'target', visibleSource: 'source', visibleTarget: 'target',
        hiddenEndpoints: false, label: '', kind: 'transition', paths: [[{ x: 180, y: 40 }, { x: 500, y: 40 }]] },
      { id: 'detour', source: 'source', target: 'target', visibleSource: 'source', visibleTarget: 'target',
        hiddenEndpoints: false, label: '', kind: 'transition', paths: [[{ x: 180, y: 44 }, { x: 210, y: 44 },
          { x: 210, y: 200 }, { x: 470, y: 200 }, { x: 470, y: 44 }, { x: 500, y: 44 }]] }
    ];
    refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map());
    const path = edges[1].paths[0];
    const track = edges[0].paths[0];
    expect(pathLength(path)).toBeLessThan(400);
    let crowdedLength = 0;
    for (let index = 1; index < path.length; index++) {
      const a = path[index - 1], b = path[index];
      for (let other = 1; other < track.length; other++) {
        const c = track[other - 1], d = track[other];
        if (a.y === b.y && c.y === d.y && Math.abs(a.y - c.y) < 8)
          crowdedLength += Math.max(0, Math.min(Math.max(c.x, d.x), Math.max(a.x, b.x)) -
            Math.max(Math.min(c.x, d.x), Math.min(a.x, b.x)));
      }
    }
    expect(crowdedLength).toBeLessThan(40);
  });
  test('separates crowded straight transitions even when both were already shortest', () => {
    const boxes = [
      { id: 'source', x: 0, y: 0, width: 180, height: 80 },
      { id: 'target', x: 500, y: 0, width: 180, height: 80 }
    ];
    const nodes: LayoutNode[] = boxes.map(box => ({ ...box, label: box.id, kind: 'State', notation: 'stateMachine',
      position: { x: box.x, y: box.y }, container: false, hiddenCount: 0 }));
    const edges: LayoutEdge[] = [40, 44].map((y, index) => ({
      id: `edge-${index}`, source: 'source', target: 'target', visibleSource: 'source', visibleTarget: 'target',
      hiddenEndpoints: false, label: '', kind: 'transition', paths: [[{ x: 180, y }, { x: 500, y }]]
    }));
    refineTransitionRoutes(nodes, edges, new Map(boxes.map(box => [box.id, box])), new Map());
    expect(Math.abs(edges[0].paths[0][0].y - edges[1].paths[0][0].y)).toBeGreaterThanOrEqual(8);
  });
  test('shows an action as an opaque implementation rather than an invented graph', async () => {
    const document = fromAction({ name: 'Machine.Done.do', version: 1, implementation: 'CompletionAudit' });
    expect(document.family).toBe('action');
    expect(document.nodes).toEqual([{ id: 'Machine.Done.do', label: 'CompletionAudit', kind: 'Action',
      details: ['C# action implementation'] }]);
    expect(document.edges).toEqual([]);
    const layout = await layoutDiagram(document);
    expect(layout.nodes).toHaveLength(1);
    expect(layout.edges).toEqual([]);
  });

  test.each(['RIGHT', 'DOWN'] as const)('junction routes meet the circle rather than an invisible margin: %s', async direction => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'junction', name: 'Junction', family: 'stateMachine', version: 1,
      nodes: [{ id: 'before', label: 'Before', kind: 'State' },
        { id: 'junction', label: 'Junction', kind: 'Junction' },
        { id: 'after', label: 'After', kind: 'State' }],
      edges: [{ id: 'in', source: 'before', target: 'junction', label: '', kind: 'transition' },
        { id: 'out', source: 'junction', target: 'after', label: '', kind: 'transition' }]
    }), { direction });
    const junction = layout.nodes.find(node => node.kind === 'Junction')!;
    expect(junction.width).toBe(30);
    expect(junction.height).toBe(30);
    for (const point of [layout.edges[0].paths.at(-1)!.at(-1)!, layout.edges[1].paths[0][0]])
      expect(Math.hypot(point.x - junction.position.x - 15, point.y - junction.position.y - 15)).toBeCloseTo(15);
  });

  test.each(['RIGHT', 'DOWN'] as const)('initial arrows meet the visible circle: %s', async direction => {
    const document = stateMachineView({
      id: 'initial', name: 'Initial', family: 'stateMachine', version: 1,
      nodes: [{ id: 'state', label: 'State', kind: 'State', initial: true }], edges: []
    });
    const layout = await layoutDiagram(document, { direction });
    const initial = layout.nodes.find(node => node.kind === 'Initial')!;
    expect(initial.width).toBe(30);
    expect(initial.height).toBe(30);
    const start = layout.edges[0].paths[0][0];
    expect(Math.hypot(start.x - initial.position.x - initial.width / 2,
      start.y - initial.position.y - initial.height / 2)).toBeCloseTo(15);
    const path = layout.edges[0].paths[0];
    expect(pathLength(path.slice(-2)) - (path.length > 2 ? 8 : 0)).toBeGreaterThanOrEqual(39.0625);
  });

  test.each(['RIGHT', 'DOWN'] as const)('nested initial arrows remain straight with endpoint clearance: %s', async direction => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'nested-initial', name: 'Nested initial', family: 'stateMachine', version: 1,
      nodes: [{ id: 'parent', label: 'Parent', kind: 'CompositeState' },
        { id: 'state', label: 'State', kind: 'State', parentId: 'parent', initial: true }],
      edges: []
    }), { direction });
    const initial = layout.nodes.find(node => node.kind === 'Initial')!;
    const path = layout.edges.find(edge => edge.visibleSource === initial.id)!.paths[0];
    expect(path).toHaveLength(2);
    expect(pathLength(path)).toBeGreaterThanOrEqual(2 * transitionArrowLength);
  });

  test.each(['RIGHT', 'DOWN'] as const)('aligns initial and target centers in a crowded scope: %s', async direction => {
    const layout = await layoutDiagram(stateMachineView({
      id: 'initial-alignment', name: 'Initial alignment', family: 'stateMachine', version: 1,
      nodes: [
        { id: 'parent', label: 'Parent', kind: 'CompositeState' },
        { id: 'state', label: 'Initial target', kind: 'CompositeState', parentId: 'parent', initial: true },
        { id: 'child', label: 'Child', kind: 'State', parentId: 'state', initial: true, details: ['entry / Work'] },
        { id: 'other', label: 'Other', kind: 'State', parentId: 'parent' }
      ],
      edges: [{ id: 'next', source: 'state', target: 'other', label: 'Next', kind: 'transition' }]
    }), { direction });
    const axis = direction === 'RIGHT' ? 'y' : 'x';
    const size = direction === 'RIGHT' ? 'height' : 'width';
    for (const initial of layout.nodes.filter(node => node.kind === 'Initial')) {
      const transition = layout.edges.find(edge => edge.visibleSource === initial.id)!;
      const target = layout.nodes.find(node => node.id === transition.visibleTarget)!;
      expect(initial.position[axis] + initial[size] / 2)
        .toBeCloseTo(target.position[axis] + target[size] / 2);
      expect(transition.paths[0]).toHaveLength(2);
    }
  });

  test('uses trigger [guard] / effect and preserves Boolean expression grouping', () => {
    expect(transitionText({ triggers: ['Approve'], guards: 2, effects: 2, isElse: false,
      guardNames: ['Allowed', '(Ready || !Blocked)'], effectNames: ['Audit', 'Notify'] }))
      .toBe('Approve [Allowed && (Ready || !Blocked)] / Audit; Notify');
    expect(transitionText({ triggers: ['Completion'], guards: 0, effects: 0, isElse: false })).toBe('');
    expect(transitionText({ triggers: ['Completion'], guards: 0, effects: 1, isElse: true, effectNames: ['Audit'] }))
      .toBe('[else] / Audit');
    expect(transitionText({ triggers: ['Refresh'], guards: 1, effects: 1, isElse: false }))
      .toBe('Refresh [guard] / effect');
  });

  test('flattens a sole region and creates initial pseudostates at every nesting level', () => {
    const definition: StateMachineDefinition = {
      name: 'UML', version: 1, initialStateId: 'Outer',
      states: [
        { id: 'Outer', name: 'Outer', kind: 'CompositeState', regionId: null,
          initializeActions: 2, finalizeActions: 1, entryActions: 2, exitActions: 1,
          initializeNames: ['OuterState', 'InitializeWork'], finalizeNames: ['OuterState'],
          stateType: 'OuterState', entryNames: ['OuterState', 'Audit'], exitNames: ['Cleanup'],
          deferredEvents: ['Pause', 'Finish', 'Cancel'], behaviorType: 'Activity', behaviorName: 'UML.Outer.do', behaviorImplementation: 'Work',
          deferrals: [{ trigger: 'Pause', guards: [] }, { trigger: 'Finish', guards: ['Deny'] },
            { trigger: 'Cancel', guards: ['Allowed', '(!Blocked || guard)'] }] },
        { id: 'Inner', name: 'Inner', kind: 'State', regionId: 'region',
          initializeActions: 0, finalizeActions: 0, entryActions: 0, exitActions: 0,
          deferredEvents: [], behaviorType: null, behaviorName: null }
      ],
      regions: [{ id: 'region', stateId: 'Outer', index: 0, initialStateId: 'Inner', historyStateId: null }],
      transitions: [{ id: 'internal', sourceId: 'Outer', targetId: null,
        triggers: ['Refresh'], isElse: false, isLocal: true, guards: 0, effects: 1, effectNames: ['Update'] }]
    };
    const document = fromStateMachine(definition);
    expect(document.nodes.filter(node => node.entryBreakpoint).map(node => node.id)).toEqual(['Outer', 'Inner']);
    expect(document.nodes.filter(node => node.kind === 'Initial').every(node => !node.entryBreakpoint)).toBe(true);
    expect(document.nodes.some(node => node.kind === 'Region')).toBe(false);
    expect(document.nodes.find(node => node.id === 'Inner')?.parentId).toBe('Outer');
    expect(document.nodes.find(node => node.id === 'Outer')?.details)
      .toEqual(['initialization / onInitialization()', 'initialization / InitializeWork', 'entry / onEntry()',
        'entry / Audit', 'exit / Cleanup', 'finalization / onFinalization()', 'Pause / defer', 'Finish [Deny] / defer',
        'Cancel [Allowed && (!Blocked || guard)] / defer', 'do / Work', 'Refresh / Update']);
    expect(document.nodes.find(node => node.id === 'Outer')?.embeddedBehavior)
      .toEqual({ type: 'Activity', name: 'UML.Outer.do' });
    const operations = document.nodes.find(node => node.id === 'Outer')!.operations!;
    const entries = operations.filter(operation => operation.target.operation === 'state.entry');
    expect(entries).toHaveLength(2);
    expect(new Set(entries.map(operation => operation.selectionId)).size).toBe(2);
    expect(new Set(entries.map(operation => operation.id)).size).toBe(2);
    expect(entries.map(operation => operation.target.actionIndex)).toEqual([0, 1]);
    expect(operations.find(operation => operation.target.operation === 'state.do')?.embeddedBehavior)
      .toEqual({ type: 'Activity', name: 'UML.Outer.do' });
    expect(operations.at(-1)?.target).toEqual({ elementId: 'internal', operation: 'transition.effect' });
    const initials = document.nodes.filter(node => node.kind === 'Initial');
    expect(initials).toHaveLength(2);
    expect(initials.map(node => node.parentId)).toEqual([undefined, 'Outer']);
    expect(initials.every(node => node.label === '')).toBe(true);
    expect(initials.every(node => node.selectable === false)).toBe(true);
    expect(document.edges.filter(edge => edge.label === '').every(edge => edge.selectable === false)).toBe(true);
    expect(document.nodes.every(node => !node.initial)).toBe(true);
    expect(document.edges.filter(edge => edge.label === '').map(edge => edge.target)).toEqual(['Outer', 'Inner']);
    expect(document.edges.find(edge => edge.id === 'internal')?.target).toBeUndefined();
  });

  test('operation-only documents preserve rows and legacy detail rows do not invent breakpoints', async () => {
    const layout = await layoutDiagram({
      id: 'operations', name: 'Operations', family: 'stateMachine', version: 1,
      nodes: [{ id: 'state', label: 'State', kind: 'State', notation: 'stateMachine',
        operations: [{ id: 'entry-0', selectionId: 'entry', label: 'entry / Work', target: { elementId: 'state', operation: 'state.entry' } }] },
        { id: 'legacy', label: 'Legacy', kind: 'State', notation: 'stateMachine', details: ['entry / Legacy'] }],
      edges: []
    });
    expect(layout.nodes.find(node => node.id === 'state')?.details).toEqual(['entry / Work']);
    expect(layout.nodes.find(node => node.id === 'legacy')?.operations?.[0].breakpointable).toBe(false);
  });

  test.each(['Action', 'Activity', 'StateMachine'])('retains embedded %s identity without a bottom icon gutter', async type => {
    const embeddedBehavior = { type, name: `Machine.Work.${type}`, version: 2 };
    const document = stateMachineView({
      id: 'embedded', name: 'Embedded', family: 'stateMachine', version: 1,
      nodes: [{ id: 'state', label: 'State', kind: 'State', details: ['do / Work'], embeddedBehavior }], edges: []
    });
    for (const presentation of [{}, { collapsedIds: ['state'] }, { collapsedOperationIds: ['state'] }]) {
      const layout = await layoutDiagram(document, presentation);
      expect(layout.nodes[0].embeddedBehavior).toEqual(embeddedBehavior);
      expect(layout.nodes[0].height).toBe('collapsedIds' in presentation ? 42 : 80);
    }
  });

  test('orthogonal states no longer reserve a bottom icon gutter', async () => {
    const document = stateMachineView({
      id: 'embedded-parallel', name: 'Embedded parallel', family: 'stateMachine', version: 1,
      nodes: [
        { id: 'parent', label: 'Parent', kind: 'OrthogonalState', embeddedBehavior: { type: 'Activity', name: 'Work' } },
        ...['left', 'right'].flatMap(id => [
          { id, label: id, kind: 'Region', parentId: 'parent' },
          { id: `${id}-state`, label: 'State', kind: 'State', parentId: id }
        ])
      ], edges: []
    });
    for (const collapsedIds of [[], ['left'], ['left', 'right']]) {
      const layout = await layoutDiagram(document, { collapsedIds });
      const parent = layout.nodes.find(node => node.id === 'parent')!;
      for (const region of layout.nodes.filter(node => node.kind === 'Region')) {
        expect(region.position.y + region.height).toBeLessThanOrEqual(parent.height - 1.5);
        expect(region.height).toBeGreaterThanOrEqual(38);
        if (collapsedIds.includes(region.id)) expect(region.height).toBe(38);
      }
    }
  });

  test('retains multiple orthogonal regions and sizes all operation lines above children', async () => {
    const document = stateMachineView({
      id: 'orthogonal', name: 'Orthogonal', version: 1, family: 'stateMachine',
      nodes: [
        { id: 'state', label: 'Parallel', kind: 'OrthogonalState', details: Array.from({ length: 8 }, (_, i) => `entry / Action${i}`) },
        ...['left', 'right'].flatMap(id => [
          { id, label: id, kind: 'Region', parentId: 'state' },
          { id: `${id}-state`, label: 'Pending', kind: 'State', parentId: id, initial: true }
        ])
      ], edges: []
    });
    expect(document.nodes.filter(node => node.kind === 'Region')).toHaveLength(2);
    const layout = await layoutDiagram(document);
    const state = document.nodes.find(node => node.id === 'state')!;
    expect(dimensions(state).height).toBeGreaterThan(8 * 18 + 38);
    for (const region of layout.nodes.filter(node => node.kind === 'Region'))
      expect(region.position.y).toBeGreaterThanOrEqual(dimensions(state).height);
    expect(layout.edges).toHaveLength(2);
    const parent = layout.nodes.find(node => node.id === 'state')!;
    const regions = layout.nodes.filter(node => node.kind === 'Region').sort((a, b) => a.position.y - b.position.y);
    for (const region of regions) {
      expect(region.position.x).toBe(1.5);
      expect(region.width).toBe(parent.width - 3);
    }
    expect(regions[0].regionSeparator).toBe(false);
    expect(regions[1].regionSeparator).toBe(true);
    expect(regions[0].position.y + regions[0].height).toBe(regions[1].position.y);
    expect(regions[1].position.y + regions[1].height).toBe(parent.height - 1.5);

    const collapsed = await layoutDiagram(document, { collapsedIds: ['left'] });
    expect(collapsed.nodes.some(node => node.id === 'left-state')).toBe(false);
    expect(collapsed.nodes.some(node => node.id === 'right-state')).toBe(true);
    expect(collapsed.nodes.find(node => node.id === 'left')?.hiddenCount).toBe(2);
    expect(collapsed.nodes.find(node => node.id === 'left')!.height).toBeLessThan(regions[0].height);
    expect((await layoutDiagram(document)).nodes).toEqual(layout.nodes);
    const collapsedWork = await layoutDiagram(document, { collapsedOperationIds: ['state'] });
    const workState = collapsedWork.nodes.find(node => node.id === 'state')!;
    expect(workState.operationsCollapsed).toBe(true);
    expect(workState.details).toEqual(state.details);
    expect(workState.height).toBeLessThan(parent.height);
    expect(collapsedWork.nodes.some(node => node.id === 'left-state')).toBe(true);
    expect(collapsedWork.nodes.filter(node => node.kind === 'Region')[0].position.y).toBe(80);
    const collapsedSubstates = await layoutDiagram(document, { collapsedSubstateIds: ['state'] });
    expect(collapsedSubstates.nodes).toEqual(layout.nodes);
    expect(collapsedSubstates.nodes[0].hasSubstatesCompartment).toBe(false);
    for (const collapsedIds of [['left'], ['right'], ['left', 'right']]) {
      const compact = await layoutDiagram(document, { collapsedIds });
      for (const id of collapsedIds)
        expect(compact.nodes.find(node => node.id === id)!.height).toBeCloseTo(38);
    }
    const collapsedState = await layoutDiagram(document, { collapsedIds: ['state'] });
    expect(collapsedState.nodes.map(node => node.id)).toEqual(['state']);
    expect(collapsedState.nodes[0].height).toBe(42);
  });

  test.each([
    { direction: 'RIGHT', nested: false }, { direction: 'DOWN', nested: false },
    { direction: 'RIGHT', nested: true }, { direction: 'DOWN', nested: true }
  ] as const)('distinguishes local and external ancestor transitions: $direction, nested=$nested', async ({ direction, nested }) => {
    for (const isLocal of [true, false]) {
      for (const fromParent of [true, false]) {
        const document = stateMachineView({
          id: 'ancestor', name: 'Ancestor', family: 'stateMachine', version: 1,
          nodes: [
            ...(nested ? [{ id: 'outer', label: 'Outer', kind: 'CompositeState' }] : []),
            { id: 'parent', label: 'Parent', kind: 'CompositeState', parentId: nested ? 'outer' : undefined },
            { id: 'child', label: 'Child', kind: 'State', parentId: 'parent' }
          ],
          edges: [{ id: 'edge', source: fromParent ? 'parent' : 'child', target: fromParent ? 'child' : 'parent',
            label: 'Trigger', kind: 'transition', isLocal }]
        });
        const layout = await layoutDiagram(document, { direction });
        const parent = layout.nodes.find(node => node.id === 'parent')!;
        const outer = layout.nodes.find(node => node.id === 'outer');
        const origin = { x: parent.position.x + (outer?.position.x ?? 0),
          y: parent.position.y + (outer?.position.y ?? 0) };
        const points = layout.edges[0].paths.flat();
        const outside = points.some(point => point.x < origin.x - 0.1 ||
          point.x > origin.x + parent.width + 0.1 || point.y < origin.y - 0.1 ||
          point.y > origin.y + parent.height + 0.1);
        expect(outside).toBe(!isLocal);
        const child = layout.nodes.find(node => node.id === 'child')!;
        const bounds = {
          parent: { ...origin, width: parent.width, height: parent.height },
          child: { x: origin.x + child.position.x, y: origin.y + child.position.y,
            width: child.width, height: child.height }
        };
        for (const [point, box] of [
          [points[0], fromParent ? bounds.parent : bounds.child],
          [points.at(-1)!, fromParent ? bounds.child : bounds.parent]
        ] as const) {
          expect(point.x).toBeGreaterThanOrEqual(box.x - 0.1);
          expect(point.y).toBeGreaterThanOrEqual(box.y - 0.1);
          expect(point.x).toBeLessThanOrEqual(box.x + box.width + 0.1);
          expect(point.y).toBeLessThanOrEqual(box.y + box.height + 0.1);
          expect(Math.min(Math.abs(point.x - box.x), Math.abs(point.x - box.x - box.width),
            Math.abs(point.y - box.y), Math.abs(point.y - box.y - box.height))).toBeLessThan(0.1);
        }
        for (let index = 1; index < points.length; index++)
          expect(points[index].x === points[index - 1].x || points[index].y === points[index - 1].y).toBe(true);
        expect(layout.edges[0].id).toBe('edge');
        expect(layout.edges[0].labelPosition).toBeDefined();
        expect(layout.nodes.map(node => node.id)).toEqual(nested ? ['outer', 'parent', 'child'] : ['parent', 'child']);
        if (outer) {
          for (const point of points) {
            expect(point.x).toBeGreaterThanOrEqual(outer.position.x);
            expect(point.y).toBeGreaterThanOrEqual(outer.position.y);
            expect(point.x).toBeLessThanOrEqual(outer.position.x + outer.width);
            expect(point.y).toBeLessThanOrEqual(outer.position.y + outer.height);
          }
        }
        const collapsed = await layoutDiagram(document, { direction, collapsedIds: ['parent'] });
        expect(collapsed.nodes.map(node => node.id)).toEqual(nested ? ['outer', 'parent'] : ['parent']);
        expect(collapsed.edges).toEqual([]);
      }
    }
  });

  test('single substate compartments and event-only states collapse without changing their definitions', async () => {
    const document = stateMachineView({
      id: 'compartments', name: 'Compartments', family: 'stateMachine', version: 1,
      nodes: [
        { id: 'parent', label: 'Parent', kind: 'CompositeState', details: ['entry / ParentAction'] },
        { id: 'child', label: 'Child', kind: 'State', parentId: 'parent', details: ['entry / ChildAction'] }
      ], edges: []
    });
    const layout = await layoutDiagram(document, { collapsedSubstateIds: ['parent'] });
    expect(layout.nodes.map(node => node.id)).toEqual(['parent']);
    expect(layout.nodes[0].substatesCollapsed).toBe(true);
    expect(layout.nodes[0].hasSubstatesCompartment).toBe(true);
    expect(layout.nodes[0].details).toEqual(['entry / ParentAction']);
    const collapsed = await layoutDiagram(document, { collapsedIds: ['child'] });
    expect(collapsed.nodes.find(node => node.id === 'child')!.height).toBe(42);
    expect(collapsed.nodes.find(node => node.id === 'child')!.details).toEqual(['entry / ChildAction']);
  });

  test.each([true, false])('ancestor transition locality survives a hidden descendant: local=%s', async isLocal => {
    const document = stateMachineView({
      id: 'hidden', name: 'Hidden descendant', family: 'stateMachine', version: 1,
      nodes: [
        { id: 'parent', label: 'Parent', kind: 'CompositeState' },
        { id: 'branch', label: 'Branch', kind: 'CompositeState', parentId: 'parent' },
        { id: 'leaf', label: 'Leaf', kind: 'State', parentId: 'branch' }
      ],
      edges: [{ id: 'edge', source: 'parent', target: 'leaf', kind: 'transition', label: 'Trigger', isLocal }]
    });
    const layout = await layoutDiagram(document, { collapsedIds: ['branch'] });
    const parent = layout.nodes.find(node => node.id === 'parent')!;
    const edge = layout.edges[0];
    expect(edge.source).toBe('parent');
    expect(edge.target).toBe('leaf');
    expect(edge.visibleTarget).toBe('branch');
    expect(edge.hiddenEndpoints).toBe(true);
    expect(edge.paths.flat().some(point => point.x < parent.position.x ||
      point.x > parent.position.x + parent.width || point.y < parent.position.y ||
      point.y > parent.position.y + parent.height)).toBe(!isLocal);
  });

  test.each(['RIGHT', 'DOWN'] as const)('fork and join bars are perpendicular to flow: %s', async direction => {
    const document: DiagramDocument = {
      id: 'bars', name: 'Bars', family: 'stateMachine', version: 1,
      nodes: ['Fork', 'Join'].map(kind => ({ id: kind, label: kind, kind })),
      edges: [{ id: 'flow', source: 'Fork', target: 'Join', kind: 'transition', label: '' }]
    };
    const layout = await layoutDiagram(document, { direction });
    for (const node of layout.nodes) {
      expect(node.width).toBe(direction === 'RIGHT' ? 18 : 100);
      expect(node.height).toBe(direction === 'RIGHT' ? 100 : 18);
    }
    const path = layout.edges[0].paths[0];
    if (direction === 'RIGHT') expect(path.at(-1)!.x).toBeGreaterThan(path[0].x);
    else expect(path.at(-1)!.y).toBeGreaterThan(path[0].y);
  });

  test('does not alter activities or collide with registered identities', () => {
    const document: DiagramDocument = {
      id: 'ids', name: 'IDs', version: 1, family: 'stateMachine',
      nodes: [{ id: 'first', label: 'First', kind: 'State', initial: true },
        { id: '["uml-initial","first"]', label: 'Existing', kind: 'State' }], edges: []
    };
    const view = stateMachineView(document);
    expect(new Set([...view.nodes, ...view.edges].map(item => item.id)).size).toBe(view.nodes.length + view.edges.length);
    const activity = { ...document, family: 'activity' as const };
    expect(stateMachineView(activity)).toBe(activity);
  });

  test.each(['RIGHT', 'DOWN'] as const)('compartments preserve cross-region routing: %s', async direction => {
    const document = stateMachineView({
      id: 'cross-regions', name: 'Cross regions', version: 1, family: 'stateMachine',
      nodes: [
        { id: 'parallel', label: 'Parallel', kind: 'OrthogonalState' },
        { id: 'left', label: 'Left', kind: 'Region', parentId: 'parallel' },
        { id: 'right', label: 'Right', kind: 'Region', parentId: 'parallel' },
        { id: 'left-state', label: 'Left state', kind: 'State', parentId: 'left' },
        { id: 'right-state', label: 'Right state', kind: 'State', parentId: 'right' },
        { id: 'outside', label: 'Outside', kind: 'State' }
      ],
      edges: [
        { id: 'cross', source: 'left-state', target: 'right-state', label: 'Cross', kind: 'transition' },
        { id: 'enter', source: 'outside', target: 'left-state', label: 'Enter', kind: 'transition' },
        { id: 'exit', source: 'right-state', target: 'outside', label: 'Exit', kind: 'transition' }
      ]
    });
    for (const collapsedIds of [[], ['left'], ['left', 'right']]) {
      const layout = await layoutDiagram(document, { direction, collapsedIds });
      const byId = new Map(layout.nodes.map(node => [node.id, node]));
      for (const node of layout.nodes) {
        if (!node.parentId) continue;
        const parent = byId.get(node.parentId)!;
        expect(node.position.x).toBeGreaterThanOrEqual(0);
        expect(node.position.y).toBeGreaterThanOrEqual(0);
        expect(node.position.x + node.width).toBeLessThanOrEqual(parent.width + 0.1);
        expect(node.position.y + node.height).toBeLessThanOrEqual(parent.height + 0.1);
      }
      expect(layout.edges.map(edge => edge.id).sort()).toEqual(['cross', 'enter', 'exit']);
      function absoluteBounds(id: string) {
        const node = byId.get(id)!;
        const bounds = { ...node.position, width: node.width, height: node.height };
        let parentId = node.parentId;
        while (parentId) {
          const parent = byId.get(parentId)!;
          bounds.x += parent.position.x; bounds.y += parent.position.y;
          parentId = parent.parentId;
        }
        return bounds;
      }
      for (const edge of layout.edges) {
        for (const [id, point] of [
          [edge.visibleSource, edge.paths[0][0]],
          [edge.visibleTarget, edge.paths.at(-1)!.at(-1)!]
        ] as const) {
          const bounds = absoluteBounds(id);
          expect(point.x).toBeGreaterThanOrEqual(bounds.x - 0.1);
          expect(point.y).toBeGreaterThanOrEqual(bounds.y - 0.1);
          expect(point.x).toBeLessThanOrEqual(bounds.x + bounds.width + 0.1);
          expect(point.y).toBeLessThanOrEqual(bounds.y + bounds.height + 0.1);
          if (byId.get(edge.visibleSource)?.kind !== 'Region' || byId.get(edge.visibleTarget)?.kind !== 'Region')
            expect(Math.min(Math.abs(point.x - bounds.x), Math.abs(point.x - bounds.x - bounds.width),
              Math.abs(point.y - bounds.y), Math.abs(point.y - bounds.y - bounds.height))).toBeLessThan(0.1);
        }
      }
    }
  });
});
