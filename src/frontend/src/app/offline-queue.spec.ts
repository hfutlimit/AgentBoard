import type { HttpClient } from '@angular/common/http';
import { firstValueFrom, of, throwError } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiService } from './api.service';

describe('offline writes', () => {
  afterEach(() => {
    localStorage.clear();
    vi.restoreAllMocks();
  });

  it('keeps only failed tasks after a partial response and waits for confirmation after a reload', async () => {
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    const send = vi.fn().mockReturnValueOnce(of({ updated: [{ task_id: 1 }], errors: [{ task_id: 2 }] }))
      .mockReturnValueOnce(of({ updated: [{ task_id: 2 }], errors: [] }));
    localStorage.setItem('agentboard_token', 'alice');
    const start = () => {
      const api = new ApiService({ request: send } as unknown as HttpClient);
      api.bindOfflineUser({ id: 1, username: 'alice' }, 'alice');
      return api;
    };
    const api = start();
    await expect(firstValueFrom(api.bulkUpdateTasks([1, 2], { priority: 'high' }))).rejects.toThrow('已加入队列');
    online.mockReturnValue(true);
    expect(await api.flushOfflineQueue()).toBe(0);
    const reloaded = start();
    expect(await reloaded.flushOfflineQueue()).toBe(0);
    expect(reloaded.pendingWrites()[0].body).toEqual({ task_ids: [2], priority: 'high' });
    expect(await reloaded.flushOfflineQueue({ key: reloaded.pendingWrites()[0].key, action: 'retry' })).toBe(1);
    expect(send.mock.calls.map(call => call[2].body.task_ids)).toEqual([[1, 2], [2]]);
    expect(reloaded.pendingWrites()).toEqual([]);
  });

  it('keeps the failed head, replays in order and never mixes accounts', async () => {
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    const send = vi.fn().mockReturnValueOnce(of({})).mockReturnValueOnce(throwError(() => new Error('lost')))
      .mockReturnValue(of({}));
    const api = new ApiService({ request: send } as unknown as HttpClient);
    const login = (id: number, username: string) => {
      localStorage.setItem('agentboard_token', username);
      api.bindOfflineUser({ id, username }, username);
    };
    login(1, 'alice');
    for (const title of ['A', 'B', 'A']) {
      await expect(firstValueFrom(api.updateTask(7, { title }))).rejects.toThrow('已加入队列');
    }
    await expect(firstValueFrom(api.login('alice', 'password'))).rejects.toThrow('需要联网');
    expect(api.pendingWrites()).toHaveLength(3);
    online.mockReturnValue(true);
    login(2, 'bob');
    expect(await api.flushOfflineQueue()).toBe(0);
    login(1, 'alice');
    expect(await api.flushOfflineQueue()).toBe(1);
    expect(api.pendingWrites()).toHaveLength(2);
    expect(await api.flushOfflineQueue()).toBe(0);
    expect(await api.flushOfflineQueue({ key: api.pendingWrites()[0].key, action: 'retry' })).toBe(2);
    expect(send.mock.calls.map(call => call[2].body.title)).toEqual(['A', 'B', 'B', 'A']);
    expect(api.pendingWrites()).toHaveLength(0);
  });
});
