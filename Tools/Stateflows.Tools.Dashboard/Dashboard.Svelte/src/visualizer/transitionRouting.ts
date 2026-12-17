import type { DiagramEdge, LayoutEdge, LayoutNode, Point } from './model.js';
import { minimumEndpointRun, orthogonalCornerRadius, routeGeometry, selectedTransitionStrokeWidth, splineCornerRadius } from './edgePath.js';

type Bounds = Point & { width: number; height: number };
type Port = { point: Point; stub: Point; direction: number; side: number };
type QueueEntry = { state: number; cost: number; estimate: number };
type Obstacle = { id: string; box: Bounds };
type RouteGeometry = { ancestor?: string; scope: Bounds; obstacles: Obstacle[] };
const vectors = [{ x: 1, y: 0 }, { x: 0, y: 1 }, { x: -1, y: 0 }, { x: 0, y: -1 }];
const clearance = 8;
export const neighbourClearance = 12;
export const trackSpacing = 12;
const bendCost = 64;
const trackClearance = selectedTransitionStrokeWidth;

type Track = { coordinate: number; min: number; max: number; owner: string };
type RouteShape = ReturnType<typeof routeGeometry>;

class RouteTracks {
  private horizontal = new Map<number, Track[]>();
  private vertical = new Map<number, Track[]>();
  private corners = new Map<string, string>();

  private cornerKey(shape: RouteShape, index: number) {
    const corner = shape.corners[index]!, control = shape.route[index];
    return [corner.start.x, corner.start.y, control.x, control.y, corner.end.x, corner.end.y]
      .map(value => Math.round(value * 1_000_000)).join(':');
  }

  add(path: readonly Point[], owner: string, routing: LayoutEdge['routing'] = 'ORTHOGONAL') {
    const shape = routeGeometry(path, routing);
    shape.corners.forEach((corner, index) => {
      if (corner) this.corners.set(this.cornerKey(shape, index), owner);
    });
    for (const { start: a, end: b } of shape.segments) {
      const horizontal = a.y === b.y;
      const coordinate = horizontal ? a.y : a.x;
      const min = Math.min(horizontal ? a.x : a.y, horizontal ? b.x : b.y);
      const max = Math.max(horizontal ? a.x : a.y, horizontal ? b.x : b.y);
      if (min === max) continue;
      const tracks = horizontal ? this.horizontal : this.vertical;
      const key = Math.floor(coordinate / trackClearance);
      const bucket = tracks.get(key) ?? [];
      bucket.push({ coordinate, min, max, owner });
      tracks.set(key, bucket);
    }
  }

  overlaps(a: Point, b: Point, owner: string) {
    const horizontal = a.y === b.y;
    const coordinate = horizontal ? a.y : a.x;
    const min = Math.min(horizontal ? a.x : a.y, horizontal ? b.x : b.y);
    const max = Math.max(horizontal ? a.x : a.y, horizontal ? b.x : b.y);
    const tracks = horizontal ? this.horizontal : this.vertical;
    const key = Math.floor(coordinate / trackClearance);
    for (let bucket = key - 1; bucket <= key + 1; bucket++)
      if (tracks.get(bucket)?.some(track => track.owner !== owner &&
          Math.abs(track.coordinate - coordinate) < trackClearance - 0.000001 &&
          Math.min(max, track.max) - Math.max(min, track.min) > 0.000001)) return true;
    return false;
  }

  overlapsShape(shape: RouteShape, owner: string) {
    return shape.segments.some(({ start, end }) => this.overlaps(start, end, owner)) ||
      shape.corners.some((corner, index) => {
        const previous = corner && this.corners.get(this.cornerKey(shape, index));
        return previous !== undefined && previous !== owner;
      });
  }

