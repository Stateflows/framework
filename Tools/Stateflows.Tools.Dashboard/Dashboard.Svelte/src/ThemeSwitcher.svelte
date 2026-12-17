<script lang="ts">
  import { Menu } from '@skeletonlabs/skeleton-svelte';

  const themes = [
    ['stateflows', 'Stateflows'],
    ['catppuccin', 'Catppuccin'], ['cerberus', 'Cerberus'], ['concord', 'Concord'],
    ['crimson', 'Crimson'], ['dracula', 'Dracula'], ['fennec', 'Fennec'],
    ['hamlindigo', 'Hamlindigo'], ['legacy', 'Legacy'], ['mint', 'Mint'],
    ['modern', 'Modern'], ['mona', 'Mona'], ['nosh', 'Nosh'], ['nouveau', 'Nouveau'],
    ['pine', 'Pine'], ['reign', 'Reign'], ['rocket', 'Rocket'], ['rose', 'Rose'],
    ['rosepine', 'Rosé Pine'], ['sahara', 'Sahara'], ['seafoam', 'Seafoam'],
    ['terminus', 'Terminus'], ['vintage', 'Vintage'], ['vox', 'Vox'], ['wintry', 'Wintry']
  ];
  const storageKey = 'stateflows.inspection.theme';
  const root = document.documentElement;

  function savedTheme() {
    try {
      const saved = localStorage.getItem(storageKey);
      if (saved && themes.some(([id]) => id === saved)) return saved;
    } catch (error) {
      console.warn('Dashboard theme preference could not be read.', error);
    }
    return 'stateflows';
  }

  const initialTheme = savedTheme();
  let theme = $state(initialTheme);
  root.dataset.theme = initialTheme;
  const themeName = $derived(themes.find(([id]) => id === theme)?.[1]);

  function selectTheme(id: string) {
    theme = id;
    root.dataset.theme = id;
    try {
      localStorage.setItem(storageKey, id);
    } catch (error) {
      console.warn('Dashboard theme preference could not be saved.', error);
    }
  }
</script>

<Menu aria-label="Skeleton themes" positioning={{ placement: 'bottom-end' }}>
  <Menu.Trigger class="btn-icon preset-tonal" aria-label={`Theme: ${themeName}`} title={`Theme: ${themeName}`}>
    <svg class="size-5" viewBox="0 0 24 24" fill="none" stroke="currentColor"
      stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M12 3a9 9 0 1 0 0 18h1.5a1.5 1.5 0 0 0 1-2.6 1.5 1.5 0 0 1 1-2.6H17A4 4 0 0 0 21 12a9 9 0 0 0-9-9Z" />
      <path d="M7.5 12h.01M10 7.5h.01M15 7.5h.01M17.5 11h.01" stroke-width="2.5" />
    </svg>
  </Menu.Trigger>
  <Menu.Positioner>
    <Menu.Content class="max-h-[min(60dvh,28rem)] min-w-44 overflow-y-auto">
      {#each themes as [id, label] (id)}
        <Menu.OptionItem type="radio" value={id} valueText={label} checked={theme === id}
          onCheckedChange={checked => { if (checked) selectTheme(id); }}>
          <span data-theme={id} class="flex shrink-0 gap-0.5" aria-hidden="true">
            <span class="size-2.5 rounded-full bg-primary-500"></span>
            <span class="size-2.5 rounded-full bg-secondary-500"></span>
            <span class="size-2.5 rounded-full bg-tertiary-500"></span>
          </span>
          <Menu.ItemText class="flex-1">{label}</Menu.ItemText>
          <Menu.ItemIndicator aria-hidden="true">
            <svg class="size-4" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="m5 12 4 4L19 6" />
            </svg>
          </Menu.ItemIndicator>
        </Menu.OptionItem>
      {/each}
    </Menu.Content>
  </Menu.Positioner>
</Menu>
