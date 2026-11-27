import type { DiagramDocument, DiagramLayout, DiagramPresentation } from './model.js';

type LayoutRequest = { id: number; document: DiagramDocument; presentation: DiagramPresentation };
type LayoutResponse = { id: number; layout?: DiagramLayout; error?: string };
interface LayoutWorker {
  postMessage(message: LayoutRequest): void;
  terminate(): void;
  onmessage: ((event: MessageEvent<LayoutResponse>) => void) | null;
  onerror: ((event: ErrorEvent) => void) | null;
}

export class LayoutClient {
  private worker?: LayoutWorker;
  private pending?: {
    id: number; key: string;
    resolve: (layout: DiagramLayout) => void; reject: (error: Error) => void;
  };
  private promise?: Promise<DiagramLayout>;
  private cache = new Map<string, DiagramLayout>();
  private sequence = 0;
  private disposed = false;

  constructor(private createWorker: () => LayoutWorker) {}

  request(document: DiagramDocument, presentation: DiagramPresentation): Promise<DiagramLayout> {
    if (this.disposed) return Promise.reject(new Error('The layout client has been disposed.'));
    presentation = {
      direction: presentation.direction ?? 'RIGHT', routing: presentation.routing ?? 'ORTHOGONAL',
      stateOrdering: presentation.stateOrdering ?? 'AUTOMATIC',
      collapsedIds: [...new Set(presentation.collapsedIds)].sort(),
      collapsedOperationIds: [...new Set(presentation.collapsedOperationIds)].sort(),
      collapsedSubstateIds: [...new Set(presentation.collapsedSubstateIds)].sort()
    };
    const key = JSON.stringify([document, presentation]);
    if (this.pending?.key === key && this.promise) return this.promise;
    this.cancel();
    const cached = this.cache.get(key);
    if (cached) {
      this.cache.delete(key);
      this.cache.set(key, cached);
      return Promise.resolve({ ...structuredClone(cached), durationMs: 0 });
    }
    const promise = new Promise<DiagramLayout>((resolve, reject) => {
      const id = ++this.sequence;
      this.pending = { id, key, resolve, reject };
      try {
        const worker = this.worker ?? this.createWorker();
        this.worker = worker;
        worker.onmessage = ({ data }) => {
          const pending = this.pending;
          if (worker !== this.worker || data.id !== pending?.id) return;
          this.pending = undefined;
          if (data.error !== undefined) pending.reject(new Error(data.error));
          else if (data.layout) {
            this.cache.set(pending.key, structuredClone(data.layout));
            const oldest = this.cache.keys().next().value;
            if (this.cache.size > 8 && oldest !== undefined) this.cache.delete(oldest);
            pending.resolve(data.layout);
          } else pending.reject(new Error('The layout worker returned no layout.'));
        };
        worker.onerror = event => {
          if (worker !== this.worker) return;
          const pending = this.pending;
          this.pending = undefined;
          worker.terminate();
          this.worker = undefined;
          pending?.reject(new Error(event.message));
        };
        worker.postMessage({ id, document, presentation });
      } catch (error) {
        this.pending = undefined;
        this.worker?.terminate();
        this.worker = undefined;
        reject(error);
      }
    });
    this.promise = promise;
    return promise;
  }

  private cancel() {
    if (!this.pending) return;
    const pending = this.pending;
    this.pending = undefined;
    this.worker?.terminate();
    this.worker = undefined;
    pending.reject(new DOMException('Layout superseded.', 'AbortError'));
  }

  dispose() {
    this.disposed = true;
    this.cancel();
    this.worker?.terminate();
    this.worker = undefined;
    this.cache.clear();
  }
}
