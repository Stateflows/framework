<script lang="ts">
  import type { Definition } from './model';
  let { definition }: { definition: Definition } = $props();
  let action = $derived(definition.action);
</script>

<section class="space-y-3" aria-label="Action configuration">
  <h2 class="h4">Configuration</h2>
  <dl class="grid grid-cols-[max-content_minmax(0,1fr)] gap-x-4 gap-y-2 wrap-anywhere [&>dt]:font-semibold">
    <dt>Implementation</dt><dd>{action?.implementation ?? 'Not reported'}</dd>
    <dt>State</dt><dd>{action?.stateless === true ? 'Stateless' : action?.stateless === false ? 'Stateful' : 'Not reported'}</dd>
    <dt>Declared input types</dt><dd>{action?.inputs.join(', ') || 'None reported'}</dd>
    <dt>Declared output types</dt><dd>{action?.outputs.join(', ') || 'None reported'}</dd>
    <dt>Registered event bindings</dt><dd>{action?.events.join(', ') || 'None reported'}</dd>
  </dl>
</section>
