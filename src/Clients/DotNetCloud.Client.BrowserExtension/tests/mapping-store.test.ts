// ─── Mapping Store — Unit Tests ──────────────────────────────────────────────
// Tests for the bidirectional browser↔server ID mapping store.
// Covers set/get/remove/clear operations for both bookmark and folder maps,
// as well as cursor persistence.

import './setup';
import { describe, it, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { mappingStore } from '../src/sync/mapping-store';
import { storageMock } from './setup';

describe('mappingStore', () => {
  beforeEach(() => {
    storageMock.clear();
  });

  // ─── setMapping / getServerId / getBrowserNodeId ─────────────────────────

  describe('setMapping and getServerId', () => {
    it('stores a bookmark mapping and retrieves server ID by browser node ID', async () => {
      await mappingStore.setMapping('browser-1', 'server-uuid-1', 'bookmark');
      const serverId = await mappingStore.getServerId('browser-1', 'bookmark');
      assert.equal(serverId, 'server-uuid-1');
    });

    it('stores a folder mapping and retrieves server ID by browser node ID', async () => {
      await mappingStore.setMapping('browser-folder-1', 'server-folder-uuid-1', 'folder');
      const serverId = await mappingStore.getServerId('browser-folder-1', 'folder');
      assert.equal(serverId, 'server-folder-uuid-1');
    });

    it('returns null for unmapped browser node ID', async () => {
      const serverId = await mappingStore.getServerId('nonexistent', 'bookmark');
      assert.equal(serverId, null);
    });

    it('stores separate maps for bookmarks and folders', async () => {
      await mappingStore.setMapping('b-node', 's-bookmark', 'bookmark');
      await mappingStore.setMapping('f-node', 's-folder', 'folder');

      // Bookmark map should not contain folder mapping
      const folderAsBookmark = await mappingStore.getServerId('f-node', 'bookmark');
      assert.equal(folderAsBookmark, null);

      // Folder map should not contain bookmark mapping
      const bookmarkAsFolder = await mappingStore.getServerId('b-node', 'folder');
      assert.equal(bookmarkAsFolder, null);

      // Correct lookups
      assert.equal(await mappingStore.getServerId('b-node', 'bookmark'), 's-bookmark');
      assert.equal(await mappingStore.getServerId('f-node', 'folder'), 's-folder');
    });
  });

  describe('getBrowserNodeId (reverse lookup)', () => {
    it('returns browser node ID by server ID for bookmarks', async () => {
      await mappingStore.setMapping('browser-1', 'server-uuid-1', 'bookmark');
      const browserId = await mappingStore.getBrowserNodeId('server-uuid-1', 'bookmark');
      assert.equal(browserId, 'browser-1');
    });

    it('returns browser node ID by server ID for folders', async () => {
      await mappingStore.setMapping('browser-folder-1', 'server-folder-uuid-1', 'folder');
      const browserId = await mappingStore.getBrowserNodeId('server-folder-uuid-1', 'folder');
      assert.equal(browserId, 'browser-folder-1');
    });

    it('returns null for unmapped server ID', async () => {
      const browserId = await mappingStore.getBrowserNodeId('unknown-server-id', 'bookmark');
      assert.equal(browserId, null);
    });
  });

  // ─── removeMapping ──────────────────────────────────────────────────────

  describe('removeMapping', () => {
    it('removes both forward and reverse bookmark mapping', async () => {
      await mappingStore.setMapping('browser-1', 'server-uuid-1', 'bookmark');

      // Verify both directions exist
      assert.equal(await mappingStore.getServerId('browser-1', 'bookmark'), 'server-uuid-1');
      assert.equal(await mappingStore.getBrowserNodeId('server-uuid-1', 'bookmark'), 'browser-1');

      await mappingStore.removeMapping('browser-1', 'bookmark');

      // Both directions should now be null
      assert.equal(await mappingStore.getServerId('browser-1', 'bookmark'), null);
      assert.equal(await mappingStore.getBrowserNodeId('server-uuid-1', 'bookmark'), null);
    });

    it('removes both forward and reverse folder mapping', async () => {
      await mappingStore.setMapping('b-folder-1', 's-folder-1', 'folder');
      await mappingStore.removeMapping('b-folder-1', 'folder');

      assert.equal(await mappingStore.getServerId('b-folder-1', 'folder'), null);
      assert.equal(await mappingStore.getBrowserNodeId('s-folder-1', 'folder'), null);
    });

    it('does not throw when removing non-existent mapping', async () => {
      await mappingStore.removeMapping('nonexistent', 'bookmark');
    });

    it('only removes the specified type mapping', async () => {
      await mappingStore.setMapping('shared-node', 's-bookmark', 'bookmark');
      await mappingStore.setMapping('shared-node', 's-folder', 'folder');

      await mappingStore.removeMapping('shared-node', 'bookmark');

      // Bookmark mapping should be gone
      assert.equal(await mappingStore.getServerId('shared-node', 'bookmark'), null);
      // Folder mapping should still exist
      assert.equal(await mappingStore.getServerId('shared-node', 'folder'), 's-folder');
    });
  });

  // ─── Cursor ─────────────────────────────────────────────────────────────

  describe('cursor', () => {
    it('returns null when no cursor has been set', async () => {
      const cursor = await mappingStore.getCursor();
      assert.equal(cursor, null);
    });

    it('stores and retrieves cursor', async () => {
      const testCursor = '2026-05-04T12:00:00Z';
      await mappingStore.setCursor(testCursor);
      const cursor = await mappingStore.getCursor();
      assert.equal(cursor, testCursor);
    });

    it('overwrites previous cursor value', async () => {
      await mappingStore.setCursor('2026-05-04T10:00:00Z');
      await mappingStore.setCursor('2026-05-04T12:00:00Z');
      const cursor = await mappingStore.getCursor();
      assert.equal(cursor, '2026-05-04T12:00:00Z');
    });
  });

  // ─── clearAll ───────────────────────────────────────────────────────────

  describe('clearAll', () => {
    it('clears all mappings and cursor', async () => {
      await mappingStore.setMapping('b1', 's1', 'bookmark');
      await mappingStore.setMapping('b2', 's2', 'folder');
      await mappingStore.setCursor('2026-05-04T12:00:00Z');

      await mappingStore.clearAll();

      assert.equal(await mappingStore.getServerId('b1', 'bookmark'), null);
      assert.equal(await mappingStore.getServerId('b2', 'folder'), null);
      assert.equal(await mappingStore.getBrowserNodeId('s1', 'bookmark'), null);
      assert.equal(await mappingStore.getBrowserNodeId('s2', 'folder'), null);
      assert.equal(await mappingStore.getCursor(), null);
    });

    it('works correctly when already empty', async () => {
      await mappingStore.clearAll();
      assert.equal(await mappingStore.getCursor(), null);
    });
  });

  // ─── Persistence ────────────────────────────────────────────────────────

  describe('persistence across calls', () => {
    it('retains mappings across multiple get/set operations', async () => {
      await mappingStore.setMapping('b1', 's1', 'bookmark');
      await mappingStore.setMapping('b2', 's2', 'bookmark');
      await mappingStore.setMapping('b3', 's3', 'bookmark');

      assert.equal(await mappingStore.getServerId('b1', 'bookmark'), 's1');
      assert.equal(await mappingStore.getServerId('b2', 'bookmark'), 's2');
      assert.equal(await mappingStore.getServerId('b3', 'bookmark'), 's3');
    });

    it('survives storage clear and re-initializes', async () => {
      await mappingStore.setMapping('b1', 's1', 'bookmark');
      storageMock.clear();

      // After manual clear(), the store should return defaults
      assert.equal(await mappingStore.getServerId('b1', 'bookmark'), null);
      assert.equal(await mappingStore.getCursor(), null);
    });
  });
});
