// ─── Push Sync — Unit Tests ──────────────────────────────────────────────────
// Tests for the incremental push sync engine.
// Covers lifecycle (start/stop), listener registration, and guard conditions.
// Debounced API call verification is covered by initial-sync and conflict-resolution tests.

import './setup';
import { describe, it, beforeEach, afterEach, mock } from 'node:test';
import assert from 'node:assert/strict';
import { startPushSync, stopPushSync } from '../src/sync/push-sync';
import { bookmarksMock, resetMockFetch, clearFetchCalls } from './setup';

describe('pushSync', () => {
  beforeEach(() => {
    resetMockFetch();
    bookmarksMock._reset();
    clearFetchCalls();
  });

  afterEach(() => {
    stopPushSync();
  });

  // ─── Lifecycle ─────────────────────────────────────────────────────────

  describe('lifecycle', () => {
    it('can be started and stopped without errors', () => {
      startPushSync();
      assert.doesNotThrow(() => startPushSync()); // Idempotent
      stopPushSync();
      assert.doesNotThrow(() => stopPushSync()); // Idempotent
    });

    it('registers bookmarks.onCreated listener on start', () => {
      const addSpy = mock.method(chrome.bookmarks.onCreated, 'addListener');
      startPushSync();
      assert.ok(addSpy.mock.callCount() >= 1);
      addSpy.mock.restore();
      stopPushSync();
    });

    it('removes listeners on stop', () => {
      const removeSpy = mock.method(chrome.bookmarks.onCreated, 'removeListener');
      startPushSync();
      stopPushSync();
      assert.ok(removeSpy.mock.callCount() >= 1);
      removeSpy.mock.restore();
    });

    it('registers all four bookmark event listeners', () => {
      const createdSpy = mock.method(chrome.bookmarks.onCreated, 'addListener');
      const removedSpy = mock.method(chrome.bookmarks.onRemoved, 'addListener');
      const changedSpy = mock.method(chrome.bookmarks.onChanged, 'addListener');
      const movedSpy = mock.method(chrome.bookmarks.onMoved, 'addListener');

      startPushSync();

      assert.equal(createdSpy.mock.callCount(), 1);
      assert.equal(removedSpy.mock.callCount(), 1);
      assert.equal(changedSpy.mock.callCount(), 1);
      assert.equal(movedSpy.mock.callCount(), 1);

      createdSpy.mock.restore();
      removedSpy.mock.restore();
      changedSpy.mock.restore();
      movedSpy.mock.restore();
      stopPushSync();
    });
  });
});

