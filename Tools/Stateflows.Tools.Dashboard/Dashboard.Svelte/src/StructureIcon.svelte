<script lang="ts">
  import { BehaviorGlyph } from './visualizer/index.js';
  import { elementKindLabel, hostedBehaviorLabel } from './visualizer/elementKindLabel.js';
  let { kind, behavior = false, embeddedType }: { kind: string; behavior?: boolean; embeddedType?: string } = $props();

  const state = 'M5 6h14v12H5z';
  const composite = `${state} M8 9h8v6H8z`;
  const orthogonal = `${state} M12 6v12`;
  const diamond = 'M12 4l8 8-8 8-8-8z';
  const activity = 'M4 6h7v5H4z M13 13h7v5h-7z M8 11v5h5';
  const action = 'M6 5h12v14H6z M10 9l5 3-5 3z';
  const entity = 'M12 4c4 0 7 1 7 3s-3 3-7 3-7-1-7-3 3-3 7-3z M5 7v10c0 2 3 3 7 3s7-1 7-3V7 M5 12c0 2 3 3 7 3s7-1 7-3';
  const arrow = 'M4 12h15m-5-5 5 5-5 5';
  const field = 'M5 5h14v14H5z M8 9h8m-8 6h8';

  const elements: Record<string, string> = {
    State: state, InitialState: `${state} M10 12h4`,
    CompositeState: composite, InitialCompositeState: `${composite} M2 12h3`,
    OrthogonalState: orthogonal, InitialOrthogonalState: `${orthogonal} M2 12h3`,
    FinalState: 'M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16z M9 9h6v6H9z',
    History: 'M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16z M12 7v5l3 2',
    Junction: 'M12 7a5 5 0 1 1 0 10 5 5 0 1 1 0-10z',
    Choice: diamond, Decision: diamond, Merge: `${diamond} M9 12h6`,
    Fork: 'M5 5h14m-7 0v6m-5 7 5-7 5 7',
    Join: 'M5 19h14m-7 0v-6m-5-7 5 7 5-7',
    Region: 'M3 6h18v12H3z M9 6v12m6-12v12',
    Activity: activity, Action: action,
    Initial: 'M12 5a7 7 0 1 1 0 14 7 7 0 1 1 0-14z M12 10v4',
    Final: 'M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16z M12 8a4 4 0 1 1 0 8 4 4 0 1 1 0-8z',
    InputPin: 'M14 5h6v14h-6 M3 12h13m-4-4 4 4-4 4',
    OutputPin: 'M10 5H4v14h6 M8 12h13m-4-4 4 4-4 4',
    SendEventAction: 'M3 6h14v12H3z M3 7l7 6 7-6m1 11 4-4m-4 0h4v4',
    PublishEventAction: 'M5 8h6l7-4v16l-7-4H5z M8 16l2 5',
    AcceptEventAction: 'M4 8h16v12H4z M8 4l4 4 4-4m-4 4v7',
    TimeEventAction: 'M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16z M12 7v5h4',
    StructuredActivity: `${activity} M2 3h20v18H2z`,
    ParallelActivity: 'M4 5h16M4 19h16M8 8v8m8-8v8',
    IterativeActivity: 'M5 10a7 7 0 1 1 2 7m-2-7V5m0 5h5',
    ExceptionHandler: 'M12 4l9 16H3z M12 9v5m0 3h.01',
    DataStore: entity, CallBehaviorAction: 'M4 5h10v14H4z M9 12h12m-4-4 4 4-4 4',
    transition: arrow, control: 'M3 8h14m-5-5 5 5-5 5M7 17h14',
    object: 'M3 9h6v6H3z M9 12h12m-4-4 4 4-4 4',
    transformation: 'M3 9h6v6H3z M15 12l3-3 3 3-3 3z M9 12h6',
    Guard: 'M12 4l7 3v5c0 4-4 6-7 8-3-2-7-4-7-8V7z M9 12l2 2 4-4',
    Effect: 'M13 3L5 13h6l-1 8 9-11h-6z',
    'state.entry': 'M14 5h6v14h-6 M3 12h14m-4-4 4 4-4 4',
    'state.exit': 'M10 5H4v14h6 M8 12h13m-4-4 4 4-4 4',
    'state.initialize': `${state} M12 9v6m-3-3h6`,
    'state.finalize': `${state} M9 12l2 2 4-4`,
    'state.do': action, 'state.defer': 'M5 5h14v14H5z M10 9v6m4-6v6',
    field, 'computed field': `${field} M11 12h2`,
    mutation: 'M5 19l1-5L16 4l4 4-10 10z M13 7l4 4',
    query: 'M10 4a6 6 0 1 1 0 12 6 6 0 1 1 0-12z M14 14l6 6',
    projection: 'M4 5h13v10H4z M8 19h12V9'
  };

  const iconKind = $derived(kind.startsWith('state.defer:') ? 'state.defer' : kind);
  const path = $derived(elements[iconKind] ?? 'M5 5h14v14H5z M10 10a2 2 0 1 1 3 2l-1 1m0 3h.01');
</script>

{#if kind === 'state.do' && embeddedType}
  <BehaviorGlyph kind={embeddedType} tooltip={hostedBehaviorLabel(embeddedType)} class="size-4 shrink-0" />
{:else if behavior}
  <BehaviorGlyph {kind} class="size-4 shrink-0" />
{:else}
  <svg class="size-4 shrink-0" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.55"
    stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" data-icon-kind={iconKind}>
    <title>{elementKindLabel(iconKind)}</title>
    <path d={path} />
  </svg>
{/if}
