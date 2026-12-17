<script lang="ts">
  let { label, id, class: className }: { label: string; id?: string; class?: string } = $props();
</script>

<span {id} class={className} data-observation-badge>{label}</span>

<style>
  span {
    display: inline-block;
    border: 1px solid currentColor;
    border-radius: 5px;
    background: var(--sfv-node-bg, #152137);
    color: var(--sfv-text, #e2e8f0);
    font-size: 10px;
    padding: 2px 6px;
    white-space: nowrap;
  }
</style>
