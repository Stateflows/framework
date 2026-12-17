import type { ElementObservation } from './model.js';

export function observationLabel(observation: ElementObservation) {
  const { status, running, tokenCount, requiredTokens } = observation;
  return `${status}${running ? ` (${running})` : ''}${tokenCount !== undefined ? ` ${tokenCount}/${requiredTokens ?? '?'}` : ''}`;
}