  detours(scope: Bounds, xs: number[], ys: number[], owner: string) {
    function extend(tracks: Map<number, Track[]>, initial: number[], horizontal: boolean) {
      const low = horizontal ? scope.y : scope.x, high = low + (horizontal ? scope.height : scope.width);
      const start = horizontal ? scope.x : scope.y, end = start + (horizontal ? scope.width : scope.height);
      const coordinates = new Set(initial), pending = [...initial], visited = new Set<number>();
      // Inspect added offsets too, without importing unrelated tracks into the grid.
      for (let index = 0; index < pending.length; index++) {
        const coordinate = pending[index], key = Math.floor(coordinate / trackClearance);
        for (let bucket = key - 1; bucket <= key + 1; bucket++) for (const track of tracks.get(bucket) ?? []) {
          if (track.owner === owner || visited.has(track.coordinate) || track.max < start || track.min > end ||
              Math.abs(coordinate - track.coordinate) >= trackClearance) continue;
          visited.add(track.coordinate);
          for (const offset of [-trackClearance - 1, trackClearance + 1]) {
            const next = track.coordinate + offset;
            if (next < low || next > high || coordinates.has(next)) continue;
            coordinates.add(next);
            pending.push(next);
          }
        }
      }
      return [...coordinates].sort((a, b) => a - b);
    }
    return [extend(this.vertical, xs, false), extend(this.horizontal, ys, true)];
  }
}

function cornerMargin(size: number) {
  return Math.min(24, Math.max(10, size / 8), size / 4);
}

export function transitionLabelSize(edge: Pick<DiagramEdge, 'label' | 'parts'>) {
  return { width: edge.label.length * 7 + 48 + (edge.parts && !edge.parts.trigger ? 70 : 0), height: 20 };
}

function expand(box: Bounds, amount: number): Bounds {
  return { x: box.x - amount, y: box.y - amount, width: box.width + 2 * amount, height: box.height + 2 * amount };
}

function inside(point: Point, box: Bounds) {
  return point.x > box.x + 0.000001 && point.x < box.x + box.width - 0.000001 &&
    point.y > box.y + 0.000001 && point.y < box.y + box.height - 0.000001;
}

function intersects(start: Point, end: Point, box: Bounds) {
  if (start.x === end.x)
    return start.x > box.x + 0.000001 && start.x < box.x + box.width - 0.000001 &&
      Math.max(start.y, end.y) > box.y + 0.000001 && Math.min(start.y, end.y) < box.y + box.height - 0.000001;
  if (start.y === end.y)
    return start.y > box.y + 0.000001 && start.y < box.y + box.height - 0.000001 &&
      Math.max(start.x, end.x) > box.x + 0.000001 && Math.min(start.x, end.x) < box.x + box.width - 0.000001;
  return false;
}

function simplify(points: readonly Point[]) {
  const result: Point[] = [];
  for (const point of points) {
    const last = result.at(-1), previous = result.at(-2);
    if (last?.x === point.x && last.y === point.y) continue;
    if (previous && last &&
        (last.x - previous.x) * (point.y - last.y) === (last.y - previous.y) * (point.x - last.x) &&
        (last.x - previous.x) * (point.x - last.x) + (last.y - previous.y) * (point.y - last.y) > 0)
      result.pop();
    result.push(point);
  }
  return result;
}

function length(points: readonly Point[]) {
  return points.slice(1).reduce((sum, point, index) =>
    sum + Math.hypot(point.x - points[index].x, point.y - points[index].y), 0);
}

function endpointLength(edge: LayoutEdge) {
  const radius = edge.routing === 'SPLINES' ? splineCornerRadius : edge.routing === 'POLYLINE' ? 0 : orthogonalCornerRadius;
  return minimumEndpointRun + Math.min(minimumEndpointRun, radius);
}

function stateEndpoint(node: LayoutNode) {
  return !['Region', 'Initial', 'Final', 'FinalState', 'Choice', 'Junction', 'History', 'Decision', 'Merge', 'Fork', 'Join']
    .includes(node.kind);
}

function neighbourBlockers(edge: LayoutEdge, nodes: readonly LayoutNode[], ancestors: (id: string) => string[]) {
  const source = ancestors(edge.visibleSource), target = ancestors(edge.visibleTarget);
  const relevant = new Set([...source, ...target]);
  const endpointSubtrees = new Set([
    ...(!target.slice(1).includes(edge.visibleSource) ? [edge.visibleSource] : []),
    ...(!source.slice(1).includes(edge.visibleTarget) ? [edge.visibleTarget] : [])
  ]);
  return new Set(nodes.filter(node => !relevant.has(node.id) &&
    !ancestors(node.id).slice(1).some(id => endpointSubtrees.has(id))).map(node => node.id));
}

