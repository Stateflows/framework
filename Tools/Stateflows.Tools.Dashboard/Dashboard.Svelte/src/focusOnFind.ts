import { tick } from 'svelte';

export function focusOnFind(input: HTMLInputElement, reveal?: () => void) {
  async function onKeydown(event: KeyboardEvent) {
    if (event.defaultPrevented || !(event.ctrlKey || event.metaKey) ||
      event.altKey || event.shiftKey || event.key.toLowerCase() !== 'f') return;

    event.preventDefault();
    if (reveal && !input.getClientRects().length) {
      reveal();
      await tick();
    }
    input.focus();
  }

  window.addEventListener('keydown', onKeydown);
  return { destroy: () => window.removeEventListener('keydown', onKeydown) };
}
