type StoredItem = { id: string; ownerId: string; [key: string]: unknown }
type StoreData = { items: Map<string, StoredItem>; indexes: Set<string> }

class MemoryRequest<T = unknown> {
  result!: T
  error: DOMException | null = null
  onsuccess: ((event: Event) => void) | null = null
  onerror: ((event: Event) => void) | null = null
}

class MemoryDatabase {
  readonly stores = new Map<string, StoreData>()
  readonly objectStoreNames = { contains: (name: string) => this.stores.has(name) }
  createObjectStore(name: string) {
    this.stores.set(name, { items: new Map(), indexes: new Set() })
    return new MemoryObjectStore(this, null, name)
  }
  transaction(name: string, _mode: IDBTransactionMode) { return new MemoryTransaction(this, name, this.factory) }
  constructor(private readonly factory: MemoryIndexedDbFactory) {}
  close() {}
}

class MemoryTransaction {
  error: DOMException | null = null
  oncomplete: ((event: Event) => void) | null = null
  onerror: ((event: Event) => void) | null = null
  onabort: ((event: Event) => void) | null = null
  private pending = 0
  private aborted = false
  private completionScheduled = false
  constructor(private readonly database: MemoryDatabase, private readonly storeName: string, private readonly factory: MemoryIndexedDbFactory) {}
  objectStore(name: string) {
    if (this.storeName !== '' && name !== this.storeName) throw new DOMException('Object store not found', 'NotFoundError')
    return new MemoryObjectStore(this.database, this, name)
  }
  request<T>(work: () => T) {
    const request = new MemoryRequest<T>()
    this.pending++
    queueMicrotask(() => {
      if (this.aborted) return
      try {
        request.result = work()
        request.onsuccess?.(new Event('success'))
      } catch (error) {
        request.error = error instanceof DOMException ? error : new DOMException('Request failed', 'UnknownError')
        request.onerror?.(new Event('error'))
        this.abort(request.error)
      }
      this.pending--
      this.scheduleCompletion()
    })
    return request
  }
  write(work: () => void) {
    this.pending++
    queueMicrotask(() => {
      if (this.aborted) return
      if (this.factory.failNextWrite) {
        this.factory.failNextWrite = false
        this.abort(new DOMException('Quota exceeded', 'QuotaExceededError'))
      } else {
        try { work() } catch (error) { this.abort(error instanceof DOMException ? error : new DOMException('Write failed', 'UnknownError')) }
      }
      this.pending--
      this.scheduleCompletion()
    })
  }
  abort(error: DOMException | null = null) {
    if (this.aborted) return
    this.aborted = true
    this.error = error
    queueMicrotask(() => this.onabort?.(new Event('abort')))
  }
  private scheduleCompletion() {
    if (this.aborted || this.pending !== 0 || this.completionScheduled) return
    this.completionScheduled = true
    queueMicrotask(() => {
      this.completionScheduled = false
      if (!this.aborted && this.pending === 0) this.oncomplete?.(new Event('complete'))
    })
  }
}

class MemoryObjectStore {
  readonly indexNames: { contains: (name: string) => boolean }
  constructor(private readonly database: MemoryDatabase, private readonly transaction: MemoryTransaction | null, private readonly name: string) {
    this.indexNames = { contains: indexName => this.data.indexes.has(indexName) }
  }
  private get data() {
    const store = this.database.stores.get(this.name)
    if (!store) throw new DOMException('Object store not found', 'NotFoundError')
    return store
  }
  createIndex(name: string, _keyPath: string, _options?: IDBIndexParameters) { this.data.indexes.add(name); return {} }
  index(name: string) {
    if (!this.data.indexes.has(name)) throw new DOMException('Index not found', 'NotFoundError')
    return { getAll: (ownerId?: IDBValidKey) => this.transaction!.request(() => [...this.data.items.values()].filter(item => ownerId === undefined || item.ownerId === ownerId)) }
  }
  get(id: IDBValidKey) { return this.transaction!.request(() => this.data.items.get(String(id))) }
  getAll() { return this.transaction!.request(() => [...this.data.items.values()]) }
  put(value: StoredItem) { this.transaction!.write(() => { this.data.items.set(value.id, { ...value }) }); return {} }
  delete(id: IDBValidKey) { this.transaction!.write(() => { this.data.items.delete(String(id)) }); return {} }
}

class MemoryOpenRequest extends MemoryRequest<MemoryDatabase> {
  transaction: MemoryTransaction | null = null
  onupgradeneeded: ((event: IDBVersionChangeEvent) => void) | null = null
  onblocked: ((event: Event) => void) | null = null
}

export class MemoryIndexedDbFactory {
  readonly databases = new Map<string, MemoryDatabase>()
  failNextWrite = false
  open(name: string, _version?: number) {
    const request = new MemoryOpenRequest()
    queueMicrotask(() => {
      let database = this.databases.get(name)
      const isNew = !database
      if (!database) {
        database = new MemoryDatabase(this)
        this.databases.set(name, database)
      }
      request.result = database
      if (isNew) {
        request.transaction = new MemoryTransaction(database, '', this)
        request.onupgradeneeded?.(new Event('upgradeneeded') as IDBVersionChangeEvent)
      }
      request.onsuccess?.(new Event('success'))
    })
    return request as unknown as IDBOpenDBRequest
  }
}