function routingContext(
  nodes: readonly LayoutNode[], edges: readonly LayoutEdge[], bounds: ReadonlyMap<string, Bounds>,
  headers: ReadonlyMap<string, number>
) {
  const nodeMap = new Map(nodes.map(node => [node.id, node]));
  const ancestry = new Map<string, string[]>();
  function ancestors(id: string) {
    const cached = ancestry.get(id);
    if (cached) return cached;
    const result = [id];
    let parent = nodeMap.get(id)?.parentId;
    while (parent) { result.push(parent); parent = nodeMap.get(parent)?.parentId; }
    ancestry.set(id, result);
    return result;
  }
  const all = [...bounds.values()];
  const left = Math.min(...all.map(box => box.x)), top = Math.min(...all.map(box => box.y));
  const outer = expand({
    x: left, y: top, width: Math.max(...all.map(box => box.x + box.width)) - left,
    height: Math.max(...all.map(box => box.y + box.height)) - top
  }, 2 * minimumEndpointRun + clearance);
  const geometry = new Map<string, RouteGeometry>();
  for (const edge of edges) {
    const source = ancestors(edge.visibleSource), target = ancestors(edge.visibleTarget);
    const ancestor = source.slice(1).includes(edge.visibleTarget) ? edge.visibleTarget
      : target.slice(1).includes(edge.visibleSource) ? edge.visibleSource : undefined;
    const common = source.find(id => target.includes(id) &&
      (edge.visibleSource !== edge.visibleTarget || id !== edge.visibleSource) && (edge.isLocal || id !== ancestor));
    const relevant = new Set([...source, ...target]);
    const blockers = neighbourBlockers(edge, nodes, ancestors);
    // Region dividers are passable; their child states remain obstacles.
    for (const node of nodes) if (node.kind === 'Region') blockers.delete(node.id);
    for (const id of [edge.visibleSource, edge.visibleTarget])
      if (id !== ancestor && nodeMap.get(id)!.kind !== 'Region') blockers.add(id);
    const obstacles: Obstacle[] = [];
    for (const node of nodes) {
      if (ancestors(node.id).slice(1).some(id => blockers.has(id))) continue;
      const box = bounds.get(node.id)!;
      if (blockers.has(node.id))
        obstacles.push({ id: node.id, box: expand(box, relevant.has(node.id) ? clearance : neighbourClearance) });
      else if (headers.get(node.id))
        obstacles.push({ id: node.id, box: expand({ ...box, height: headers.get(node.id)! }, clearance) });
    }
    geometry.set(edge.id, { ancestor, scope: common ? bounds.get(common)! : outer, obstacles });
  }
  return { nodeMap, geometry };
}

function sideOf(point: Point, box: Bounds) {
  const distances = [Math.abs(point.x - box.x - box.width), Math.abs(point.y - box.y - box.height),
    Math.abs(point.x - box.x), Math.abs(point.y - box.y)];
  return distances.indexOf(Math.min(...distances));
}

function movePort(port: Port, point: Point) {
  const distance = length([port.point, port.stub]);
  port.point = point;
  port.stub = { x: point.x + vectors[port.direction].x * distance, y: point.y + vectors[port.direction].y * distance };
}

function within(point: Point, box: Bounds) {
  return point.x >= box.x && point.x <= box.x + box.width && point.y >= box.y && point.y <= box.y + box.height;
}

function eligible(port: Port, geometry: RouteGeometry) {
  return within(port.point, geometry.scope) && within(port.stub, geometry.scope) &&
    !geometry.obstacles.some(item => inside(port.stub, item.box));
}

function validRoute(path: readonly Point[], start: Port, end: Port, edge: LayoutEdge, geometry: RouteGeometry, tracks?: RouteTracks) {
  if (path.length < 2 || path.some(point => !within(point, geometry.scope))) return false;
  if (tracks?.overlapsShape(routeGeometry(path, edge.routing ?? 'ORTHOGONAL'), edge.id)) return false;
  const first = path[1], last = path.at(-2)!;
  if ((first.x - start.point.x) * vectors[start.direction].x + (first.y - start.point.y) * vectors[start.direction].y <= 0 ||
      (last.x - end.point.x) * vectors[end.direction].x + (last.y - end.point.y) * vectors[end.direction].y <= 0) return false;
  for (let index = 1; index < path.length; index++) {
    const a = path[index - 1], b = path[index], previous = path[index - 2];
    if (a.x !== b.x && a.y !== b.y) return false;
    if (previous && (a.x - previous.x) * (b.x - a.x) + (a.y - previous.y) * (b.y - a.y) < 0) return false;
    if (geometry.obstacles.some(item =>
      !(index === 1 && item.id === edge.visibleSource) &&
      !(index === path.length - 1 && item.id === edge.visibleTarget) && intersects(a, b, item.box))) return false;
  }
  return true;
}

