const labels: Record<string, string> = {
  AIAgent: 'AI agent',
  Initial: 'Initial node',
  Final: 'Final node',
  control: 'Control flow',
  object: 'Object flow',
  transformation: 'Transformation flow',
  'state.entry': 'State entry',
  'state.exit': 'State exit',
  'state.initialize': 'State initialization',
  'state.finalize': 'State finalization',
  'state.do': 'Hosted behavior',
  'state.defer': 'Event deferral'
};

export function elementKindLabel(kind: string) {
  if (Object.hasOwn(labels, kind)) return labels[kind];

  const words = kind.replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

export function hostedBehaviorLabel(type: string) {
  if (type === 'StateMachine') return 'Submachine';
  if (type === 'AIAgent') return 'Do AI agent';
  return `Do ${elementKindLabel(type).toLowerCase()}`;
}
