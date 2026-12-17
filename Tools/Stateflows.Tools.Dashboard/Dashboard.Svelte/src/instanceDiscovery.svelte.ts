import { scopeQuery, type Api, type Definition, type InstancePage, type InstanceRow } from './model';

export class InstanceDiscovery {
  rows = $state<InstanceRow[]>([]);
  coverage = $state<InstancePage['coverage']>();
  next = $state<number | null>();
  unknown = $state(0);
  busy = $state(false);
  error = $state('');

  constructor(private definition: Definition, private api: Api, private signal: AbortSignal) {}

  async load(append = false) {
    if (this.busy || this.signal.aborted) return;
    this.busy = true;
    this.error = '';
    const query = scopeQuery(this.definition);
    if (append && this.next != null) query.set('offset', String(this.next));
    try {
      const page = await this.api<InstancePage>(`instances?${query}`, 'GET', undefined, this.signal);
      this.rows = [...new Map([...(append ? this.rows : []), ...(page.instances ?? [])].map(row => [row.instance, row])).values()];
      this.coverage = page.coverage;
      this.next = page.nextOffset;
      this.unknown = (append ? this.unknown : 0) + (page.unknown ?? 0);
    } catch (reason) {
      if (!this.signal.aborted) this.error = reason instanceof Error ? reason.message : String(reason);
    } finally { this.busy = false; }
  }
}