function simpleRoutes(start: Port, end: Port, lane = 0, detours = false) {
  const a = start.stub, b = end.stub;
  const paths = [[start.point, end.point],
    [start.point, a, { x: b.x, y: a.y }, b, end.point],
    [start.point, a, { x: a.x, y: b.y }, b, end.point]];
  const middleX = (a.x + b.x) / 2 + lane, middleY = (a.y + b.y) / 2 + lane;
  const offsets = detours ? [-trackSpacing, -trackClearance - 1, trackClearance + 1, trackSpacing] : [];
  for (const x of [middleX, ...offsets.map(offset => middleX + offset),
    Math.min(a.x, b.x) - trackSpacing, Math.max(a.x, b.x) + trackSpacing])
    paths.push([start.point, a, { x, y: a.y }, { x, y: b.y }, b, end.point]);
  for (const y of [middleY, ...offsets.map(offset => middleY + offset),
    Math.min(a.y, b.y) - trackSpacing, Math.max(a.y, b.y) + trackSpacing])
    paths.push([start.point, a, { x: a.x, y }, { x: b.x, y }, b, end.point]);
  return paths.map(simplify);
}

function directRoute(start: Port, end: Port, edge: LayoutEdge, geometry: RouteGeometry, lane = 0, tracks?: RouteTracks) {
  let best: Point[] | undefined;
  let cost = Infinity;
  for (const path of simpleRoutes(start, end, lane, !!tracks)) {
    const score = length(path);
    if (best && (path.length > best.length || path.length === best.length && score >= cost) ||
        !validRoute(path, start, end, edge, geometry, tracks)) continue;
    const minimum = path.length === 2 ? minimumEndpointRun : endpointLength(edge);
    if (length(path.slice(0, 2)) + 0.000001 < Math.min(minimum, length([start.point, start.stub])) ||
        length(path.slice(-2)) + 0.000001 < Math.min(minimum, length([end.point, end.stub]))) continue;
    cost = score;
    best = path;
  }
  return best;
}

