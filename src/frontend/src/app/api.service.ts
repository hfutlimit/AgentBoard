import { HttpClient, HttpErrorResponse, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { firstValueFrom, Observable, of, throwError, timer, Subject } from 'rxjs';
import { catchError, tap, map, switchMap, mergeMap, debounceTime, takeUntil } from 'rxjs/operators';

import { ApiErrorBody, ApiKeyInfo, Attachment, AuthResult, Comment, Epic, KanbanBoard, Notification, OverviewStats, PagedResult, Project, ProjectMember, ProjectStats, ReviewStats, ReviewTimeoutResult, Sprint, Story, Task, AgentSchedule, AgentRun, TaskDependencies, AuditLog, UserProfile, WebhookConfig, DocumentItem, DocumentCommentItem, DocumentFolder, DocumentRevisionItem, DocumentType, DocumentStatus, ProposalItem, ProposalRoundItem, ProposalQuestionItem, ProposalStatus, TicketRequestItem, TicketType, TicketItem, AgentRow, StoryStatusHistoryRow, AgentBehaviorConfigPayload, EffectiveBehaviorConfig, BehaviorPreviewResponse, ProjectLearningItem } from './models';


export const AUTH_EXPIRED_EVENT = 'agentboard:auth-expired';

declare global {
  interface Window {
    AGENTBOARD_API?: string;
    AGENTBOARD_SIGNALR_URL?: string;
    AGENTBOARD_STATS_CACHE_TTL?: string;
  }
}

// Task 261: resolve the API base URL for both production and local dev.
// Production: web_app.py / config/deployment/configure-api-url.ps1 inject the real
// URL into window.AGENTBOARD_API (replacing the "__API_URL__" placeholder in
// index.html). In local dev (ng serve) that placeholder is left as-is, so we
// treat it as unset and use a relative base URL — letting proxy.conf.json
// forward /api to the local backend.
// Non-localhost without an injected URL: fall back to the same-origin relative
// path (''), which works with the IIS/ARR reverse-proxy topology (/api/* is
// proxied to the local WebAPI). The historical hardcoded 'http://127.0.0.1:8000'
// pointed at the *browser's own machine* and broke every API call whenever the
// injected value was empty or missing (2026-08-09 prod outage).
export function resolveApiBase(): string {
  const injected = (window as any).AGENTBOARD_API as string | undefined;
  if (injected && injected !== '__API_URL__') return injected;
  return '';
}

export function resolveSignalRBase(): string {
  const injected = (window as any).AGENTBOARD_SIGNALR_URL as string | undefined;
  if (injected && injected !== '__SIGNALR_URL__') return injected.replace(/\/$/, '');
  return '';
}

// ========== Debounce Helper for Task 705 ==========
class RequestDebouncer {
  private pending = new Map<string, Subject<() => void>>();
  private readonly DEFAULT_DEBOUNCE_MS = 300; // Default debounce time

  /**
   * Debounce a request - only executes the last one within the time window
   * Returns a function that can be called to trigger the debounced request
   */
  debounce<T>(key: string, factory: () => Observable<T>, ms: number = this.DEFAULT_DEBOUNCE_MS): Observable<T> {
    return new Observable<T>(observer => {
      // Cancel any pending request for this key
      if (this.pending.has(key)) {
        const subject = this.pending.get(key)!;
        // Complete will be handled by takeUntil
      }

      const subject = new Subject<() => void>();
      this.pending.set(key, subject);

      const timeoutId = setTimeout(() => {
        this.pending.delete(key);
        const result = factory();
        const subscription = result.subscribe({
          next: (value) => observer.next(value),
          error: (err) => observer.error(err),
          complete: () => observer.complete()
        });
        return () => subscription.unsubscribe();
      }, ms);

      // Cleanup on unsubscribe
      return () => {
        clearTimeout(timeoutId);
        this.pending.delete(key);
        subject.complete();
      };
    });
  }

  /**
   * Check if there's a pending request for this key
   */
  hasPending(key: string): boolean {
    return this.pending.has(key);
  }

  /**
   * Cancel pending request for this key
   */
  cancel(key: string): void {
    this.pending.delete(key);
  }

  /**
   * Clear all pending requests
   */
  clear(): void {
    this.pending.clear();
  }
}

const requestDebouncer = new RequestDebouncer();

// ========== Simple Cache Layer ==========
interface CacheEntry<T> {
  data: T;
  timestamp: number;
}

class ApiCache {
  private cache = new Map<string, CacheEntry<any>>();
  private readonly DEFAULT_TTL = 30000; // 30 seconds
  private readonly SEARCH_TTL = 30000; // 30 seconds for search

  get<T>(key: string): T | null {
    const entry = this.cache.get(key);
    if (!entry) return null;
    if (Date.now() - entry.timestamp > this.DEFAULT_TTL) {
      this.cache.delete(key);
      return null;
    }
    return entry.data as T;
  }

  getWithTTL<T>(key: string, ttl: number): T | null {
    const entry = this.cache.get(key);
    if (!entry) return null;
    if (Date.now() - entry.timestamp > ttl) {
      this.cache.delete(key);
      return null;
    }
    return entry.data as T;
  }

  set<T>(key: string, data: T): void {
    this.cache.set(key, { data, timestamp: Date.now() });
  }

  invalidate(pattern?: string): void {
    if (!pattern) {
      this.cache.clear();
      return;
    }
    for (const key of this.cache.keys()) {
      if (key.includes(pattern)) {
        this.cache.delete(key);
      }
    }
  }

  invalidatePrefix(prefix: string): void {
    for (const key of this.cache.keys()) {
      if (key.startsWith(prefix)) {
        this.cache.delete(key);
      }
    }
  }
}

const apiCache = new ApiCache();

// ========== Performance Metrics (Task 708) ==========
export interface ApiMetric {
  path: string;
  method: string;
  duration: number;
  status: 'success' | 'error';
  timestamp: number;
}

class PerformanceTracker {
  private metrics: ApiMetric[] = [];
  private readonly MAX_METRICS = 50;

  record(path: string, method: string, duration: number, success: boolean): void {
    this.metrics.push({
      path,
      method,
      duration,
      status: success ? 'success' : 'error',
      timestamp: Date.now(),
    });
    if (this.metrics.length > this.MAX_METRICS) {
      this.metrics.shift();
    }
  }

  getMetrics(): ApiMetric[] {
    return [...this.metrics];
  }

  getAverageDuration(): number {
    if (this.metrics.length === 0) return 0;
    const total = this.metrics.reduce((sum, m) => sum + m.duration, 0);
    return total / this.metrics.length;
  }

  getSuccessRate(): number {
    if (this.metrics.length === 0) return 100;
    const successCount = this.metrics.filter(m => m.status === 'success').length;
    return (successCount / this.metrics.length) * 100;
  }

  getRecentMetrics(count: number = 10): ApiMetric[] {
    return this.metrics.slice(-count);
  }

  clear(): void {
    this.metrics = [];
  }
}

export const perfTracker = new PerformanceTracker();

// Legacy entries lack an owner. Never submit them with another user's identity.
const QUEUE_PREFIX = 'agentboard:write:v2:';
export const OFFLINE_QUEUE_CHANGED = 'agentboard:queue-changed';

interface QueuedRequest {
  key: string;
  method: string;
  path: string;
  body?: unknown;
  params?: Record<string, string | number | undefined>;
  state: 'queued' | 'sending' | 'check';
}

function eligibleWrite(path: string, body: unknown): boolean {
  if (!/^\/api\/(projects|epics|stories|tasks|comments|documents|document-comments|sprints|proposals)(?:\/|$)/.test(path))
    return false;
  if (/webhook|credential|api-key|password|secret|token/i.test(path)) return false;
  return !/"[^"]*(?:password|token|secret|authorization|api[_-]?key|credential|cookie)[^"]*"\s*:/i.test(JSON.stringify(body ?? {}));
}

export interface WorkerDiscussion {
  id: number; task_id: number; status: string; subject: string; turn: number; max_rounds: number;
  owner_agent: string; reviewer_agent: string;
  messages: { comment_id: number; reply_to_comment_id: number | null; agent_id: string;
    target_agent: string | null; decision: string; position?: string; body: string; evidence: string[] }[];
}

@Injectable({ providedIn: 'root' })
export class ApiService {
  workerDiscussions(projectId: number, taskId?: number, storyId?: number) {
    return this.request<{ items: WorkerDiscussion[] }>('GET', '/api/worker-work/discussions', undefined,
      { project_id: projectId, task_id: taskId, story_id: storyId });
  }
  listTaskRuns(taskId: number) {
    return this.request<{ items: AgentRun[]; total: number }>('GET', `/api/tasks/${taskId}/runs`);
  }

  listRunEvents(runId: number, beforeId: number, limit = 200) {
    return this.request<Record<string, unknown>[]>('GET', `/api/agent-runs/${runId}/events`, undefined, {
      before_id: beforeId,
      limit,
    });
  }

  async streamRunEvents(
    runId: number,
    onEvent: (event: Record<string, unknown>) => void,
    signal?: AbortSignal,
  ): Promise<void> {
    const token = localStorage.getItem('agentboard_token');
    let lastEventId = 0;
    let reconnectDelay = 1000;

    const waitForReconnect = async (delay: number): Promise<void> => {
      if (signal?.aborted) return;
      await new Promise<void>(resolve => {
        let timer: ReturnType<typeof setTimeout> | undefined;
        const onAbort = (): void => {
          if (timer !== undefined) clearTimeout(timer);
          signal?.removeEventListener('abort', onAbort);
          resolve();
        };
        timer = setTimeout(() => {
          signal?.removeEventListener('abort', onAbort);
          resolve();
        }, delay);
        signal?.addEventListener('abort', onAbort, { once: true });
      });
    };

    while (!signal?.aborted) {
      const headers: Record<string, string> = { Accept: 'text/event-stream' };
      if (token) headers['Authorization'] = `Bearer ${token}`;
      if (lastEventId > 0) headers['Last-Event-ID'] = String(lastEventId);

      try {
        const response = await fetch(`${this.baseUrl}/api/agent-runs/${runId}/events/stream`, {
          headers,
          signal,
        });
        if (!response.ok) {
          throw new Error(`Run event stream failed: HTTP ${response.status}`);
        }
        if (!response.body) return;

        const reader = response.body.getReader();
        const decoder = new TextDecoder();
        let buffer = '';
        const consume = (frame: string): void => {
          const idLine = frame.split('\n').find(line => line.startsWith('id:'));
          if (idLine) {
            const parsedId = Number(idLine.slice(3).trim());
            if (Number.isSafeInteger(parsedId) && parsedId > lastEventId) {
              lastEventId = parsedId;
            }
          }
          const data = frame
            .split('\n')
            .filter(line => line.startsWith('data:'))
            .map(line => line.slice(5).trimStart())
            .join('\n');
          if (!data) return;
          onEvent(JSON.parse(data) as Record<string, unknown>);
        };

        while (true) {
          const { value, done } = await reader.read();
          buffer += decoder.decode(value || new Uint8Array(), { stream: !done }).replace(/\r\n/g, '\n');
          let separator = buffer.indexOf('\n\n');
          while (separator >= 0) {
            consume(buffer.slice(0, separator));
            buffer = buffer.slice(separator + 2);
            separator = buffer.indexOf('\n\n');
          }
          if (done) break;
        }
        if (buffer.trim()) consume(buffer);
        if (signal?.aborted) return;
      } catch (error) {
        if (signal?.aborted) return;
        if (error instanceof Error && error.message.startsWith('Run event stream failed: HTTP')) {
          throw error;
        }
      }

      await waitForReconnect(reconnectDelay);
      reconnectDelay = Math.min(reconnectDelay * 2, 8000);
    }
  }

  // Task 261: local dev hot-reload support — resolveApiBase() returns a relative
  // base on the dev server so proxy.conf.json can forward /api to the local
  // backend. Production keeps the injected absolute URL.
  readonly baseUrl = resolveApiBase();
  private _retryCount = 3;
  private session?: { token: string; owner: string };
  private replaying = false;

  constructor(private readonly http: HttpClient) {}

  bindOfflineUser(user: { id: number; username: string }, token: string): void {
    if (token && token === localStorage.getItem('agentboard_token')) {
      this.session = { token, owner: QUEUE_PREFIX + JSON.stringify([this.baseUrl, user.id, user.username]) + ':' };
    }
  }

  private queueOwner(): string | undefined {
    return this.session && this.session.token === localStorage.getItem('agentboard_token')
      ? this.session.owner : undefined;
  }

  pendingWrites(): QueuedRequest[] {
    const owner = this.queueOwner();
    if (!owner) return [];
    const rows: QueuedRequest[] = [];
    for (const key of Object.keys(localStorage).filter(k => k.startsWith(owner)).sort()) {
      const raw = localStorage.getItem(key);
      if (raw === null) continue; // Another tab finished the request.
      try {
        const entry = JSON.parse(raw) as QueuedRequest;
        if (['POST', 'PUT', 'PATCH', 'DELETE'].includes(entry.method) &&
            typeof entry.path === 'string' && eligibleWrite(entry.path, entry.body)) {
          rows.push({ ...entry, key });
          continue;
        }
      } catch { /* Preserve unreadable writes for manual removal. */ }
      rows.push({ key, method: '', path: '本地记录无法读取', state: 'check' });
    }
    return rows;
  }

  private enqueueWrite(method: string, path: string, body: unknown, params: QueuedRequest['params']): void {
    const owner = this.queueOwner();
    if (!owner || !eligibleWrite(path, body)) throw new Error('此操作需要联网后提交');
    const pending = this.pendingWrites();
    if (pending.length >= 50) throw new Error('离线队列已满，请先处理待提交操作');
    const last = pending.at(-1);
    const sequence = Math.max(Date.now(), last ? Number(last.key.slice(owner.length).split('-')[0]) + 1 : 0);
    const key = owner + sequence + '-' + crypto.getRandomValues(new Uint32Array(2)).join('-');
    localStorage.setItem(key, JSON.stringify({ key, method, path, body, params, state: 'queued' }));
    window.dispatchEvent(new Event(OFFLINE_QUEUE_CHANGED));
  }

  async flushOfflineQueue(decision?: { key: string; action: 'retry' | 'remove' }): Promise<number> {
    const owner = this.queueOwner();
    if (!owner || !navigator.onLine || this.replaying) return 0;
    this.replaying = true;
    const replay = async () => {
      let count = 0;
      while (navigator.onLine && owner === this.queueOwner()) {
        const row = this.pendingWrites()[0];
        if (!row) break;
        if (row.state !== 'queued') {
          if (row.key !== decision?.key) break; // Unknown outcome: never retry automatically.
          if (decision.action === 'remove') {
            localStorage.removeItem(row.key);
            continue;
          }
        }
        if (!eligibleWrite(row.path, row.body)) break;
        localStorage.setItem(row.key, JSON.stringify({ ...row, state: 'sending' }));
        try {
          const response = await firstValueFrom(this.http.request<{ errors?: { task_id: number }[] }>(
            row.method, this.baseUrl + row.path, { ...this.options(row.params), body: row.body }
          ));
          const bulk = /^\/api\/tasks\/bulk-(update|delete)$/.test(row.path);
          if (bulk && !Array.isArray(response?.errors)) throw new Error('批量操作结果未知');
          if (response?.errors?.length) {
            if (bulk) {
              row.body = { ...row.body as object, task_ids: response.errors.map(e => e.task_id) };
            }
            throw new Error('部分操作失败');
          }
          localStorage.removeItem(row.key);
          apiCache.invalidate();
          count++;
        } catch {
          localStorage.setItem(row.key, JSON.stringify({ ...row, state: 'check' }));
          break;
        }
      }
      return count;
    };
    try {
      return navigator.locks ? await navigator.locks.request(owner, replay) : await replay();
    } finally {
      this.replaying = false;
      window.dispatchEvent(new Event(OFFLINE_QUEUE_CHANGED));
    }
  }

  // Cache invalidation helper
  invalidateCache(pattern?: string): void {
    apiCache.invalidate(pattern);
  }

  invalidateProjectCache(projectId?: number): void {
    if (projectId) {
      apiCache.invalidatePrefix(`/api/projects/${projectId}`);
    } else {
      apiCache.invalidatePrefix('/api/projects');
    }
  }

  // Task 705: API 响应缓存与防抖 - 防抖请求方法
  // 使用防抖减少快速连续请求，同一 key 的请求只在最后一个生效
  debouncedRequest<T>(
    key: string,
    factory: () => Observable<T>,
    ms: number = 300
  ): Observable<T> {
    // 如果有缓存且未过期，直接返回缓存
    const cached = apiCache.get<T>(key);
    if (cached) {
      return of(cached);
    }
    // 否则使用防抖
    return requestDebouncer.debounce(key, () => {
      return this.request<T>('GET', key).pipe(
        tap(data => apiCache.set(key, data))
      );
    }, ms);
  }

  private options(params?: Record<string, string | number | undefined>) {
    let httpParams = new HttpParams();
    for (const [key, value] of Object.entries(params || {})) {
      if (value !== undefined) httpParams = httpParams.set(key, String(value));
    }
    const token = localStorage.getItem('agentboard_token');
    const headers = token ? new HttpHeaders({ Authorization: `Bearer ${token}` }) : undefined;
    return { params: httpParams, headers };
  }

  private request<T>(
    method: string,
    path: string,
    body?: unknown,
    params?: Record<string, string | number | undefined>,
    _retries = 0,
  ): Observable<T> {
    // Task 708: Performance tracking - record start time
    const startTime = performance.now();

    // Task 472: offline queue — if offline, queue write operations
    if (!navigator.onLine && ['POST', 'PUT', 'PATCH', 'DELETE'].includes(method.toUpperCase())) {
      try { this.enqueueWrite(method, path, body, params); }
      catch (error) { return throwError(() => error); }
      return throwError(() => new Error('离线，操作已加入队列，将在恢复网络后自动重试'));
    }
    return (this.http
      .request(method, `${this.baseUrl}${path}`, { ...this.options(params), body }) as Observable<T>)
      .pipe(
        tap({
          next: () => {
            // Task 708: Record successful request duration
            const duration = performance.now() - startTime;
            perfTracker.record(path, method, duration, true);
          },
          error: (error: HttpErrorResponse) => {
            // Task 708: Record failed request duration
            const duration = performance.now() - startTime;
            perfTracker.record(path, method, duration, false);
          }
        }),
        catchError((error: HttpErrorResponse) => {
          // Task 470: exponential backoff retry on transient server errors (500-503)
          // 不要在 429 上重试：429 是服务器明确说"等一下"，重试会更快耗尽配额
          const retryable = method === 'GET' && error.status >= 500 && error.status < 504;
          if (retryable && _retries < this._retryCount) {
            const delay = Math.min(1000 * Math.pow(2, _retries), 8000); // 1s, 2s, 4s
            return timer(delay).pipe(
              switchMap(() => this.request<T>(method, path, body, params, _retries + 1))
            );
          }
          if (error.status === 401 && localStorage.getItem('agentboard_token')) {
            localStorage.removeItem('agentboard_token');
            localStorage.removeItem('agentboard_user');
            localStorage.removeItem('agentboard_is_admin');
            window.dispatchEvent(new Event(AUTH_EXPIRED_EVENT));
          }
          const payload = error.error as ApiErrorBody | undefined;
          const detail = Array.isArray(payload?.detail)
            ? payload?.detail.map((item) => item.msg || '参数错误').join('；')
            : payload?.detail;
          // 保留 HTTP 状态码，便于调用方做权限错误自动跳转等场景
          const wrapped: Error & { status?: number } = new Error(
            detail || error.message || `HTTP ${error.status}`,
          );
          wrapped.status = error.status;
          return throwError(() => wrapped);
        }),
      );
  }

  /**
   * Review 2026-08-21: listProjects(opts) includeArchived parameter.
   * Default: server filters out is_archived=true; pass true to include.
   */
  listProjects(opts: { includeArchived?: boolean } = {}) {
    const params = new URLSearchParams();
    if (opts.includeArchived) params.set('include_archived', 'true');
    const qs = params.toString();
    const url = qs ? `/api/projects?${qs}` : '/api/projects';
    const cacheKey = url;
    const cached = apiCache.get<PagedResult<Project>>(cacheKey);
    if (cached) return of(cached);
    return this.request<PagedResult<Project>>('GET', url).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }

  /**
   * Story 137：项目中心专用列表（带筛选 / 排序 / 统计字段）
   * @param scope active | archived | all | mine | created
   * @param sort recent | name | created | tasks
   * @param includeArchived 仅 scope=all 时生效；true=含，false=不含，undefined=含
   */
  listProjectsCenter(opts: {
    scope?: 'active' | 'archived' | 'all' | 'mine' | 'created';
    sort?: 'recent' | 'name' | 'created' | 'tasks';
    includeArchived?: boolean;
    limit?: number;
    offset?: number;
  } = {}) {
    const params: Record<string, string> = {};
    if (opts.scope) params['scope'] = opts.scope;
    if (opts.sort) params['sort'] = opts.sort;
    if (opts.includeArchived !== undefined) params['include_archived'] = String(opts.includeArchived);
    if (opts.limit !== undefined) params['limit'] = String(opts.limit);
    if (opts.offset !== undefined) params['offset'] = String(opts.offset);
    return this.request<PagedResult<Project>>('GET', '/api/projects/center', undefined, params);
  }

  bulkArchiveProjects(ids: number[]) {
    return this.request<{ ok: boolean; archived: number }>(
      'POST', '/api/projects/bulk-archive', { ids }
    ).pipe(tap(() => this.invalidateProjectCache()));
  }

  bulkUnarchiveProjects(ids: number[]) {
    return this.request<{ ok: boolean; unarchived: number }>(
      'POST', '/api/projects/bulk-unarchive', { ids }
    ).pipe(tap(() => this.invalidateProjectCache()));
  }

  listMyProjects(role?: 'owner' | 'member') {
    return this.request<PagedResult<Project>>('GET', '/api/users/me/projects', undefined, role ? { role } : undefined);
  }

  getHealth() {
    return this.http.get<{ status: string; database: string; version: string; timestamp: string }>(
      `${this.baseUrl}/api/health`,
      { headers: new HttpHeaders() }  // no auth header
    );
  }

  getProject(id: number) {
    return this.request<Project>('GET', `/api/projects/${id}`);
  }

  /** 统一工单聚合（Epic/Story/Task），支持完成状态过滤与排序 */
  getProjectTickets(
    projectId: number,
    opts: { status_filter?: 'all' | 'incomplete' | 'complete'; sort?: 'created_at' | 'updated_at'; order?: 'asc' | 'desc' } = {}
  ) {
    const params: Record<string, string> = {};
    if (opts.status_filter) params['status_filter'] = opts.status_filter;
    if (opts.sort) params['sort'] = opts.sort;
    if (opts.order) params['order'] = opts.order;
    const cacheKey = `/api/projects/${projectId}/tickets?sf=${opts.status_filter || 'incomplete'}&s=${opts.sort || 'created_at'}&o=${opts.order || 'desc'}`;
    const cached = apiCache.get<{ items: TicketItem[]; total: number }>(cacheKey);
    if (cached) return of(cached);
    return this.request<{ items: TicketItem[]; total: number }>('GET', `/api/projects/${projectId}/tickets`, undefined, params).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  createProject(body: { name: string; key?: string; description?: string }) {
    return this.request<Project>('POST', '/api/projects', body).pipe(
      tap(() => this.invalidateProjectCache())
    );
  }
  updateProject(id: number, body: Partial<Project>) {
    return this.request<Project>('PATCH', `/api/projects/${id}`, body);
  }
  deleteProject(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/projects/${id}`).pipe(
      tap(() => this.invalidateProjectCache())
    );
  }
  // Review 2026-08-21：单项目暂停/恢复（替代删除按钮）。复用 Project.is_archived。
  archiveProject(id: number) {
    return this.request<{ ok: boolean; is_archived: boolean }>('POST', `/api/projects/${id}/archive`).pipe(
      tap(() => this.invalidateProjectCache())
    );
  }
  unarchiveProject(id: number) {
    return this.request<{ ok: boolean; is_archived: boolean }>('POST', `/api/projects/${id}/unarchive`).pipe(
      tap(() => this.invalidateProjectCache())
    );
  }

  listEpics(projectId: number) {
    const cacheKey = `/api/projects/${projectId}/epics`;
    const cached = apiCache.get<Epic[]>(cacheKey);
    if (cached) return of(cached);
    return this.request<Epic[]>('GET', cacheKey).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  getEpic(id: number) {
    return this.request<Epic>('GET', `/api/epics/${id}`);
  }
  createEpic(projectId: number, body: { title: string; description?: string }) {
    return this.request<Epic>('POST', `/api/projects/${projectId}/epics`, body).pipe(
      tap(() => this.invalidateProjectCache(projectId))
    );
  }
  updateEpic(id: number, body: Partial<Epic>) {
    return this.request<Epic>('PATCH', `/api/epics/${id}`, body);
  }
  deleteEpic(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/epics/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/projects'))
    );
  }

  listStories(epicId: number) {
    const cacheKey = `/api/epics/${epicId}/stories`;
    const cached = apiCache.get<Story[]>(cacheKey);
    if (cached) return of(cached);
    return this.request<Story[]>('GET', cacheKey).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  getStory(id: number) {
    return this.request<Story>('GET', `/api/stories/${id}`);
  }
  createStory(epicId: number, body: { title: string; description?: string; needs_design?: boolean }) {
    return this.request<Story>('POST', `/api/epics/${epicId}/stories`, body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/epics'))
    );
  }
  updateStory(id: number, body: Partial<Story>) {
    return this.request<Story>('PATCH', `/api/stories/${id}`, body);
  }
  // Ticket 全流程（2026-08-09）：用户确认 Story 开始（人工闸门）+ 自动收尾 + 状态历史
  confirmStory(id: number) {
    return this.request<Story>('POST', `/api/stories/${id}/confirm`);
  }
  completeStory(id: number) {
    return this.request<Story>('POST', `/api/stories/${id}/complete`);
  }
  storyStatusHistory(id: number) {
    return this.request<{ items: StoryStatusHistoryRow[]; total: number }>(
      'GET', `/api/stories/${id}/status-history`);
  }
  listAgents() {
    // Stage 2 follow-up: .NET BFF does not yet implement /api/agents*
    // (commit 228740d skipped the Scheduling module). Until AgentsController
    // lands, return an empty list so the login shell does not show a 404
    // toast. MembersTab will render "暂未就绪" instead of a hard error.
    return this.request<AgentRow[]>('GET', '/api/agents').pipe(
      catchError(() => of([] as AgentRow[]))
    );
  }
  registerAgent(body: Partial<AgentRow>) {
    return this.request<AgentRow>('POST', '/api/agents/register', body);
  }
  updateAgent(agentId: string, body: Partial<AgentRow>) {
    return this.request<AgentRow>('PUT', `/api/agents/${agentId}`, body);
  }
  deleteAgent(agentId: string) {
    return this.request<{ ok: boolean }>('DELETE', `/api/agents/${agentId}`);
  }
  probeAgent(agentId: string) {
    return this.request<AgentRow>('POST', `/api/agents/${agentId}/probe`, {});
  }
  deleteStory(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/stories/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/epics'))
    );
  }

  listTasks(storyId: number) {
    const cacheKey = `/api/stories/${storyId}/tasks`;
    const cached = apiCache.get<Task[]>(cacheKey);
    if (cached) return of(cached);
    return this.request<{ items: Task[]; total: number }>('GET', cacheKey).pipe(
      tap(data => apiCache.set(cacheKey, data.items)),
      map(data => data.items)
    );
  }

  /** 分页加载 Story 任务，返回 { items, total } */
  listTasksPaginated(storyId: number, limit: number, offset: number) {
    const cacheKey = `/api/stories/${storyId}/tasks?limit=${limit}&offset=${offset}`;
    return this.request<{ items: Task[]; total: number }>('GET', `/api/stories/${storyId}/tasks`, undefined, { limit, offset });
  }
  searchTasks(params: Record<string, string | number | undefined>) {
    // Build cache key from params
    const paramStr = Object.entries(params).filter(([_, v]) => v !== undefined)
      .map(([k, v]) => `${k}=${v}`).sort().join('&');
    const cacheKey = `/api/tasks?${paramStr}`;
    const cached = apiCache.getWithTTL<Task[]>(cacheKey, 30000);
    if (cached) return of(cached);
    return this.request<Task[]>('GET', '/api/tasks', undefined, params).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  /** Epic 70 v5.7: 全局 Story 关键词搜索 */
  searchStories(params: { q: string; limit?: number }) {
    const cacheKey = `/api/search/stories?q=${params.q}&limit=${params.limit ?? 20}`;
    const cached = apiCache.getWithTTL<any[]>(cacheKey, 30000);
    if (cached) return of(cached);
    return this.request<any[]>('GET', '/api/search/stories', undefined, params).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  /** Epic 119 v6.13: 全局 Epic 关键词搜索（命令面板补齐实体搜索结果） */
  searchEpics(params: { q: string; limit?: number }) {
    const cacheKey = `/api/search/epics?q=${params.q}&limit=${params.limit ?? 20}`;
    const cached = apiCache.getWithTTL<any[]>(cacheKey, 30000);
    if (cached) return of(cached);
    return this.request<any[]>('GET', '/api/search/epics', undefined, params).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  /** Epic 120 v6.14: 全局 Sprint 关键词搜索（命令面板补齐第 6 类实体） */
  searchSprints(params: { q: string; limit?: number }) {
    const cacheKey = `/api/search/sprints?q=${params.q}&limit=${params.limit ?? 20}`;
    const cached = apiCache.getWithTTL<any[]>(cacheKey, 30000);
    if (cached) return of(cached);
    return this.request<any[]>('GET', '/api/search/sprints', undefined, params).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  /** Epic 121 v6.15: 当前用户通知关键词搜索（命令面板补齐第 7 类实体；后端按 user_id 隔离） */
  searchNotifications(params: { q: string; limit?: number }) {
    return this.request<Notification[]>('GET', '/api/search/notifications', undefined, params);
  }
  /** Epic 131 v6.16: 全局 Agent 关键词搜索（命令面板补齐第 8 类实体；后端仅返回 enabled） */
  searchAgents(params: { q: string; limit?: number }) {
    return this.request<AgentRow[]>('GET', '/api/search/agents', undefined, params);
  }
  /** Epic 132 v6.17: 全局 Proposal 关键词搜索（命令面板补齐第 9 类实体；后端按可见项目收敛） */
  searchProposals(params: { q: string; limit?: number }) {
    return this.request<ProposalItem[]>('GET', '/api/search/proposals', undefined, params);
  }
  /** Epic 133 v6.18: 全局 Ticket 关键词搜索（命令面板补齐第 10 类实体；后端按提案可见项目收敛） */
  searchTicketRequests(params: { q: string; limit?: number }) {
    return this.request<TicketRequestItem[]>('GET', '/api/search/tickets', undefined, params);
  }
  /** Epic 134 v6.19: 全局定时计划关键词搜索（命令面板补齐第 11 类实体；后端按成员项目收敛） */
  searchSchedules(params: { q: string; limit?: number }) {
    return this.request<AgentSchedule[]>('GET', '/api/search/schedules', undefined, params);
  }
  /** Epic 135 v6.20: 全局执行记录关键词搜索（命令面板补齐第 12 类实体；后端按成员项目收敛） */
  searchRuns(params: { q: string; limit?: number }) {
    return this.request<AgentRun[]>('GET', '/api/search/runs', undefined, params);
  }
  getTask(id: number) {
    return this.request<Task>('GET', `/api/tasks/${id}`);
  }
  createTask(storyId: number, body: Partial<Task> & { project_id: number; title: string }) {
    return this.request<Task>('POST', `/api/stories/${storyId}/tasks`, body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/stories'))
    );
  }
  updateTask(id: number, body: Partial<Task>) {
    return this.request<Task>('PATCH', `/api/tasks/${id}`, body);
  }
  setTaskStatus(id: number, status: string, statusReason?: string) {
    // Story 265：done/blocked 必填 status_reason；其他状态忽略
    const body: { status: string; status_reason?: string } = { status };
    if (statusReason) body.status_reason = statusReason;
    return this.request<Task>('PUT', `/api/tasks/${id}/status`, body).pipe(
      // A-22: 状态变更后使任务列表缓存失效，否则列表/看板仍显示旧状态（快速完成二次点击失效的根因）
      tap(() => apiCache.invalidatePrefix('/api/stories')),
    );
  }
  deleteTask(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/tasks/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/stories'))
    );
  }
  generateSubtasks(id: number) {
    return this.request<Task[]>('POST', `/api/tasks/${id}/generate-subtasks`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/stories'))
    );
  }

  listComments(taskId: number) {
    return this.request<Comment[]>('GET', `/api/tasks/${taskId}/comments`);
  }
  addComment(taskId: number, body: { author: string; content: string }) {
    return this.request<Comment>('POST', `/api/tasks/${taskId}/comments`, body);
  }
  deleteComment(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/comments/${id}`);
  }
  listStoryComments(storyId: number) {
    return this.request<Comment[]>('GET', `/api/stories/${storyId}/comments`);
  }
  addStoryComment(storyId: number, body: { author: string; content: string }) {
    return this.request<Comment>('POST', `/api/stories/${storyId}/comments`, body);
  }
  listEpicComments(epicId: number) {
    return this.request<Comment[]>('GET', `/api/epics/${epicId}/comments`);
  }
  addEpicComment(epicId: number, body: { author: string; content: string }) {
    return this.request<Comment>('POST', `/api/epics/${epicId}/comments`, body);
  }

  register(username: string, password: string) {
    return this.request<AuthResult>('POST', '/api/auth/register', { username, password });
  }
  login(username: string, password: string) {
    return this.request<AuthResult>('POST', '/api/auth/login', { username, password });
  }

  me() {
    return this.request<UserProfile>('GET', '/api/auth/me');
  }
  updateProfile(body: { display_name: string; email: string; avatar_url: string }) {
    return this.request<UserProfile>('PATCH', '/api/auth/me', body);
  }
  changePassword(body: { current_password: string; new_password: string }) {
    return this.request<void>('POST', '/api/auth/change-password', body);
  }

  /* ---------- Sprint ---------- */
  listSprints(projectId: number) {
    const cacheKey = `/api/projects/${projectId}/sprints`;
    const cached = apiCache.get<Sprint[]>(cacheKey);
    if (cached) return of(cached);
    return this.request<Sprint[]>('GET', cacheKey).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }
  getSprint(id: number) {
    return this.request<Sprint>('GET', `/api/sprints/${id}`);
  }
  createSprint(projectId: number, body: { title: string; goal?: string }) {
    return this.request<Sprint>('POST', `/api/projects/${projectId}/sprints`, body).pipe(
      tap(() => this.invalidateProjectCache(projectId))
    );
  }
  updateSprint(id: number, body: Partial<Sprint>) {
    return this.request<Sprint>('PATCH', `/api/sprints/${id}`, body);
  }
  activateSprint(id: number) {
    return this.request<Sprint>('POST', `/api/sprints/${id}/activate`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/projects'))
    );
  }
  completeSprint(id: number) {
    return this.request<Sprint>('POST', `/api/sprints/${id}/complete`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/projects'))
    );
  }
  deleteSprint(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/sprints/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/projects'))
    );
  }
  listSprintTasks(sprintId: number) {
    return this.request<Task[]>('GET', `/api/sprints/${sprintId}/tasks`);
  }
  getSprintBurndown(sprintId: number) {
    return this.request<any>('GET', `/api/sprints/${sprintId}/burndown`);
  }

  /* ---------- Project Members ---------- */
  listMembers(projectId: number) {
    return this.request<PagedResult<ProjectMember>>('GET', `/api/projects/${projectId}/members`);
  }
  addMember(projectId: number, body: { user_id?: number; username?: string; role?: string }) {
    return this.request<ProjectMember>('POST', `/api/projects/${projectId}/members`, body);
  }
  removeMember(projectId: number, userId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/projects/${projectId}/members/${userId}`);
  }
  updateMemberRole(projectId: number, userId: number, role: string) {
    return this.request<ProjectMember>('PATCH', `/api/projects/${projectId}/members/${userId}`, { role });
  }

  /* ---------- Notifications ---------- */
  listNotifications(params?: { limit?: number; offset?: number; unread_only?: boolean }) {
    return this.request<PagedResult<Notification>>('GET', '/api/notifications', undefined, params as Record<string, string | number | undefined>);
  }
  getUnreadCount() {
    return this.request<{ count: number }>('GET', '/api/notifications/unread-count');
  }
  markRead(notifId: number) {
    return this.request<Notification>('POST', `/api/notifications/${notifId}/read`);
  }
  markAllRead() {
    return this.request<{ ok: boolean; count: number }>('POST', '/api/notifications/read-all');
  }
  deleteNotification(notifId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/notifications/${notifId}`);
  }

  /* ---------- Project Stats ---------- */
  // Epic 21 Story 21.2: 添加缓存支持，可配置 TTL
  private readonly STATS_CACHE_TTL = parseInt(window.AGENTBOARD_STATS_CACHE_TTL || '30000', 10); // 默认 30 秒

  getProjectStats(projectId: number) {
    const cacheKey = `/api/projects/${projectId}/stats`;
    const cached = apiCache.getWithTTL<ProjectStats>(cacheKey, this.STATS_CACHE_TTL);
    if (cached) return of(cached);
    return this.request<ProjectStats>('GET', cacheKey).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }

  /* ---------- Review Stats (Epic 122 S3/S4) ---------- */
  // 项目级评审统计运营视图 + 超时重派（S3 M2 后端已交付，S4 前端接入）
  getReviewStats(projectId: number, days = 7) {
    return this.request<ReviewStats>('GET', '/api/review-stats', undefined, { project_id: projectId, days });
  }

  reassignReviewTimeout(projectId: number | undefined, body: { timeout_minutes?: number; max_per_run?: number }) {
    return this.request<ReviewTimeoutResult>('POST', '/api/review-stats/reassign-timeout', body, projectId ? { project_id: projectId } : undefined);
  }

  /* ---------- Dashboard Overview (Epic 117 / Task 995) ---------- */
  // 首页单请求聚合统计；短 TTL 缓存（默认 15s），写入操作时随 stats 一起失效
  private readonly OVERVIEW_CACHE_TTL = 15000;

  getOverview() {
    const cacheKey = '/api/overview';
    const cached = apiCache.getWithTTL<OverviewStats>(cacheKey, this.OVERVIEW_CACHE_TTL);
    if (cached) return of(cached);
    return this.request<OverviewStats>('GET', cacheKey).pipe(
      tap(data => apiCache.set(cacheKey, data))
    );
  }

  // Story 21.2: 写入操作时清除 stats 缓存
  invalidateStatsCache(projectId?: number): void {
    if (projectId) {
      apiCache.invalidate(`/api/projects/${projectId}/stats`);
    } else {
      apiCache.invalidatePrefix('/api/projects');
    }
  }

  /* ---------- Admin ---------- */
  adminListUsers(params?: { limit?: number; offset?: number }) {
    return this.request<PagedResult<any>>('GET', '/api/admin/users', undefined, params as Record<string, string | number | undefined>);
  }
  adminUpdateUser(userId: number, isAdmin: boolean) {
    return this.request<any>('PATCH', `/api/admin/users/${userId}`, { is_admin: isAdmin });
  }
  adminListProjects(params?: { limit?: number; offset?: number }) {
    return this.request<PagedResult<any>>('GET', '/api/admin/projects', undefined, params as Record<string, string | number | undefined>);
  }
  adminDeleteProject(projectId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/admin/projects/${projectId}`);
  }

  /* ---------- Attachment ---------- */
  listAttachments(taskId: number) {
    return this.request<Attachment[]>('GET', `/api/tasks/${taskId}/attachments`);
  }
  getAttachmentInfo(attachmentId: number) {
    return this.request<Attachment>('GET', `/api/attachments/${attachmentId}/info`);
  }
  uploadAttachment(taskId: number, file: File) {
    const formData = new FormData();
    formData.append('file', file);
    const token = localStorage.getItem('agentboard_token');
    const headers = token ? new HttpHeaders({ Authorization: `Bearer ${token}` }) : undefined;
    return this.http.request<Attachment>('POST', `${this.baseUrl}/api/tasks/${taskId}/attachments`, {
      body: formData,
      headers,
    }).pipe(catchError((error: HttpErrorResponse) => {
      const payload = error.error as ApiErrorBody | undefined;
      const detail = Array.isArray(payload?.detail)
        ? payload?.detail.map((item) => item.msg || '参数错误').join('；')
        : payload?.detail;
      return throwError(() => new Error(detail || error.message || `HTTP ${error.status}`));
    }));
  }
  deleteAttachment(attachmentId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/attachments/${attachmentId}`);
  }
  getAttachmentUrl(attachmentId: number): string {
    const token = localStorage.getItem('agentboard_token') || '';
    return `${this.baseUrl}/api/attachments/${attachmentId}?token=${encodeURIComponent(token)}`;
  }

  /* ---------- Agent Schedules ---------- */
  listSchedules(projectId: number) {
    return this.request<AgentSchedule[]>('GET', `/api/projects/${projectId}/schedules`);
  }
  createSchedule(projectId: number, body: { title: string; schedule_type: string; cron_expr?: string; agent?: string }) {
    return this.request<AgentSchedule>('POST', `/api/projects/${projectId}/schedules`, body);
  }
  updateSchedule(scheduleId: number, body: Partial<AgentSchedule>) {
    return this.request<AgentSchedule>('PATCH', `/api/schedules/${scheduleId}`, body);
  }
  deleteSchedule(scheduleId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/schedules/${scheduleId}`);
  }

  /* ---------- Agent Runs ---------- */
  listRuns(scheduleId: number) {
    return this.request<AgentRun[]>('GET', `/api/schedules/${scheduleId}/runs`);
  }
  retryRun(scheduleId: number, taskId: number) {
    return this.request<AgentRun>('POST', `/api/schedules/${scheduleId}/runs`, { task_id: taskId });
  }

  /* ---------- Bulk Operations ---------- */
  // Epic 21 Story 21.2: 写入操作时清除相关缓存
  bulkUpdateTasks(taskIds: number[], updates: { status?: string; status_reason?: string; priority?: string; sprint_id?: number; assignee_id?: number; clear_assignee?: boolean; due_date?: string | null; clear_due_date?: boolean }) {
    return this.request<{ updated: any[]; errors: any[] }>('POST', '/api/tasks/bulk-update', { task_ids: taskIds, ...updates }).pipe(
      tap(() => {
        apiCache.invalidatePrefix('/api/stories');
        apiCache.invalidatePrefix('/api/projects'); // 清除项目统计缓存
      })
    );
  }

  bulkDeleteTasks(taskIds: number[]) {
    return this.request<{ deleted: any[]; errors: any[] }>('POST', '/api/tasks/bulk-delete', { task_ids: taskIds }).pipe(
      tap(() => {
        apiCache.invalidatePrefix('/api/stories');
        apiCache.invalidatePrefix('/api/projects'); // 清除项目统计缓存
      })
    );
  }

  /* ---------- Epic 22: Task Dependencies ---------- */
  getTaskDependencies(taskId: number) {
    return this.request<TaskDependencies>('GET', `/api/tasks/${taskId}/dependencies`);
  }
  addTaskDependency(taskId: number, dependsOnId: number, dependencyType: string = 'blocks') {
    return this.request<any>('POST', `/api/tasks/${taskId}/dependencies`, undefined, { depends_on_id: dependsOnId, dependency_type: dependencyType });
  }
  removeTaskDependency(dependencyId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/dependencies/${dependencyId}`);
  }

  /* ---------- Epic 22: Import/Export ---------- */
  exportProject(projectId: number) {
    return this.request<any>('GET', `/api/projects/${projectId}/export`);
  }
  importTasks(projectId: number, tasksData: any[]) {
    return this.request<{ imported: any[]; errors: any[] }>('POST', `/api/projects/${projectId}/import`, { tasks: tasksData });
  }

  /* ---------- Epic 22: Webhooks ---------- */
  listWebhooks(projectId?: number) {
    return this.request<PagedResult<WebhookConfig>>('GET', '/api/webhooks', undefined, projectId !== undefined ? { project_id: projectId } : undefined);
  }
  createWebhook(projectId: number | undefined, body: { name: string; url: string; secret?: string; events?: string[] }) {
    return this.request<WebhookConfig>('POST', '/api/webhooks', body, projectId !== undefined ? { project_id: projectId } : undefined);
  }
  deleteWebhook(webhookId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/webhooks/${webhookId}`);
  }
  toggleWebhook(webhookId: number, enabled: boolean) {
    return this.request<WebhookConfig>('PATCH', `/api/webhooks/${webhookId}`, undefined, { enabled: enabled ? 1 : 0 });
  }

  /* ---------- Epic 22: Audit Logs ---------- */
  listAuditLogs(params?: { entity_type?: string; entity_id?: number; user_id?: number; action?: string; limit?: number; offset?: number }) {
    return this.request<PagedResult<AuditLog>>('GET', '/api/audit-logs', undefined, params as Record<string, string | number | undefined>);
  }

  /* ---------- Epic 25: API Keys ---------- */
  listApiKeys() {
    return this.request<{ items: ApiKeyInfo[] }>('GET', '/api/api-keys');
  }
  createApiKey(body: { name: string; permissions: string[] }) {
    return this.request<ApiKeyInfo & { key: string }>('POST', '/api/api-keys', body);
  }
  revokeApiKey(keyId: number) {
    return this.request<void>('DELETE', `/api/api-keys/${keyId}`);
  }

  /* ---------- Epic 15: 项目文档维护 ---------- */
  // HttpClient PATCH 在 AgentBoard 中不会 emit（已知缺陷），文档更新统一用 fetch 绕过
  private patchJson<T>(path: string, body: unknown): Observable<T> {
    const apiUrl = resolveApiBase();
    const token = localStorage.getItem('agentboard_token');
    const headers: Record<string, string> = { 'Content-Type': 'application/json' };
    if (token) headers['Authorization'] = `Bearer ${token}`;
    return new Observable<T>((observer) => {
      fetch(`${apiUrl}${path}`, {
        method: 'PATCH',
        headers,
        body: JSON.stringify(body),
      })
        .then(async (r) => {
          if (!r.ok) {
            let detail = r.statusText;
            try {
              const payload = await r.json();
              detail = Array.isArray(payload?.detail)
                ? payload.detail.map((i: any) => i.msg || '参数错误').join('；')
                : (payload?.detail || detail);
            } catch { /* ignore */ }
            throw new Error(detail);
          }
          const data = (r.status === 204 || r.headers.get('content-length') === '0')
            ? (undefined as unknown as T)
            : ((await r.json()) as T);
          observer.next(data);
          observer.complete();
        })
        .catch((err) => observer.error(err));
    });
  }

  listDocuments(params?: {
    project_id?: number;
    epic_id?: number;
    story_id?: number;
    folder_id?: number;
    author_id?: number;
    type?: DocumentType;
    status?: DocumentStatus;
    q?: string;
    sort?: 'updated' | 'created' | 'title';
  }) {
    return this.request<DocumentItem[]>('GET', '/api/documents', undefined, params as Record<string, string | number | undefined> | undefined);
  }

  /** 文档评论总数。供列表视图按需并发拉取。 */
  countDocumentComments(documentId: number) {
    return this.request<{ count: number }>('GET', `/api/documents/${documentId}/comments/count`);
  }

  /* ---------- Epic 139: DocumentRevision (不可变快照 + 乐观锁) ---------- */

  listDocumentRevisions(documentId: number, params?: { limit?: number; offset?: number }) {
    return this.request<DocumentRevisionItem[]>(
      'GET', `/api/documents/${documentId}/revisions`, undefined,
      params as Record<string, string | number | undefined> | undefined,
    );
  }

  getDocumentRevision(documentId: number, revisionNumber: number) {
    return this.request<DocumentRevisionItem>(
      'GET', `/api/documents/${documentId}/revisions/${revisionNumber}`,
    );
  }

  /** 乐观锁保存：expected_revision_number 不匹配 → 409。 */
  saveDocumentRevision(
    documentId: number, payload: {
      expected_revision_number: number;
      title?: string;
      content?: string;
      change_note: string;
      author?: string;
      author_id?: number;
    },
  ) {
    return this.request<DocumentItem>(
      'POST', `/api/documents/${documentId}/revisions`, payload,
    );
  }

  /** 把旧版 content 复制为新 revision（不修改历史）。change_note 必填。 */
  restoreDocumentRevision(
    documentId: number, payload: {
      revision_number: number;
      change_note: string;
      author?: string;
      author_id?: number;
    },
  ) {
    return this.request<DocumentItem>(
      'POST', `/api/documents/${documentId}/revisions/restore`, payload,
    );
  }

  /* ---------- Kanban (Epic 130: 项目看板) ---------- */
  getProjectKanban(projectId: number, includeAll = false) {
    return this.request<KanbanBoard>('GET', `/api/projects/${projectId}/kanban`, undefined,
      includeAll ? { include_all: 'true' } : undefined);
  }

  /* ---------- Document folders (Epic 15 增强：文件夹 / 子文件夹) ---------- */
  listDocumentFolders(params?: { project_id?: number }) {
    return this.request<DocumentFolder[]>('GET', '/api/document-folders', undefined, params as Record<string, string | number | undefined> | undefined);
  }
  createDocumentFolder(body: { project_id: number; name: string; parent_id?: number | null }) {
    return this.request<DocumentFolder>('POST', '/api/document-folders', body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/document-folders'))
    );
  }
  updateDocumentFolder(id: number, body: { name?: string; parent_id?: number | null }) {
    return this.patchJson<DocumentFolder>(`/api/document-folders/${id}`, body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/document-folders'))
    );
  }
  deleteDocumentFolder(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/document-folders/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/document-folders'))
    );
  }
  getDocument(id: number) {
    return this.request<DocumentItem>('GET', `/api/documents/${id}`);
  }
  createDocument(body: { project_id: number; title: string; content?: string; type?: DocumentType; status?: DocumentStatus; epic_id?: number | null; story_id?: number | null; folder_id?: number | null }) {
    return this.request<DocumentItem>('POST', '/api/documents', body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/documents'))
    );
  }
  updateDocument(id: number, body: Partial<DocumentItem>) {
    return this.patchJson<DocumentItem>(`/api/documents/${id}`, body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/documents'))
    );
  }
  setDocumentStatus(id: number, status: DocumentStatus) {
    return this.request<DocumentItem>('PUT', `/api/documents/${id}/status`, { status }).pipe(
      tap(() => apiCache.invalidatePrefix('/api/documents'))
    );
  }
  deleteDocument(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/documents/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/documents'))
    );
  }
  listDocumentComments(id: number) {
    return this.request<DocumentCommentItem[]>('GET', `/api/documents/${id}/comments`);
  }
  addDocumentComment(id: number, body: { author: string; content: string }) {
    return this.request<DocumentCommentItem>('POST', `/api/documents/${id}/comments`, body);
  }
  updateDocumentComment(commentId: number, body: { content: string }) {
    return this.patchJson<DocumentCommentItem>(`/api/document-comments/${commentId}`, body);
  }
  deleteDocumentComment(commentId: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/document-comments/${commentId}`);
  }

  /* ---------- Epic 96 P0: Proposal 澄清回路（问答工作台） ---------- */
  listProposals(params?: { project_id?: number; status?: ProposalStatus | ''; q?: string; limit?: number }) {
    return this.request<ProposalItem[]>(
      'GET', '/api/proposals', undefined,
      params as Record<string, string | number | undefined> | undefined,
    );
  }
  getProposal(id: number) {
    return this.request<ProposalItem>('GET', `/api/proposals/${id}`);
  }
  createProposal(body: { project_id: number; title: string; content?: string; auto_create_ticket?: boolean; target_epic_id?: number | null }) {
    return this.request<ProposalItem>('POST', '/api/proposals', body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/proposals'))
    );
  }
  updateProposal(id: number, body: { title?: string; content?: string; converged_spec?: string; auto_create_ticket?: boolean; target_epic_id?: number | null }) {
    return this.patchJson<ProposalItem>(`/api/proposals/${id}`, body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/proposals'))
    );
  }
  setProposalStatus(id: number, status: ProposalStatus, error?: string) {
    return this.request<ProposalItem>('PUT', `/api/proposals/${id}/status`, { status, error }).pipe(
      tap(() => apiCache.invalidatePrefix('/api/proposals'))
    );
  }
  deleteProposal(id: number) {
    return this.request<{ ok: boolean }>('DELETE', `/api/proposals/${id}`).pipe(
      tap(() => apiCache.invalidatePrefix('/api/proposals'))
    );
  }
  listProposalRounds(id: number) {
    return this.request<ProposalRoundItem[]>('GET', `/api/proposals/${id}/rounds`);
  }
  answerProposalQuestion(qid: number, body: { answer?: string; unsure?: boolean }) {
    return this.request<ProposalQuestionItem>('PUT', `/api/proposal-questions/${qid}/answer`, body).pipe(
      tap(() => apiCache.invalidatePrefix('/api/proposals'))
    );
  }

  /* ---------- Proposal → Ticket 异步转化（2026-08-08 文档 #59）---------- */
  listTicketRequests(proposalId: number) {
    return this.request<TicketRequestItem[]>(
      'GET', `/api/proposals/${proposalId}/ticket-requests`,
    );
  }
  createTicketRequest(proposalId: number, body: { type: TicketType; epic_id?: number; story_id?: number; title?: string }) {
    return this.request<TicketRequestItem>(
      'POST', `/api/proposals/${proposalId}/ticket-requests`, body,
    ).pipe(
      tap(() => apiCache.invalidatePrefix(`/api/proposals/${proposalId}`)),
      tap(() => apiCache.invalidatePrefix('/api/proposals')),
    );
  }

  /* ---------- Agent 行为配置与纠错学习 (Configurable Behavior & Learning) ---------- */
  previewAgentBehavior(projectId: number, body: {
    work_type: string;
    agent_id?: number;
    payload?: AgentBehaviorConfigPayload;
    context_summary?: string;
    project_instructions?: string;
  }) {
    return this.request<BehaviorPreviewResponse>('POST', `/api/projects/${projectId}/agents/behavior/preview`, body);
  }

  getProjectBehavior(projectId: number, workType?: string) {
    const params = workType ? { work_type: workType } : undefined;
    return this.request<EffectiveBehaviorConfig>('GET', `/api/projects/${projectId}/behavior`, undefined, params);
  }

  updateProjectBehavior(projectId: number, payload: AgentBehaviorConfigPayload, workType?: string) {
    const params = workType ? { work_type: workType } : undefined;
    return this.request<{ status: string; id: number }>(
      'PUT',
      `/api/projects/${projectId}/behavior`,
      payload,
      params,
    );
  }

  resetProjectBehavior(projectId: number, workType?: string) {
    const params = workType ? { work_type: workType } : undefined;
    return this.request<{ status: string; deleted: boolean }>(
      'DELETE',
      `/api/projects/${projectId}/behavior`,
      undefined,
      params,
    );
  }

  getAgentBehavior(projectId: number, agentId: number, workType?: string) {
    const params = workType ? { work_type: workType } : undefined;
    return this.request<EffectiveBehaviorConfig>(
      'GET',
      `/api/projects/${projectId}/agents/${agentId}/behavior`,
      undefined,
      params,
    );
  }

  updateAgentBehavior(
    projectId: number,
    agentId: number,
    payload: AgentBehaviorConfigPayload,
    workType?: string,
  ) {
    const params = workType ? { work_type: workType } : undefined;
    return this.request<{ status: string; id: number }>(
      'PUT',
      `/api/projects/${projectId}/agents/${agentId}/behavior`,
      payload,
      params,
    );
  }

  resetAgentBehavior(projectId: number, agentId: number, workType?: string) {
    const params = workType ? { work_type: workType } : undefined;
    return this.request<{ status: string; deleted: boolean }>(
      'DELETE',
      `/api/projects/${projectId}/agents/${agentId}/behavior`,
      undefined,
      params,
    );
  }

  getProjectLearnings(projectId: number, category?: string, workType?: string) {
    const params: Record<string, string> = {};
    if (category) params['category'] = category;
    if (workType) params['work_type'] = workType;
    return this.request<ProjectLearningItem[]>('GET', `/api/projects/${projectId}/learnings`, undefined, params);
  }

  createProjectLearning(
    projectId: number,
    body: {
      category: string;
      summary: string;
      lesson: string;
      work_type?: string;
      agent_id?: number;
      tags?: string[];
      confidence?: number;
    },
  ) {
    return this.request<{ status: string; id: number }>(
      'POST',
      `/api/projects/${projectId}/learnings`,
      body,
    );
  }
}

