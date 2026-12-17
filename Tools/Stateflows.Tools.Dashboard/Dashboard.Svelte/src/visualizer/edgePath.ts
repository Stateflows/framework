import type { Point, DiagramPresentation, LayoutEdge } from './model.js';

const transitionArrowScale = 12.5 / 20;
export const selectedTransitionStrokeWidth = 2.5;
export const transitionArrowLength = 5 * transitionArrowScale * selectedTransitionStrokeWidth;
export const minimumEndpointRun = 2 * transitionArrowLength;
export const orthogonalCornerRadius = 8;
export const splineCornerRadius = 32;
const crossingGap = 3;

export type Crossing = { segment: number; coordinate: number };

export function transitionArrowTransform(points: readonly Point[] | undefined, strokeWidth: number) {
  const end = points?.at(-1);
  if (!points || !end) return undefined;
  for (let index = points.length - 2; index >= 0; index--) {
    const dx = end.x - points[index].x, dy = end.y - points[index].y;
    if (dx || dy) {
      const angle = Math.atan2(dy, dx) * 180 / Math.PI;
      return `translate(${end.x} ${end.y}) rotate(${angle}) scale(${transitionArrowScale * strokeWidth})`;
    }
  }
}

export function routeGeometry(points: readonly Point[], routing: DiagramPresentation['routing']) {
  const route = points.filter((point, index) => !index ||
    point.x !== points[index - 1].x || point.y !== points[index - 1].y);
  const corners: ({ start: Point; end: Point } | undefined)[] = [];
  if (routing !== 'POLYLINE') for (let index = 1; index < route.length - 1; index++) {
    const previous = route[index - 1], corner = route[index], next = route[index + 1];
    const incoming = Math.hypot(corner.x - previous.x, corner.y - previous.y);
    const outgoing = Math.hypot(next.x - corner.x, next.y - corner.y);
    if ((corner.x - previous.x) * (next.y - corner.y) ===
        (corner.y - previous.y) * (next.x - corner.x)) continue;
    const radius = Math.min(routing === 'SPLINES' ? splineCornerRadius : orthogonalCornerRadius, incoming / 2, outgoing / 2);
    corners[index] = {
      start: { x: corner.x + (previous.x - corner.x) * radius / incoming,
        y: corner.y + (previous.y - corner.y) * radius / incoming },
      end: { x: corner.x + (next.x - corner.x) * radius / outgoing,
        y: corner.y + (next.y - corner.y) * radius / outgoing }
    };
  }
  const segments = route.slice(1).map((end, index) => ({
    start: corners[index]?.end ?? route[index], end: corners[index + 1]?.start ?? end, index
  }));
  return { route, corners, segments };
}

export function crossingIndicators(edges: readonly LayoutEdge[]): Map<string, Crossing[][]> {
  type Segment = { edge: LayoutEdge; path: number; index: number; start: Point; end: Point; last: number };
  const horizontal: Segment[] = [], vertical: Segment[] = [];
  const result = new Map<string, Crossing[][]>();
  for (const edge of edges) {
    result.set(edge.id, edge.paths.map(() => []));
    edge.paths.forEach((path, pathIndex) => {
      const { segments } = routeGeometry(path, edge.routing ?? 'ORTHOGONAL');
      for (const segment of segments) {
        const item = { edge, path: pathIndex, ...segment, last: segments.length - 1 };
        if (segment.start.y === segment.end.y && segment.start.x !== segment.end.x) horizontal.push(item);
        else if (segment.start.x === segment.end.x && segment.start.y !== segment.end.y) vertical.push(item);
      }
    });
  }
  horizontal.sort((a, b) => a.start.y - b.start.y);
  function canGap(segment: Segment, coordinate: number, axis: 'x' | 'y') {
    return coordinate - crossingGap > Math.min(segment.start[axis], segment.end[axis]) &&
      coordinate + crossingGap < Math.max(segment.start[axis], segment.end[axis]) &&
      !(segment.index === 0 && Math.abs(coordinate - segment.start[axis]) < minimumEndpointRun + crossingGap) &&
      !(segment.index === segment.last && Math.abs(coordinate - segment.end[axis]) < minimumEndpointRun + crossingGap);
  }
  function alreadyGapped(segment: Segment, coordinate: number) {
    return result.get(segment.edge.id)![segment.path].some(c =>
      c.segment === segment.index && Math.abs(c.coordinate - coordinate) < crossingGap);
  }
  function add(segment: Segment, coordinate: number) {
    result.get(segment.edge.id)![segment.path].push({ segment: segment.index, coordinate });
  }
  for (const v of vertical) {
    const minY = Math.min(v.start.y, v.end.y), maxY = Math.max(v.start.y, v.end.y);
    for (const h of horizontal) {
      const y = h.start.y, x = v.start.x;
      if (y <= minY) continue;
      if (y >= maxY) break;
      if (h.edge.id === v.edge.id || x <= Math.min(h.start.x, h.end.x) ||
          x >= Math.max(h.start.x, h.end.x)) continue;
      if (alreadyGapped(h, x)) {
        if (canGap(h, x, 'x')) add(h, x);
      } else if (alreadyGapped(v, y)) {
        if (canGap(v, y, 'y')) add(v, y);
      } else if (canGap(v, y, 'y')) add(v, y);
      else if (canGap(h, x, 'x')) add(h, x);
    }
  }
  return result;
}

export function routedPath(
  points: readonly Point[], routing: DiagramPresentation['routing'] = 'ORTHOGONAL', crossings: readonly Crossing[] = []
): string {
  const { route, corners, segments } = routeGeometry(points, routing);
  if (!route.length) return '';
  let path = `M ${route[0].x} ${route[0].y}`;
  for (const segment of segments) {
    const { start, end, index } = segment;
    const horizontal = start.y === end.y;
    const direction = Math.sign(horizontal ? end.x - start.x : end.y - start.y);
    const decorations = crossings.filter(crossing => crossing.segment === index)
      .sort((a, b) => direction * (a.coordinate - b.coordinate));
    let gapStart: number | undefined, gapEnd = 0;
    function appendGap() {
      if (gapStart === undefined) return;
      path += horizontal ? ` L ${gapStart} ${start.y} M ${gapEnd} ${start.y}` :
        ` L ${start.x} ${gapStart} M ${start.x} ${gapEnd}`;
    }
    for (const decoration of decorations) {
      const before = decoration.coordinate - direction * crossingGap;
      const after = decoration.coordinate + direction * crossingGap;
      if (gapStart !== undefined && direction * (before - gapEnd) <= 0) gapEnd = after;
      else {
        appendGap();
        gapStart = before;
        gapEnd = after;
      }
    }
    appendGap();
    path += ` L ${end.x} ${end.y}`;
    const corner = route[index + 1], rounded = corners[index + 1];
    if (!rounded) continue;
    if (routing === 'SPLINES') {
      const { start, end } = rounded;
      const first = { x: start.x + (corner.x - start.x) * 2 / 3, y: start.y + (corner.y - start.y) * 2 / 3 };
      const second = { x: end.x + (corner.x - end.x) * 2 / 3, y: end.y + (corner.y - end.y) * 2 / 3 };
      path += ` C ${first.x} ${first.y} ${second.x} ${second.y} ${end.x} ${end.y}`;
    } else path += ` Q ${corner.x} ${corner.y} ${rounded.end.x} ${rounded.end.y}`;
  }
  return path;
}

export function roundedPath(points: readonly Point[], spline = false): string {
  return routedPath(points, spline ? 'SPLINES' : 'ORTHOGONAL');
}