function obstacleRoute(start: Port, end: Port, edge: LayoutEdge, geometry: RouteGeometry, tracks: RouteTracks) {
  if (tracks.overlaps(start.point, start.stub, edge.id) || tracks.overlaps(end.point, end.stub, edge.id)) return;
  const { scope } = geometry;
  const blocked = geometry.obstacles.map(item => item.box).filter(box =>
    box.x <= scope.x + scope.width && box.x + box.width >= scope.x &&
    box.y <= scope.y + scope.height && box.y + box.height >= scope.y);
  const [xs, ys] = tracks.detours(scope, [...new Set([scope.x, scope.x + scope.width, start.stub.x, end.stub.x,
    ...blocked.flatMap(box => [box.x, box.x + box.width])].filter(x => x >= scope.x && x <= scope.x + scope.width))]
    .sort((a, b) => a - b), [...new Set([scope.y, scope.y + scope.height, start.stub.y, end.stub.y,
    ...blocked.flatMap(box => [box.y, box.y + box.height])].filter(y => y >= scope.y && y <= scope.y + scope.height))]
    .sort((a, b) => a - b), edge.id);
  const vertex = (point: Point) => ys.indexOf(point.y) * xs.length + xs.indexOf(point.x);
  const pointAt = (id: number) => ({ x: xs[id % xs.length], y: ys[Math.floor(id / xs.length)] });
  const target = vertex(end.stub), initial = vertex(start.stub) * 4 + start.direction;
  const costs = new Float64Array(xs.length * ys.length * 4).fill(Infinity);
  const parents = new Int32Array(costs.length).fill(-1);
  const segments = new Uint8Array(xs.length * ys.length * 2);
  const queue = new RouteQueue();
  const heuristic = (point: Point) => Math.abs(point.x - end.stub.x) + Math.abs(point.y - end.stub.y);
  costs[initial] = 0;
  queue.push({ state: initial, cost: 0, estimate: heuristic(start.stub) });
  let entry: QueueEntry | undefined;
  while ((entry = queue.pop())) {
    if (entry.cost !== costs[entry.state]) continue;
    const id = Math.floor(entry.state / 4), direction = entry.state % 4;
    const current = pointAt(id);
    if (id === target && direction !== end.direction) {
      const route = [end.point, end.stub];
      let state = entry.state;
      while (parents[state] !== -1) {
        state = parents[state];
        route.push(pointAt(Math.floor(state / 4)));
      }
      route.push(start.point);
      const path = simplify(route.reverse());
      if (validRoute(path, start, end, edge, geometry, tracks)) return path;
    }
    for (let nextDirection = 0; nextDirection < 4; nextDirection++) {
      if (nextDirection === (direction + 2) % 4) continue;
      const vector = vectors[nextDirection];
      const x = id % xs.length + vector.x, y = Math.floor(id / xs.length) + vector.y;
      if (x < 0 || x >= xs.length || y < 0 || y >= ys.length) continue;
      const nextId = y * xs.length + x, next = pointAt(nextId);
      const segmentId = Math.min(id, nextId) * 2 + nextDirection % 2;
      if (!segments[segmentId]) segments[segmentId] =
        blocked.some(box => intersects(current, next, box)) || tracks.overlaps(current, next, edge.id) ? 1 : 2;
      if (segments[segmentId] === 1) continue;
      const state = nextId * 4 + nextDirection;
      const cost = entry.cost + length([current, next]) + (nextDirection === direction ? 0 : bendCost);
      if (cost >= costs[state]) continue;
      costs[state] = cost;
      parents[state] = entry.state;
      queue.push({ state, cost, estimate: cost + heuristic(next) });
    }
  }
}

export function refineTransitionRoutes(
  nodes: readonly LayoutNode[], edges: readonly LayoutEdge[], bounds: ReadonlyMap<string, Bounds>,
  headers: ReadonlyMap<string, number>
): string[] {
  const { nodeMap, geometry } = routingContext(nodes, edges, bounds, headers);
  const plans: { edge: LayoutEdge; start: Port; end: Port }[] = [];
  const failed: string[] = [];
  for (const edge of edges) {
    const originalStart = edge.paths[0]?.[0], originalEnd = edge.paths.at(-1)?.at(-1);
    if (!originalStart || !originalEnd || edge.paths.some(path => path.length < 2 ||
        path.some(point => !Number.isFinite(point.x) || !Number.isFinite(point.y))))
      throw new Error(`Layout produced invalid coordinates for ${edge.id}`);
    const scene = geometry.get(edge.id)!;
    function ports(id: string, current: Point, next: Point, fixed: boolean): Port[] {
      const box = bounds.get(id)!;
      const region = nodeMap.get(id)!.kind === 'Region';
      const distance = stateEndpoint(nodeMap.get(id)!) ? endpointLength(edge) : clearance;
      const candidates = (fixed && !region ? [sideOf(current, box)] : [0, 1, 2, 3]).map(side => {
        const point = fixed && !region ? current : {
          x: side === 0 ? box.x + box.width : side === 2 ? box.x : box.x + box.width / 2,
          y: side === 1 ? box.y + box.height : side === 3 ? box.y : box.y + box.height / 2
        };
        const direction = id === scene.ancestor && edge.isLocal ? (side + 2) % 4 : side;
        return { point, stub: { x: point.x + vectors[direction].x * distance,
          y: point.y + vectors[direction].y * distance }, direction, side };
      });
      if (region) {
        const direction = next.x === current.x ? (next.y > current.y ? 1 : 3) : (next.x > current.x ? 0 : 2);
        candidates.unshift({ point: current, stub: { x: current.x + vectors[direction].x * distance,
          y: current.y + vectors[direction].y * distance }, direction, side: sideOf(current, box) });
      }
      return candidates;
    }
    const starts = ports(edge.visibleSource, originalStart, edge.paths[0][1], !stateEndpoint(nodeMap.get(edge.visibleSource)!));
    const ends = ports(edge.visibleTarget, originalEnd, edge.paths.at(-1)!.at(-2)!, !stateEndpoint(nodeMap.get(edge.visibleTarget)!) ||
      nodeMap.get(edge.visibleSource)!.kind === 'Initial');
    let preferred: { edge: LayoutEdge; start: Port; end: Port } | undefined;
    let fallback: typeof preferred;
    let best = Infinity, estimate = Infinity;
    for (const source of starts) for (const target of ends) {
      const start = { ...source }, end = { ...target };
      if (edge.visibleSource === edge.visibleTarget && start.side === end.side) {
        const axis = start.side % 2 === 0 ? 'y' : 'x';
        const box = bounds.get(edge.visibleSource)!;
        const size = axis === 'y' ? box.height : box.width;
        const offset = Math.min(trackSpacing / 2, size / 2 - cornerMargin(size));
        movePort(start, { ...start.point, [axis]: start.point[axis] - offset });
        movePort(end, { ...end.point, [axis]: end.point[axis] + offset });
      }
      if (!eligible(start, scene) || !eligible(end, scene)) continue;
      const path = directRoute(start, end, edge, scene);
      const score = path ? length(path) + Math.max(0, path.length - 2) * bendCost : Infinity;
      if (score < best) { best = score; preferred = { edge, start, end }; }
      const distance = Math.abs(start.stub.x - end.stub.x) + Math.abs(start.stub.y - end.stub.y);
      if (distance < estimate) { estimate = distance; fallback = { edge, start, end }; }
    }
    const plan = preferred ?? fallback;
    if (plan) plans.push(plan);
    else failed.push(edge.id);
  }
  type Attachment = { port: Port; projection: number; fixed: boolean };
  const groups = new Map<string, { box: Bounds; ports: Attachment[] }>();
  for (const { edge, start, end } of plans) for (const [id, otherId, port] of [
    [edge.visibleSource, edge.visibleTarget, start], [edge.visibleTarget, edge.visibleSource, end]
  ] as const) {
    if (!stateEndpoint(nodeMap.get(id)!)) continue;
    const other = bounds.get(otherId)!;
    const key = JSON.stringify([id, port.side]);
    const group = groups.get(key) ?? { box: bounds.get(id)!, ports: [] };
    group.ports.push({ port, projection: port.side % 2 === 0 ? other.y + other.height / 2 : other.x + other.width / 2,
      fixed: port === end && nodeMap.get(edge.visibleSource)!.kind === 'Initial' });
    groups.set(key, group);
  }
  for (const { box, ports } of groups.values()) {
    ports.sort((a, b) => a.projection - b.projection);
    const vertical = ports[0].port.side % 2 === 0, axis = vertical ? 'y' : 'x';
    const size = vertical ? box.height : box.width, middle = box[axis] + size / 2;
    const movable = ports.filter(item => !item.fixed), pinned = ports.length !== movable.length;
    const count = pinned ? 2 * Math.ceil(movable.length / 2) + 1 : movable.length;
    const spacing = count > 1 ? Math.min(trackSpacing, (size - 2 * cornerMargin(size)) / (count - 1)) : 0;
    const coordinates = pinned ? movable.map((_, index) =>
      middle + (index % 2 ? 1 : -1) * (Math.floor(index / 2) + 1) * spacing).sort((a, b) => a - b)
      : movable.map((_, index) => middle + (index - (count - 1) / 2) * spacing);
    movable.forEach(({ port }, index) => movePort(port, { ...port.point, [axis]: coordinates[index] }));
  }
  const ordered = [...plans].sort((a, b) => Number(nodeMap.get(b.edge.visibleSource)!.kind === 'Initial') -
    Number(nodeMap.get(a.edge.visibleSource)!.kind === 'Initial'));
  function routePlans(order: typeof plans) {
    const tracks = new RouteTracks(), failures: string[] = [];
    for (const { edge, start, end } of plans) for (const port of [start, end]) {
      const run = Math.min(minimumEndpointRun, length([port.point, port.stub]));
      tracks.add([port.point, { x: port.point.x + vectors[port.direction].x * run,
        y: port.point.y + vectors[port.direction].y * run }], edge.id);
    }
    for (const { edge, start, end } of order) {
      const scene = geometry.get(edge.id)!;
      const box = bounds.get(edge.visibleSource)!;
      const lane = start.side % 2 === 0 ? start.point.y - box.y - box.height / 2 : start.point.x - box.x - box.width / 2;
      const path = eligible(start, scene) && eligible(end, scene)
        ? directRoute(start, end, edge, scene, lane, tracks) ?? obstacleRoute(start, end, edge, scene, tracks) : undefined;
      if (path) {
        edge.paths = [path];
        tracks.add(path, edge.id, edge.routing);
      } else failures.push(edge.id);
    }
    return failures;
  }
  let routeFailures = routePlans(ordered);
  if (routeFailures.length) {
    const blocked = new Set(routeFailures);
    routeFailures = routePlans([...ordered].sort((a, b) =>
      Number(nodeMap.get(b.edge.visibleSource)!.kind === 'Initial') -
      Number(nodeMap.get(a.edge.visibleSource)!.kind === 'Initial') ||
      Number(blocked.has(b.edge.id)) - Number(blocked.has(a.edge.id))));
  }
  failed.push(...routeFailures);
  if (!failed.length) placeTransitionLabels(nodes, edges, bounds, headers);
  return failed;
}

function placeTransitionLabels(
  nodes: readonly LayoutNode[], edges: readonly LayoutEdge[], bounds: ReadonlyMap<string, Bounds>,
  headers: ReadonlyMap<string, number>
): void {
  const nodeMap = new Map(nodes.map(node => [node.id, node]));
  const ancestry = new Map<string, string[]>();
  function ancestors(id: string) {
    const cached = ancestry.get(id);
    if (cached) return cached;
    const result = [id];
    let parent = nodeMap.get(id)?.parentId;
    while (parent) { result.push(parent); parent = nodeMap.get(parent)?.parentId; }
    ancestry.set(id, result);
    return result;
  }
  const all = [...bounds.values()];
  const left = Math.min(...all.map(box => box.x)), top = Math.min(...all.map(box => box.y));
  const outer = expand({
    x: left, y: top, width: Math.max(...all.map(box => box.x + box.width)) - left,
    height: Math.max(...all.map(box => box.y + box.height)) - top
  }, Math.max(256, ...edges.map(edge => transitionLabelSize(edge).width / 2 + 40)));
  const segments = edges.flatMap(edge => edge.paths.flatMap(path =>
    path.slice(1).map((end, index) => ({ start: path[index], end }))));
  const placed: Bounds[] = [];
  const labeled = edges.filter(edge => edge.label || edge.parts)
    .sort((a, b) => transitionLabelSize(b).width - transitionLabelSize(a).width);
  for (const edge of labeled) {
    const source = ancestors(edge.visibleSource), target = ancestors(edge.visibleTarget);
    const ancestor = source.slice(1).includes(edge.visibleTarget) ? edge.visibleTarget
      : target.slice(1).includes(edge.visibleSource) ? edge.visibleSource : undefined;
    const common = source.find(id => target.includes(id) && (edge.isLocal || id !== ancestor));
    const blockers = neighbourBlockers(edge, nodes, ancestors);
    for (const id of [edge.visibleSource, edge.visibleTarget]) if (id !== ancestor) blockers.add(id);
    const obstacles: Bounds[] = [];
    for (const node of nodes) {
      if (ancestors(node.id).slice(1).some(id => blockers.has(id))) continue;
      const box = bounds.get(node.id)!;
      if (blockers.has(node.id)) obstacles.push(expand(box, 4));
      else if (headers.get(node.id)) obstacles.push(expand({ ...box, height: headers.get(node.id)! }, 4));
    }
    const size = transitionLabelSize(edge);
    const ownSegments = edge.paths.flatMap(path => path.slice(1).map((end, index) => ({ start: path[index], end })))
      .sort((a, b) => length([b.start, b.end]) - length([a.start, a.end]));
    const occupied = [...obstacles, ...placed.map(item => expand(item, 4))];
    function clear(point: Point) {
      const box = { x: point.x - size.width / 2, y: point.y - size.height / 2, ...size };
      return !occupied.some(item =>
        box.x < item.x + item.width && box.x + box.width > item.x &&
        box.y < item.y + item.height && box.y + box.height > item.y) &&
        !segments.some(segment => intersects(segment.start, segment.end, box));
    }
    let position: Point | undefined;
    for (const scope of common ? [bounds.get(common)!, outer] : [outer]) {
      if (size.width + 8 > scope.width || size.height + 8 > scope.height) continue;
      for (const { start, end } of ownSegments) {
        placements:
        for (const gap of [8, 24, 40, 64, 96, 160, 256]) for (const sign of [-1, 1]) for (const fraction of [0.5, 0.25, 0.75]) {
          const horizontal = start.y === end.y;
          const point = {
            x: start.x + (end.x - start.x) * fraction + (horizontal ? 0 : sign * (size.width / 2 + gap)),
            y: start.y + (end.y - start.y) * fraction + (horizontal ? sign * (size.height / 2 + gap) : 0)
          };
          point.x = Math.max(scope.x + size.width / 2 + 4, Math.min(scope.x + scope.width - size.width / 2 - 4, point.x));
          point.y = Math.max(scope.y + size.height / 2 + 4, Math.min(scope.y + scope.height - size.height / 2 - 4, point.y));
          if (!clear(point)) continue;
          position = point;
          break placements;
        }
        if (position) break;
      }
      if (position) break;
    }
    if (!position && ownSegments.length) {
      const { start, end } = ownSegments[0];
      const center = { x: (start.x + end.x) / 2, y: (start.y + end.y) / 2 };
      for (const scope of common ? [bounds.get(common)!, outer] : [outer]) {
        if (size.width + 8 > scope.width || size.height + 8 > scope.height) continue;
        const xs = [center.x, scope.x + size.width / 2 + 4, scope.x + scope.width - size.width / 2 - 4];
        const ys = [center.y, scope.y + size.height / 2 + 4, scope.y + scope.height - size.height / 2 - 4];
        for (const box of occupied) {
          xs.push(box.x - size.width / 2, box.x + box.width + size.width / 2);
          ys.push(box.y - size.height / 2, box.y + box.height + size.height / 2);
        }
        for (const segment of segments) for (const point of [segment.start, segment.end]) {
          xs.push(point.x - size.width / 2 - 4, point.x + size.width / 2 + 4);
          ys.push(point.y - size.height / 2 - 4, point.y + size.height / 2 + 4);
        }
        const candidates = (values: number[], min: number, max: number, origin: number) =>
          [...new Set(values.filter(value => value >= min && value <= max))]
            .sort((a, b) => Math.abs(a - origin) - Math.abs(b - origin));
        const xValues = candidates(xs, scope.x + size.width / 2 + 4, scope.x + scope.width - size.width / 2 - 4, center.x);
        const yValues = candidates(ys, scope.y + size.height / 2 + 4, scope.y + scope.height - size.height / 2 - 4, center.y);
        search: for (const x of xValues) for (const y of yValues) {
          if (clear({ x, y })) { position = { x, y }; break search; }
        }
        if (position) break;
      }
    }
    if (!position) throw new Error(`Layout cannot place transition label for ${edge.id}`);
    edge.labelPosition = position;
    placed.push({ x: position.x - size.width / 2, y: position.y - size.height / 2, ...size });
  }
}

class RouteQueue {
  private entries: QueueEntry[] = [];
  push(entry: QueueEntry) {
    let index = this.entries.length;
    this.entries.push(entry);
    while (index) {
      const parent = (index - 1) >> 1;
      if (this.entries[parent].estimate <= entry.estimate) break;
      this.entries[index] = this.entries[parent];
      index = parent;
    }
    this.entries[index] = entry;
  }
  pop() {
    const first = this.entries[0], last = this.entries.pop();
    if (this.entries.length && last) {
      let index = 0;
      while (2 * index + 1 < this.entries.length) {
        let child = 2 * index + 1;
        if (child + 1 < this.entries.length && this.entries[child + 1].estimate < this.entries[child].estimate) child++;
        if (this.entries[child].estimate >= last.estimate) break;
        this.entries[index] = this.entries[child];
        index = child;
      }
      this.entries[index] = last;
    }
    return first;
  }
}
